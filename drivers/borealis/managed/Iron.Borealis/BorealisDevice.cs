using System;
using System.IO;
using System.Threading;
using Borealis;
using Borealis.Backend;
using Borealis.Gpu;
using Borealis.Content;
using Borealis.Vulkan;
using Sandbox;

namespace Iron.Borealis;

/// <summary>What <see cref="BorealisDevice"/> needs to start.</summary>
public sealed class BorealisDeviceOptions
{
	/// <summary>
	/// Borealis' "game" folder: the one with <c>core/shaders</c> (thirdparty/borealis/game in the repository,
	/// GodotSharp/Borealis/game next to the editor).
	/// </summary>
	public string ContentDir { get; init; }

	/// <summary>
	/// Further content folders, searched after <see cref="ContentDir"/>'s <c>core</c>: each holds a <c>shaders</c> folder, as
	/// <c>core</c> does. Iron's own shaders (iron_vertex_color, iron_sky_panorama) live in drivers/borealis/shaders, so the folder to
	/// name is drivers/borealis. Where the editor install puts them, <c>&lt;ContentDir&gt;/iron/shaders</c>, the folder is added
	/// without being named.
	/// </summary>
	public string[] ExtraContentDirs { get; init; }

	/// <summary>
	/// The folder holding the Slang libraries (thirdparty/slang/&lt;platform&gt;, from misc/scripts/install_slang.py). Null
	/// uses <c>&lt;ContentDir&gt;/bin/&lt;native&gt;</c> (linuxsteamrt64, win64, osxarm64), where the editor install puts them.
	/// </summary>
	public string SlangDir { get; init; }

	/// <summary>
	/// A writable folder for the compiled shader caches and the Vulkan pipeline cache. Null keeps Borealis' default,
	/// <c>&lt;ContentDir&gt;/.source2</c>, which is inside the install folder.
	/// </summary>
	public string CacheDir { get; init; }

	/// <summary>Enable the Vulkan validation layer if it is installed.</summary>
	public bool Validation { get; init; }

	/// <summary>Called with each Vulkan validation or driver message.</summary>
	public Action<string> Message { get; init; }
}

/// <summary>
/// An offscreen Vulkan device with a Borealis renderer on it: make materials and meshes, put them in a
/// <see cref="RenderWorld"/>, render a <see cref="RenderView"/> into a <see cref="ViewTarget"/>, and read the target's
/// RGBA16F linear pixels back. Borealis' render host is process-wide, so there is one at a time.
/// </summary>
public sealed class BorealisDevice : IDisposable
{
	static BorealisDevice current;

	readonly Device gpu;
	readonly BackendDevice backend;
	readonly RenderSystem system;
	readonly GpuTexture white;
	readonly GpuTexture flat;
	bool disposed;
	BufferHandle readback;
	long readbackSize;

	/// <summary>Whether this machine has a Vulkan loader and a device.</summary>
	public static bool IsSupported => Device.IsSupported;

	/// <summary>The Borealis device the renderer draws through.</summary>
	public BackendDevice Backend => backend;

	/// <summary>Borealis.Vulkan's device under it.</summary>
	public Device Gpu => gpu;

	/// <summary>The renderer.</summary>
	public RenderSystem Renderer => system;

	/// <summary>A 1x1 white RGBA8 texture: the default colour texture.</summary>
	public GpuTexture WhiteTexture => white;

	/// <summary>A 1x1 flat normal map (hemi-octahedral, roughness 0.5): the default normal texture.</summary>
	public GpuTexture FlatNormalTexture => flat;

	/// <summary>Live GPU buffers and textures and the bytes of GPU memory in use, for leak checks and diagnostics.</summary>
	public (int Buffers, int Textures, long BytesInUse) ResourceStats => (gpu.Buffers.Count, gpu.Textures.Count, (long)gpu.Allocator.Used);

	/// <summary>The GPU's description, for logs.</summary>
	public string Description => $"{gpu.Adapter}, driver {gpu.DriverInfo}, GPU-driven draws: {backend.GpuDriven}";

	/// <summary>Whether shaders are still compiling in the background (Borealis draws stand-ins meanwhile).</summary>
	public bool HasPendingShaderWork => backend.HasPendingShaderWork;

