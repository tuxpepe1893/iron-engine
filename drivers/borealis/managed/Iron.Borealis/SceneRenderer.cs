using System;
using System.Collections.Generic;
using Borealis;
using Sandbox;

namespace Iron.Borealis;

/// <summary>The image of a render: RGBA16F, linear, scene referred (no tone mapping).</summary>
public sealed class RenderResult
{
	/// <summary>
	/// Size in pixels: the frame's region when it has one, else the frame's size. The compositor draws the image into the
	/// region.
	/// </summary>
	public int Width, Height;

	/// <summary>Half floats, 4 per pixel (r, g, b, a), row 0 is the top (see <see cref="BottomUp"/>).</summary>
	public ReadOnlyMemory<byte> Pixels;

	/// <summary>Optional D32F plane in the Borealis reverse-Z viewport range, packed by row.</summary>
	public ReadOnlyMemory<byte> Depth;

	/// <summary>Bytes between two rows.</summary>
	public int RowPitch;

	/// <summary>Rows are bottom-up (row 0 is the bottom of the image).</summary>
	public bool BottomUp;

	/// <summary>Statistics of the render.</summary>
	public RenderStats Stats;

	/// <summary>
	/// Shaders the frame needs are still compiling in the background: Borealis drew stand-ins and the image is not final.
	/// Render again until it is false when the final image matters (tests, screenshots).
	/// </summary>
	public bool ShadersPending;

	/// <summary>
	/// The environment's tone mapping (RenderingServer.EnvironmentToneMapper: linear, reinhard, filmic, aces, agx), exposure and
	/// white. The image is linear scene referred HDR: the host's composite pass applies them.
	/// </summary>
	public int ToneMapper;

	/// <inheritdoc cref="ToneMapper"/>
	public float Exposure = 1, White = 1;
}

/// <summary>Draw statistics (RenderingServer.viewport_get_render_info): main pass, and shadow passes apart.</summary>
public struct RenderStats
{
	/// <summary>Draw calls and primitives (triangles, lines, points) of the main pass; the shadow fields count the shadow passes.</summary>
	public long Calls, Primitives, ShadowObjects, ShadowCalls, ShadowPrimitives;
}

/// <summary>
/// Turns frames of the protocol (<see cref="FrameData"/>) into images with Borealis. Engine independent: owns the
/// resource tables (meshes, materials, textures...), keyed by the ids of the frames. Not thread safe: use it from the
/// rendering thread only. The areas live in their own files, for the feature tracks to fill: <c>Geometry.cs</c> (meshes),
/// <c>Materials.cs</c>, <c>Textures.cs</c>, <c>Instances.cs</c>, <c>Lights.cs</c>, <c>EnvironmentState.cs</c>.
/// </summary>
public sealed partial class SceneRenderer : IDisposable
{
	/// <summary>Targets kept for sizes seen lately (a resizing window makes many).</summary>
	const int MaxTargets = 3;

	readonly BorealisDevice device;
	readonly RendererSettings settings;
	readonly RenderWorld world = new();
	readonly HashSet<string> warned = new();
	readonly Dictionary<(int, int), (ViewTarget Target, long Used)> targets = new();
	readonly RenderView view = new() { Name = "Iron.Borealis" };
	byte[] pixels = Array.Empty<byte>();
	long renders;
	bool disposed;

	internal TextureTable Textures { get; }
	internal MaterialTable Materials { get; }
	internal MeshTable Meshes { get; }
	internal MultiMeshTable Others { get; }
	internal InstanceTable Instances { get; }
	internal GeometryState Geometry { get; }
	internal LightState Lights { get; }
	internal EnvironmentState Environment { get; }
	internal BorealisDevice Device => device;
	internal RenderWorld World => world;
	internal RendererSettings Settings => settings;

	/// <summary>Creates the renderer on a device.</summary>
	public SceneRenderer( BorealisDevice device, RendererSettings settings )
	{
		ArgumentNullException.ThrowIfNull( device );
		this.device = device;
		this.settings = settings ?? new RendererSettings();
		Textures = new TextureTable( this );
		Materials = new MaterialTable( this );
		Meshes = new MeshTable( this );
		Others = new MultiMeshTable();
		Instances = new InstanceTable( this );
		Geometry = new GeometryState( this );
		Lights = new LightState( this );
		Environment = new EnvironmentState( this );
		// Borealis' reflections read a BRDF table the vendored content does not have (patch 0008).
		global::Borealis.ViewEnvironment.BrdfLookup = device.Backend.CreateTexture( new global::Borealis.TextureDesc { Width = BrdfLookup.Size, Height = BrdfLookup.Size, Depth = 1, Format = global::Borealis.TextureFormat.RGBA16161616F, Samples = 1, Mips = 1, Data = BrdfLookup.Pixels() }, "brdf lookup" );
	}

