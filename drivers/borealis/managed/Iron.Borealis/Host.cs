#if IRON_GODOT
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Godot;
using Godot.NativeInterop;

namespace Iron.Borealis;

/// <summary>C mirror of BorealisRenderOutput (drivers/borealis/borealis_backend.h).</summary>
[StructLayout( LayoutKind.Sequential )]
public unsafe struct NativeRenderOutput
{
	/// <summary>Fields, in order.</summary>
	public int Width, Height, Format, Flags;

	/// <summary>Pixel memory, valid until the next render.</summary>
	public void* Pixels;

	/// <summary>Bytes per row.</summary>
	public long RowPitch;
}

/// <summary>C mirror of BorealisRenderStats.</summary>
[StructLayout( LayoutKind.Sequential )]
public struct NativeRenderStats
{
	/// <summary>Fields, in order.</summary>
	public long Calls, Primitives, ShadowObjects, ShadowCalls, ShadowPrimitives;
}

/// <summary>
/// The managed end of the native contract (drivers/borealis/borealis_backend.h): implements the function table with
/// [UnmanagedCallersOnly] functions. GodotPlugins.InitializeBorealis loads this assembly and calls <see cref="Register"/>.
/// No exception crosses the boundary: a failure is reported once with GD.PushError (then every 600th time) and the
/// function returns false, which the engine answers by drawing no 3D.
/// </summary>
public static unsafe class Host
{
	/// <summary>The ABI version this assembly implements (BOREALIS_BACKEND_ABI_VERSION).</summary>
	public const uint AbiVersion = 1;

	static string defaultContentRoot = "";
	static string defaultNativeDir = "";
	static BorealisDevice device;
	static SceneRenderer renderer;
	static int errors;

	/// <summary>
	/// Fills the BorealisBackendFunctions struct at <paramref name="functionTable"/> (abi_version, initialize, render,
	/// free_resources, shutdown) with pointers to this class's functions. Called once, through reflection.
	/// </summary>
	/// <param name="functionTable">Pointer to the native struct.</param>
	/// <param name="contentRoot">Borealis game folder, the default when initialize() gets none.</param>
	/// <param name="nativeDir">The folder with the Slang libraries (empty: <c>&lt;contentRoot&gt;/bin/&lt;native&gt;</c>).</param>
	public static void Register( nint functionTable, string contentRoot, string nativeDir )
	{
		// The engine hosts the runtime without an application path, so AppContext.BaseDirectory is empty; Borealis probes
		// below it for its native libraries (meshoptimizer, Vulkan, Slang), so point it at the folder of this assembly.
		if ( string.IsNullOrEmpty( AppContext.BaseDirectory ) && System.IO.Path.GetDirectoryName( typeof( Host ).Assembly.Location ) is { Length: > 0 } home )
			AppContext.SetData( "APP_CONTEXT_BASE_DIRECTORY", home + System.IO.Path.DirectorySeparatorChar );
		defaultContentRoot = contentRoot ?? "";
		defaultNativeDir = nativeDir ?? "";
		// struct { uint32 abi_version; (padding) initialize; render; free_resources; shutdown; }
		var table = (byte*)functionTable;
		*(uint*)table = AbiVersion;
		*(delegate* unmanaged<byte*, byte*, byte*, void*, byte>*)(table + sizeof( nint )) = &Initialize;
		*(delegate* unmanaged<void*, NativeRenderOutput*, NativeRenderStats*, byte>*)(table + 2 * sizeof( nint )) = &Render;
		*(delegate* unmanaged<void*, void>*)(table + 3 * sizeof( nint )) = &FreeResources;
		*(delegate* unmanaged<void>*)(table + 4 * sizeof( nint )) = &Shutdown;
	}

	[UnmanagedCallersOnly]
	static byte Initialize( byte* contentRootUtf8, byte* nativeDirUtf8, byte* cacheDirUtf8, void* settings )
	{
		try
		{
			if ( renderer is not null ) return 1;
			var contentRoot = Utf8( contentRootUtf8 );
			var nativeDir = Utf8( nativeDirUtf8 );
			var cacheDir = Utf8( cacheDirUtf8 );
			if ( contentRoot.Length == 0 ) contentRoot = defaultContentRoot;
			if ( nativeDir.Length == 0 ) nativeDir = defaultNativeDir;

			var frameSettings = new FrameSettings();
			var validation = false;
			if ( settings is not null )
			{
				using var variant = Variant.CreateCopyingBorrowed( *(godot_variant*)settings );
				if ( variant.VariantType == Variant.Type.Dictionary )
				{
					using var dictionary = variant.AsGodotDictionary();
					frameSettings = FrameReader.ReadSettings( dictionary );
					validation = dictionary.TryGetValue( "validation", out var v ) && v.VariantType == Variant.Type.Bool && v.AsBool();
				}
			}

			if ( !BorealisDevice.IsSupported )
			{
				GD.PushWarning( "Borealis: no Vulkan device is available, 3D will not be drawn." );
				return 0;
			}

			device = new BorealisDevice( new BorealisDeviceOptions
			{
				ContentDir = contentRoot,
				SlangDir = nativeDir.Length == 0 ? null : nativeDir,
				CacheDir = cacheDir.Length == 0 ? null : cacheDir,
				Validation = validation,
				Message = Log,
			} );
			var (shaderWait, shaderWaitFrames) = ShaderWaitPolicy();
			renderer = new SceneRenderer( device, new RendererSettings
			{
				ShaderWait = shaderWait,
				ShaderWaitFrames = shaderWaitFrames,
				ShaderWaitTotal = TimeSpan.FromMinutes( 10 ),
				ShadowFilter = frameSettings.ShadowFilter,
				MaxShadowedDirectionalLights = frameSettings.MaxDirectionalShadows,
				ReflectionResolution = frameSettings.PmremSize,
				Validation = validation,
				Message = Log,
			} );
			Iron.Rendering.Renderer3DStatus.ShadersPending = () => device?.HasPendingShaderWork ?? false;
			return 1;
		}
		catch ( Exception e )
		{
			Fail( "initialize", e );
			Cleanup();
			return 0;
		}
	}