	/// <summary>Create the device, the content roots and the renderer.</summary>
	public BorealisDevice( BorealisDeviceOptions options )
	{
		ArgumentNullException.ThrowIfNull( options );
		ArgumentException.ThrowIfNullOrEmpty( options.ContentDir );
		if ( !Device.IsSupported ) throw new PlatformNotSupportedException( "No Vulkan device is available." );
		if ( Interlocked.CompareExchange( ref current, this, null ) is not null ) throw new InvalidOperationException( "A BorealisDevice already exists in this process." );

		try
		{
			var contentDir = Path.GetFullPath( options.ContentDir );
			if ( !Directory.Exists( Path.Combine( contentDir, "core", "shaders" ) ) ) throw new DirectoryNotFoundException( $"No core/shaders under {contentDir}" );

			var slangDir = options.SlangDir is { Length: > 0 } s ? Path.GetFullPath( s ) : null;
			EngineFolders.NativeFolder = slangDir;
			EngineFolders.CacheRoot = options.CacheDir is { Length: > 0 } c ? Path.GetFullPath( c ) : null;
			var slangFolder = EngineFolders.NativeIn( contentDir );
			if ( !File.Exists( Path.Combine( slangFolder, EngineFolders.Library( "slang" ) ) ) )
				throw new FileNotFoundException( $"The Slang libraries are not in {slangFolder}. Run misc/scripts/install_slang.py.", slangFolder );
			global::Borealis.Slang.SurfaceDeclarations.SlangDirectory = slangFolder;
			// Load Slang now (it is loaded once per process) rather than on the first compile thread: a failure is then this
			// constructor's, reported once with its reasons, and never a surface that silently draws nothing for the whole run.
			global::Borealis.Slang.SlangCompiler.RequireSlang( slangFolder );

			var cache = EngineFolders.CacheRoot;
			if ( cache is not null ) Directory.CreateDirectory( cache );
			gpu = Device.Create( new DeviceOptions
			{
				ApplicationName = "Iron.Borealis",
				Validation = options.Validation,
				Presentation = false,
				PipelineCacheFolder = cache is null ? null : Path.Combine( cache, "pipeline" ),
				Message = options.Message is { } log ? m => log( $"{m.Severity} {m.Id}: {m.Text}" ) : null,
			} );
			gpu.PipelinesOnBuilders = false;
			// On Mesa 25 llvmpipe, anisotropic samples at constant UVs can return NaNs,
			// and GPU-driven surface draws can lose the device. Mesa 26 passes both suites.
			var legacyLavapipe = gpu.Adapter.Name.StartsWith( "llvmpipe", StringComparison.OrdinalIgnoreCase )
				&& gpu.DriverInfo.StartsWith( "Mesa ", StringComparison.Ordinal )
				&& int.TryParse( gpu.DriverInfo.Split( '.' )[0].AsSpan( 5 ), out var mesaMajor ) && mesaMajor < 26;
			if ( legacyLavapipe ) gpu.SetAnisotropyLimit( 1 );

			var content = ContentFiles.FindGame( contentDir );
			content.Add( Path.Combine( contentDir, "iron" ) );
			foreach ( var extra in options.ExtraContentDirs ?? [] ) content.Add( extra );
			backend = new BackendDevice( gpu, content, allowGpuDriven: !legacyLavapipe );
			// Borealis requires a complete archive set in offline mode. Source checkouts and
			// interrupted or skipped precompiles use the bundled Slang compiler for both paths.
			if ( !File.Exists( Path.Combine( contentDir, ShaderPrecompiler.CompletionFile ) ) )
			{
				backend.Passes.UseOffline = false;
				backend.Surfaces.UseOffline = false;
			}
			// Shader and pipeline failures were silent: the surface draws a stand-in and nothing says why.
			if ( options.Message is { } report ) backend.Surfaces.Error = m => report( $"surface: {m}" );
			RenderHost.Current = new BackendRenderHost( backend );
			system = new RenderSystem { ParallelRecording = false };

			// Without compiled materials the standard surface's textures are ours to set: white colour, a flat
			// hemi-octahedral normal with roughness 0.5 in blue, white occlusion.
			white = CreateTexture( "white", 255, 255, 255, 255 );
			flat = CreateTexture( "flat", 128, 128, 128, 255 );
		}
		catch
		{
			Dispose();
			throw;
		}
	}

