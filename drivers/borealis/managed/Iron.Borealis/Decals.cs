using System;
using System.Collections.Generic;
using Borealis;

namespace Iron.Borealis;

/// <summary>A visible projection box. Xform includes the size and projection-axis conversion.</summary>
public readonly record struct DecalData( long Order, float[] Xform, float[] Color, int Albedo, int Normal, int Orm,
	int Emission, float Energy, float Mix, uint Mask, float Above, float Below, float NormalFade );

public sealed partial class SceneRenderer
{
	readonly List<DecalObject> projectors = new();
	readonly Dictionary<uint, ShaderParameters> receivers = new();

	// An absent attribute is zero. Encode the default layer as zero so ordinary
	// layer-one meshes need no per-object parameters and remain batchable.
	internal ShaderParameters ReceiverLayers( uint layers )
	{
		if ( layers == 1 ) return null;
		if ( receivers.TryGetValue( layers, out var parameters ) ) return parameters;
		if ( receivers.Count >= 256 ) receivers.Clear();
		parameters = device.Backend.CreateParameters();
		receivers[layers] = parameters;
		parameters.Set( "IronReceiverLayers", layers ^ 1u );
		return parameters;
	}

	void TrimDecals( int count )
	{
		while ( projectors.Count > count )
		{
			world.Remove( projectors[^1] );
			projectors.RemoveAt( projectors.Count - 1 );
		}
	}

	void ApplyDecals( List<DecalData> visible )
	{
		// Worker-local cull lists merge in arbitrary order. Use stable instance
		// order so overlapping translucent projectors don't flicker.
		visible.Sort( static ( a, b ) => a.Order.CompareTo( b.Order ) );
		int count = 0;
		foreach ( var d in visible )
		{
			var albedo = Textures.Get( d.Albedo )?.Texture;
			var emission = Textures.Get( d.Emission )?.Texture;
			if ( albedo is null && emission is null ) continue;
			var box = Space.Transform( d.Xform );
			box.Scale *= Space.Inches;
			if ( count == projectors.Count )
			{
				var projector = new DecalObject( box );
				world.Add( projector );
				projectors.Add( projector );
			}
			var obj = projectors[count];
			obj.Transform = box;
			obj.SortOrder = (uint)count++;
			obj.Color = albedo ?? device.WhiteTexture;
			obj.Normal = Textures.Get( d.Normal )?.Texture;
			obj.RoughnessMetalnessOcclusion = Textures.Get( d.Orm )?.Texture;
			obj.Emission = emission;
			obj.EmissionEnergy = Math.Max( 0, d.Energy );
			obj.ColorMix = albedo is null ? 0 : Math.Clamp( d.Mix, 0, 1 );
			obj.ReceiverMask = d.Mask;
			obj.UpperFade = Math.Max( 0, d.Above );
			obj.LowerFade = Math.Max( 0, d.Below );
			obj.AttenuationAngle = Math.Clamp( d.NormalFade, 0, 1 );
			obj.Tint = new Color( Space.SrgbToLinear( d.Color[0] ), Space.SrgbToLinear( d.Color[1] ),
				Space.SrgbToLinear( d.Color[2] ), Math.Clamp( d.Color[3], 0, 1 ) );
		}
		TrimDecals( count );
	}
}
