using System.IO;

namespace Borealis.Backend;

/// <summary>
/// Where the engine keeps its own binaries on this platform: the native folder under <c>game/bin</c> (Slang,
/// spirv_optimizer) and the managed tools beside the application.
/// </summary>
internal static class EngineFolders
{
	/// <summary>The native folder's name under <c>game/bin</c>: <c>win64</c>, <c>linuxsteamrt64</c> or <c>osxarm64</c>.</summary>
	public static string Native { get; } = OperatingSystem.IsWindows() ? "win64" : OperatingSystem.IsMacOS() ? "osxarm64" : "linuxsteamrt64";

	/// <summary>
	/// Iron Engine: a folder to use as the native folder whatever the game folder is, set before the first <see cref="BackendDevice"/>
	/// is made. Null keeps upstream's <c>game/bin/&lt;native&gt;</c>. Lets a host keep Slang (downloaded, not committed) apart from the content.
	/// </summary>
	public static string NativeFolder { get; set; }

	/// <summary><paramref name="game"/>'s native folder, <c>game/bin/win64</c> on Windows (or <see cref="NativeFolder"/>).</summary>
	public static string NativeIn( string game ) => NativeFolder is { Length: > 0 } folder ? folder : Path.Combine( game, "bin", Native );

	/// <summary>A native library's file name: <c>slang.dll</c> on Windows, <c>libslang.so</c> on Linux.</summary>
	public static string Library( string name ) => OperatingSystem.IsWindows() ? $"{name}.dll" : OperatingSystem.IsMacOS() ? $"lib{name}.dylib" : $"lib{name}.so";

	/// <summary>One of the engine's executables: <c>ShaderCompiler.exe</c> on Windows, <c>ShaderCompiler</c> elsewhere.</summary>
	public static string Executable( string name ) => OperatingSystem.IsWindows() ? $"{name}.exe" : name;

	/// <summary>
	/// Iron Engine: where the shader and pass caches (<c>borealissurfaces</c>, <c>borealispasses</c>, ...) are kept, set before
	/// the first <see cref="BackendDevice"/> is made. Null keeps upstream's <c>&lt;game&gt;/.source2</c>, which is inside the install
	/// folder; a host that can't write there (an editor install, an exported game) names a writable folder instead.
	/// </summary>
	public static string CacheRoot { get; set; }

	/// <summary>The cache folder <paramref name="name"/>: under <see cref="CacheRoot"/> if it's set, else <c>.source2</c> in <paramref name="game"/>.</summary>
	public static string CacheIn( string game, string name ) => CacheRoot is { Length: > 0 } root ? Path.Combine( root, name ) : Path.Combine( game, ".source2", name );
}
