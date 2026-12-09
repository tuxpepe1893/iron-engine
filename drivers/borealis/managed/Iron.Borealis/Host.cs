#if IRON_GODOT
using System;
using System.Runtime.InteropServices;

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
/// </summary>
public static unsafe class Host
{
	/// <summary>The ABI version this assembly implements (BOREALIS_BACKEND_ABI_VERSION).</summary>
	public const uint AbiVersion = 1;

	/// <summary>
	/// Fills the BorealisBackendFunctions struct at <paramref name="functionTable"/> (abi_version, initialize, render,
	/// free_resources, shutdown) with pointers to this class's functions. Called once, through reflection.
	/// </summary>
	/// <param name="functionTable">Pointer to the native struct.</param>
	/// <param name="contentRoot">Borealis game folder, the default when initialize() gets none.</param>
	/// <param name="nativeDir">The folder with the Slang libraries.</param>
	public static void Register( nint functionTable, string contentRoot, string nativeDir )
	{
		throw new NotImplementedException();
	}
}
#endif