	/// <summary>A 1x1 RGBA8 texture.</summary>
	public GpuTexture CreateTexture( string name, byte r, byte g, byte b, byte a )
		=> backend.CreateTexture( new TextureDesc { Width = 1, Height = 1, Depth = 1, Format = TextureFormat.RGBA8888, Samples = 1, Mips = 1, Data = new byte[] { r, g, b, a } }, name );

	/// <summary>A lit material of one colour with the default white colour, flat normal and white occlusion textures.</summary>
	public GpuMaterial CreateLitMaterial( string name, Color color )
	{
		var material = backend.CreateColorMaterial( name, color );
		backend.SetTextureOnMaterial( material, "g_tColor", white );
		backend.SetTextureOnMaterial( material, "g_tNormal", flat );
		backend.SetTextureOnMaterial( material, "g_tAmbientOcclusion", white );
		return material;
	}

	/// <summary>
	/// A material from a Slang <c>.shader</c> file in the content's shaders folder (for example
	/// <c>shaders/atmosphere_sky.shader</c>, which draws the procedural sky when set as <c>SceneLighting.SkyMaterial</c>).
	/// </summary>
	public GpuMaterial CreateShaderMaterial( string shaderPath ) => backend.MaterialFromShader( shaderPath );

	/// <summary>
	/// Starts compiling a surface shader (<c>shaders/x.shader</c>) now instead of at its first draw, so it is ready (or has
	/// failed, see <paramref name="error"/>) sooner. Surfaces draw a stand-in until they are compiled.
	/// </summary>
	public bool CompileSurface( string shader, out string error )
	{
		error = null;
		var path = backend.Surfaces.ConversionFor( shader );
		if ( path is null ) { error = $"{shader}: not a surface shader"; return false; }
		if ( backend.Surfaces.Compile( path ) is null ) { error = $"{shader}: compile returned nothing"; return false; }
		return true;
	}

	/// <summary>A mesh of one triangle list with 32-bit indices. Free it with <see cref="RenderMesh.Free"/>.</summary>
	public RenderMesh CreateMesh( ReadOnlySpan<MeshVertex> vertices, ReadOnlySpan<uint> indices, GpuMaterial material, string name, bool pooled = true )
		=> BackendMesh.Create( backend, vertices, indices, material, name, pooled );

	/// <summary>A colour target (RGBA16F linear HDR) with a depth buffer.</summary>
	public ViewTarget CreateTarget( int width, int height, string name = "Iron.Borealis" )
		=> ViewTarget.Create( new Vector2Int( width, height ), 1, TextureFormat.RGBA16161616F, TextureFormat.D32FS8, name );

	/// <summary>Render one frame of <paramref name="view"/> of <paramref name="world"/> into <paramref name="target"/> and wait for it.</summary>
	public void Render( RenderWorld world, RenderView view, ViewTarget target )
	{
		SubmitFrame( world, view, target );
		gpu.WaitIdle();
	}

