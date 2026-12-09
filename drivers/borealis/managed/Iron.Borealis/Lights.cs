using System;
using System.Collections.Generic;
using Borealis;
using Sandbox;

namespace Iron.Borealis;

/// <summary>
/// Lights of a frame. Core support: the first directional light with positive energy is the sun (colour times energy,
/// direction, shadows when the light has them), and the shadow caster lists. Positional lights, more suns, negative
/// lights, shadow parameters and the sky mode are for the lighting track (<see cref="Apply"/>).
/// </summary>
internal sealed class LightState
{
	/// <summary>
	/// A Godot energy 1 directional light on a white diffuse surface facing it gives radiance 1; the Borealis sun colour
	/// that gives the same: 1, measured by the harness (FrameSuite, "sun and ambient calibration": a white floor under a sun at 45 degrees reads sin 45).
	/// </summary>
	public const float SunScale = 1f;

	readonly SceneRenderer owner;

	/// <summary>Instance ids per light id (<c>shadowCasters</c>, kept until the light is freed).</summary>
	readonly Dictionary<int, HashSet<int>> casterLists = new();
	readonly HashSet<int> casterUnion = new();
	bool unionDirty;

	public LightState( SceneRenderer owner ) => this.owner = owner;

	/// <summary>Union of the caster lists.</summary>
	public HashSet<int> Casters => casterUnion;

	/// <summary>A shadow casting light has no caster list: every visible instance casts.</summary>
	public bool CastAll { get; private set; }

	/// <summary>Number of lights that cast shadows this frame.</summary>
	public int ShadowLights { get; private set; }

	/// <summary>Stores the caster lists of a frame.</summary>
	public void SetCasters( Dictionary<int, int[]> lists )
	{
		foreach ( var (light, ids) in lists )
		{
			casterLists[light] = new HashSet<int>( ids );
			unionDirty = true;
		}
	}

	/// <summary>Forgets a light.</summary>
	public void Free( int id )
	{
		if ( casterLists.Remove( id ) ) unionDirty = true;
	}

	/// <summary>Sets the world's lighting from the frame's lights.</summary>
	public void Apply( FrameData frame, SceneLighting lighting )
	{
		if ( unionDirty )
		{
			casterUnion.Clear();
			foreach ( var list in casterLists.Values ) casterUnion.UnionWith( list );
			unionDirty = false;
		}

		CastAll = false;
		ShadowLights = 0;
		LightData sun = null;
		foreach ( var light in frame.Lights )
		{
			if ( light.Shadow && !casterLists.ContainsKey( light.Id ) ) CastAll = true;
			if ( light.Type == FrameEnums.LightDirectional && light.Energy > 0 && sun is null ) sun = light;
		}

		if ( sun is null )
		{
			lighting.SunColor = Color.Black;
			lighting.SunShadows = false;
			return;
		}

		// Light shines along -Z of its transform.
		var direction = Space.Direction( -sun.Xform[8], -sun.Xform[9], -sun.Xform[10] ).Normal;
		lighting.SunDirection = direction;
		lighting.SunColor = new Color(
			Space.SrgbToLinear( sun.Color[0] ) * sun.Energy * SunScale,
			Space.SrgbToLinear( sun.Color[1] ) * sun.Energy * SunScale,
			Space.SrgbToLinear( sun.Color[2] ) * sun.Energy * SunScale );
		lighting.SunShadows = sun.Shadow;
		if ( sun.Shadow ) ShadowLights = 1;
	}
}