	/// <summary>Number of resources held, for tests and diagnostics.</summary>
	public (int Textures, int Materials, int Meshes, int Instances, int InWorld) Counts => (Textures.Count, Materials.Count, Meshes.Count, Instances.Count, Instances.InWorldCount);

	/// <summary>Reports a problem once per <paramref name="key"/> through <see cref="RendererSettings.Message"/>.</summary>
	internal void Warn( string key, string text )
	{
		if ( !warned.Add( key ) ) return;
		settings.Message?.Invoke( $"Iron.Borealis: {text}" );
	}

	/// <summary>
	/// Applies the resource upserts and frees of <paramref name="frame"/> and renders it. The returned pixels stay valid
	/// until the next call to <see cref="Render"/> or <see cref="Dispose"/>.
	/// </summary>
	public RenderResult Render( FrameData frame )
	{
		var result = RenderMapped( frame, out var mapped );
		if ( pixels.Length < mapped.Length ) pixels = GC.AllocateUninitializedArray<byte>( mapped.Length );
		mapped.CopyTo( pixels );
		int colorBytes = result.RowPitch * result.Height;
		result.Pixels = pixels.AsMemory( 0, colorBytes );
		result.Depth = pixels.AsMemory( colorBytes, mapped.Length - colorBytes );
		return result;
	}

	// For immediate consumption by the native compositor. Only the public API needs a managed copy.
	internal RenderResult RenderMapped( FrameData frame, out ReadOnlySpan<byte> mapped )
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		ArgumentNullException.ThrowIfNull( frame );
		renders++;

		// The order of bridge.js: frees, then upserts (textures before the materials that use them), then transforms.
		Free( frame.Freed );
		foreach ( var t in frame.Textures ) Textures.Upsert( t );
		foreach ( var s in frame.Skies ) Others.Upsert( s );
		foreach ( var m in frame.Materials ) Materials.Upsert( m );
		foreach ( var m in frame.Meshes ) Meshes.Upsert( m );
		foreach ( var m in frame.MultiMeshes ) Others.Upsert( m );
		foreach ( var s in frame.Skeletons ) Others.Upsert( s );
		foreach ( var i in frame.Instances ) Instances.Upsert( i );
		Instances.Move( frame.MovedIds, frame.MovedTransforms );
		Lights.SetCasters( frame.ShadowCasters );
		Geometry.Flush();

		ApplyDecals( frame.Decals );
		Lights.Apply( frame, world.Lighting );
		Environment.Apply( frame, world.Lighting );
		Lights.ApplyDebug( frame, world.Lighting );
		Instances.Update( frame.Visible, Lights.Casters, Lights.CastAll, out var calls, out var primitives, out var casters );

		var region = frame.Region;
		var width = Math.Max( 1, region is { Length: >= 4 } ? region[2] : frame.Width );
		var height = Math.Max( 1, region is { Length: >= 4 } ? region[3] : frame.Height );
		SetView( frame, width, height );
		if ( frame.Camera.World is { Length: >= 16 } cameraWorld ) Instances.ApplyBillboards( cameraWorld );

		var target = TargetFor( width, height );
		device.SubmitFrame( world, view, target );
		WaitForShaders( target );
		mapped = device.ReadMappedRgba16F( target, out _, out _, depth: frame.ReadDepth );