	internal void SubmitFrame( RenderWorld world, RenderView view, ViewTarget target )
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		gpu.BeginFrame();
		RenderHost.Current.NextFrame();
		system.Render( world, view, target );
	}

	/// <summary>
	/// Render until the shaders the scene needs have compiled (at least <paramref name="minFrames"/> frames), so the last
	/// frame is the real image and not stand-ins. Returns the frames drawn. Throws <see cref="TimeoutException"/> if the
	/// compiles are not done by <paramref name="timeout"/>.
	/// </summary>
	public int RenderUntilSettled( RenderWorld world, RenderView view, ViewTarget target, TimeSpan timeout, int minFrames = 3 )
	{
		var clock = System.Diagnostics.Stopwatch.StartNew();
		for ( int frames = 1; ; frames++ )
		{
			Render( world, view, target );
			if ( frames >= minFrames && !HasPendingShaderWork ) return frames;
			if ( clock.Elapsed > timeout ) throw new TimeoutException( $"Shaders were still compiling after {timeout.TotalSeconds:F0} s ({frames} frames)." );
			Thread.Sleep( 50 );
		}
	}

	/// <summary>The colour target's pixels as RGBA16F (4 halves a pixel, linear, row 0 at the top), after the last <see cref="Render"/>.</summary>
	public Half[] ReadRgba16F( ViewTarget target, out int width, out int height )
		=> System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>( ReadMappedRgba16F( target, out width, out height ) ).ToArray();

	/// <summary>
	/// Copies the colour target's RGBA16F pixels (4 halves a pixel, row 0 at the top) into <paramref name="destination"/>,
	/// which must hold <c>width * height * 8</c> bytes, after the last <see cref="Render"/>. Reuses one readback buffer, so
	/// it allocates nothing once the size has been seen.
	/// </summary>
	public void ReadRgba16F( ViewTarget target, Span<byte> destination, out int width, out int height )
		=> ReadMappedRgba16F( target, out width, out height, destination.Length ).CopyTo( destination );

	// The device owns this persistently mapped buffer. Consume it before another frame or readback.
	internal ReadOnlySpan<byte> ReadMappedRgba16F( ViewTarget target, out int width, out int height, int capacity = int.MaxValue, bool depth = false )
	{
		ObjectDisposedException.ThrowIf( disposed, this );
		var (texture, layout) = BackendDevice.Unwrap( target.Color );
		var info = gpu.InfoOf( texture );
		width = info.Width;
		height = info.Height;
		if ( info.Format.BytesPerBlock() != 8 ) throw new InvalidOperationException( $"The target is {info.Format}, not RGBA16F." );
		var size = checked( width * height * 8 );
		var total = depth ? checked( size + width * height * 4 ) : size;
		if ( capacity < total ) throw new ArgumentException( "destination is too small", "destination" );

		if ( readbackSize < total )
		{
			if ( readbackSize > 0 ) gpu.Destroy( readback );
			readback = gpu.CreateBuffer( new BufferInfo { Size = total, Memory = MemoryLocation.Readback, Name = "Iron.Borealis readback" } );
			readbackSize = total;
		}

		var list = gpu.BeginCommandList( QueueType.Graphics, "Iron.Borealis read back" );
		list.Barrier( TextureBarrier.Transition( texture, layout, ImageLayout.CopySource, PipelineStage.AllCommands, MemoryAccess.MemoryWrite, PipelineStage.Transfer, MemoryAccess.TransferRead ) );
		list.CopyTextureToBuffer( texture, 0, 0, readback );
		// The single-sample D32FS8 view uses four bytes per depth texel when
		// copying only the depth aspect. Both copies share the submission and fence.
		if ( depth )
		{
			var (z, previous) = BackendDevice.Unwrap( target.Depth );
			list.Barrier( TextureBarrier.Transition( z, previous, ImageLayout.CopySource, PipelineStage.AllCommands, MemoryAccess.MemoryWrite, PipelineStage.Transfer, MemoryAccess.TransferRead ) );
			list.CopyTextureToBuffer( z, 0, 0, readback, size );
			list.Barrier( TextureBarrier.Transition( z, ImageLayout.CopySource, previous, PipelineStage.Transfer, MemoryAccess.TransferRead, PipelineStage.AllCommands, MemoryAccess.MemoryRead | MemoryAccess.MemoryWrite ) );
		}
		// Back to the layout Borealis tracks, which the next frame starts from.
		list.Barrier( TextureBarrier.Transition( texture, ImageLayout.CopySource, layout, PipelineStage.Transfer, MemoryAccess.TransferRead, PipelineStage.AllCommands, MemoryAccess.MemoryRead | MemoryAccess.MemoryWrite ) );
		list.Barrier( new BufferBarrier { Buffer = readback, SourceStage = PipelineStage.Transfer, SourceAccess = MemoryAccess.TransferWrite, DestinationStage = PipelineStage.Host, DestinationAccess = MemoryAccess.HostRead } );
		// The copy follows rendering on graphics. Join any asynchronous compute work on
		// the GPU so waiting for this transfer also completes the frame.
		gpu.Flush();
		gpu.Wait( gpu.Submit( list, [gpu.LastFlushed( QueueType.Compute )] ) );
		return gpu.Map( readback )[..total];
	}

	/// <summary>Free the renderer and the device.</summary>
	public void Dispose()
	{
		if ( disposed ) return;
		disposed = true;
		system?.Dispose();
		if ( readbackSize > 0 ) gpu?.Destroy( readback );
		readbackSize = 0;
		backend?.Dispose();
		gpu?.Dispose();
		EngineFolders.NativeFolder = null;
		EngineFolders.CacheRoot = null;
		Interlocked.CompareExchange( ref current, null, this );
	}
}