	/// <summary>
	/// What a frame does about shaders still compiling (README, "Shader precompile"). A movie capture (<c>--write-movie</c>) and
	/// <c>IRON_BOREALIS_WAIT_SHADERS=&lt;seconds&gt;</c> wait for every frame, so no stand-in is recorded; anything else (the editor,
	/// a game) waits for its first three frames only, at most five seconds each. <c>IRON_BOREALIS_WAIT_SHADERS=0</c> never waits.
	/// </summary>
	static (TimeSpan Wait, int Frames) ShaderWaitPolicy()
	{
		if ( double.TryParse( System.Environment.GetEnvironmentVariable( "IRON_BOREALIS_WAIT_SHADERS" ), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds ) )
			return (TimeSpan.FromSeconds( Math.Max( 0, seconds ) ), int.MaxValue);
		foreach ( var argument in OS.GetCmdlineArgs() )
		{
			if ( argument == "--write-movie" || argument.StartsWith( "--write-movie=", StringComparison.Ordinal ) ) return (TimeSpan.FromSeconds( 180 ), int.MaxValue);
		}

		return (TimeSpan.FromSeconds( 5 ), 3);
	}

	[UnmanagedCallersOnly]
	static byte Render( void* frameVariant, NativeRenderOutput* output, NativeRenderStats* stats )
	{
		try
		{
			if ( renderer is null || frameVariant is null ) return 0;
			FrameData frame;
			using ( var variant = Variant.CreateCopyingBorrowed( *(godot_variant*)frameVariant ) )
			{
				using var dictionary = variant.AsGodotDictionary();
				frame = FrameReader.Read( dictionary );
			}

			var result = renderer.Render( frame );
			// The pixel array is pinned (renderer.Render allocates it on the pinned object heap) and replaced only by a
			// later Render, so the pointer stays valid as the contract says.
			output->Width = result.Width;
			output->Height = result.Height;
			output->Format = 0;
			output->Flags = result.BottomUp ? 1 : 0;
			output->Pixels = Unsafe.AsPointer( ref MemoryMarshal.GetReference( result.Pixels.Span ) );
			output->RowPitch = result.RowPitch;
			if ( stats is not null )
			{
				stats->Calls = result.Stats.Calls;
				stats->Primitives = result.Stats.Primitives;
				stats->ShadowObjects = result.Stats.ShadowObjects;
				stats->ShadowCalls = result.Stats.ShadowCalls;
				stats->ShadowPrimitives = result.Stats.ShadowPrimitives;
			}

			return 1;
		}
		catch ( Exception e )
		{
			Fail( "render", e );
			return 0;
		}
	}

	[UnmanagedCallersOnly]
	static void FreeResources( void* freedVariant )
	{
		try
		{
			if ( renderer is null || freedVariant is null ) return;
			using var variant = Variant.CreateCopyingBorrowed( *(godot_variant*)freedVariant );
			if ( variant.VariantType != Variant.Type.Dictionary ) return;
			using var dictionary = variant.AsGodotDictionary();
			renderer.Free( FrameReader.ReadFreed( dictionary ) );
		}
		catch ( Exception e )
		{
			Fail( "free_resources", e );
		}
	}

	[UnmanagedCallersOnly]
	static void Shutdown()
	{
		try
		{
			Cleanup();
		}
		catch ( Exception e )
		{
			Fail( "shutdown", e );
		}
	}

	static void Cleanup()
	{
		var r = renderer;
		var d = device;
		renderer = null;
		device = null;
		Iron.Rendering.Renderer3DStatus.ShadersPending = null;
		try { r?.Dispose(); }
		finally { d?.Dispose(); }
	}

	static string Utf8( byte* p ) => p is null ? "" : Marshal.PtrToStringUTF8( (nint)p ) ?? "";

	static void Log( string message )
	{
		// A Slang that cannot be loaded leaves every surface undrawn: that is an error, not a warning
		if ( message.Contains( "Slang isn't at", StringComparison.Ordinal ) ) GD.PushError( $"Borealis: {message}" );
		else GD.PushWarning( $"Borealis: {message}" );
	}

	/// <summary>Reports an exception once, then every 600th time: a broken frame must not flood the log.</summary>
	static void Fail( string where, Exception e )
	{
		if ( errors++ % 600 != 0 ) return;
		try
		{
			// A failed initialize is already reported as an error by the engine side, so the detail is only a warning.
			var text = $"Borealis {where} failed ({errors} time(s)): {e}";
			if ( where == "initialize" ) GD.PushWarning( text );
			else GD.PushError( text );
		}
		catch
		{
			// Nothing else to do: no exception may leave.
		}
	}
}
#endif