		return new RenderResult
		{
			Width = width,
			Height = height,
			RowPitch = width * 8,
			BottomUp = false,
			ShadersPending = device.HasPendingShaderWork,
			ToneMapper = Environment.ToneMapper,
			Exposure = Environment.Exposure,
			White = Environment.White,
			Stats = new RenderStats
			{
				Calls = calls,
				Primitives = primitives,
				ShadowObjects = (long)casters * Lights.ShadowLights,
				ShadowCalls = (long)casters * Lights.ShadowLights,
				ShadowPrimitives = 0,
			},
		};
	}

	TimeSpan shaderWaited;
	bool shaderWaitGaveUp;

	/// <summary>
	/// While the frame's shaders compile (stand-ins are drawn), draws it again, up to <see cref="RendererSettings.ShaderWait"/>, for
	/// the first <see cref="RendererSettings.ShaderWaitFrames"/> frames and within <see cref="RendererSettings.ShaderWaitTotal"/> overall.
	/// Resources are not upserted again: only the draw repeats. Gives up once, with a message, when the time is over.
	/// </summary>
	void WaitForShaders( ViewTarget target )
	{
		if ( settings.ShaderWait <= TimeSpan.Zero || renders > settings.ShaderWaitFrames || shaderWaitGaveUp || !device.HasPendingShaderWork ) return;
		device.Gpu.WaitIdle();
		var clock = System.Diagnostics.Stopwatch.StartNew();
		var limit = TimeSpan.FromTicks( Math.Min( settings.ShaderWait.Ticks, Math.Max( 0, ( settings.ShaderWaitTotal - shaderWaited ).Ticks ) ) );
		while ( clock.Elapsed < limit )
		{
			System.Threading.Thread.Sleep( 20 );
			device.Render( world, view, target );
			if ( !device.HasPendingShaderWork ) break;
		}

		shaderWaited += clock.Elapsed;
		if ( !device.HasPendingShaderWork )
		{
			if ( clock.Elapsed > TimeSpan.FromSeconds( 2 ) ) Warn( "shader wait took", $"frame {renders} waited {clock.Elapsed.TotalSeconds:F1} s for shaders (compiled at run time: not covered by the build's precompile)" );
			return;
		}

		shaderWaitGaveUp = shaderWaited >= settings.ShaderWaitTotal;
		Warn( "shader wait", $"shaders were still compiling after waiting {clock.Elapsed.TotalSeconds:F0} s (frame {renders}, {shaderWaited.TotalSeconds:F0} s waited in all); the image shows stand-ins" );
	}

	/// <summary>The camera of <paramref name="frame"/>: position, rotation, the explicit projection, planes and clear colour.</summary>
	void SetView( FrameData frame, int width, int height )
	{
		var camera = frame.Camera;
		var (position, rotation) = Space.Camera( camera.World );
		view.Position = position;
		view.Rotation = rotation;
		view.Projection = Space.Projection( camera.Proj );
		view.ZNear = Space.Length( camera.Near );
		view.ZFar = Space.Length( camera.Far );
		view.Viewport = new Rect( 0, 0, width, height );
		view.Orthographic = camera.Ortho;
		view.Wireframe = frame.Debug == FrameEnums.DebugWireframe;
		// The depth prepass fills the faces, so the lines behind them would fail the depth test and the lines on them z-fight (dashes).
		device.Renderer.DepthPrepass = !view.Wireframe;
		if ( camera.Ortho )
		{
			view.OrthoSize = new Vector2( 2f / camera.Proj[0], 2f / camera.Proj[5] ) * Space.Inches;
		}
		else if ( camera.Proj[0] > 0 )
		{
			view.FieldOfView = 2 * MathF.Atan( 1f / camera.Proj[0] ) * 180f / MathF.PI;
		}

		view.ClearColor = Environment.Clear;
		view.Fog = Environment.Fog;
		// Tone mapping is the composite pass's: this is linear HDR.
		view.ToneMapScalar = 1;
		view.Time = frame.Time;
	}

	ViewTarget TargetFor( int width, int height )
	{
		var key = (width, height);
		if ( targets.TryGetValue( key, out var cached ) )
		{
			targets[key] = (cached.Target, renders);
			return cached.Target;
		}

		while ( targets.Count >= MaxTargets )
		{
			var oldest = default( (int, int) );
			var used = long.MaxValue;
			foreach ( var (k, v) in targets )
			{
				if ( v.Used >= used ) continue;
				used = v.Used;
				oldest = k;
			}

			targets[oldest].Target.Dispose();
			targets.Remove( oldest );
		}

		var created = device.CreateTarget( width, height );
		targets[key] = (created, renders);
		return created;
	}

	/// <summary>Frees resources outside of a render (<see cref="FrameData.Freed"/> semantics).</summary>
	public void Free( FreedData freed )
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		if ( freed is null ) return;
		foreach ( var id in freed.Instances ) Instances.Free( id );
		foreach ( var id in freed.Meshes ) Meshes.Free( id );
		foreach ( var id in freed.Materials ) Materials.Free( id );
		foreach ( var id in freed.MultiMeshes ) Others.FreeMultiMesh( id );
		foreach ( var id in freed.Skeletons ) Others.FreeSkeleton( id );
		foreach ( var id in freed.Skies )
		{
			Others.FreeSky( id );
			Environment.FreeSky( id );
		}

		foreach ( var id in freed.Lights ) Lights.Free( id );
		foreach ( var id in freed.Textures ) Textures.Free( id );
	}

	/// <summary>Releases all GPU resources.</summary>
	public void Dispose()
	{
		if ( disposed ) return;
		disposed = true;
		TrimDecals( 0 );
		Lights.Dispose();
		Environment.Dispose();
		Instances.Dispose();
		Geometry.Dispose();
		Meshes.Dispose();
		Materials.Dispose();
		Textures.Dispose();
		foreach ( var (target, _) in targets.Values ) target.Dispose();
		targets.Clear();
	}
}
