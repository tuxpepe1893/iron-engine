using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Borealis.Backend;
using Borealis.Slang;

namespace Iron.Borealis;

/// <summary>
/// Build time shader compile: writes Borealis' offline compiles (<c>.shader_c</c> beside each surface and pass module, keyed by
/// the compiler's identity, the source text and the text of every file it read, with relative names, so they serve any install
/// folder) for the shaders in a content folder laid out as <c>BorealisDevice</c> finds them. The runtime reads them before it
/// compiles anything, so a fresh user folder renders real materials from the first frame. See drivers/borealis/README.md,
/// "Shader precompile".
/// </summary>
public static class ShaderPrecompiler
{
	internal const string CompletionFile = "iron-shaders.complete";

	/// <summary>
	/// Compile the shaders of <paramref name="gameDir"/> (the folder with <c>core/shaders</c>, <c>iron/shaders</c>) with the Slang
	/// in <paramref name="slangDir"/>. <paramref name="scratchDir"/> holds converted sources and compile caches (not needed
	/// afterwards). Returns the number of sources that failed (0 is success).
	/// </summary>
	public static int Run( string gameDir, string slangDir, string scratchDir, Action<string> log )
	{
		gameDir = Path.GetFullPath( gameDir );
		var completion = Path.Combine( gameDir, CompletionFile );
		File.Delete( completion );
		scratchDir = Path.GetFullPath( scratchDir );
		Directory.CreateDirectory( scratchDir );
		EngineFolders.NativeFolder = Path.GetFullPath( slangDir );
		EngineFolders.CacheRoot = scratchDir;
		// OfflineShaders finds the content roots by walking up from the application folder
		AppContext.SetData( "APP_CONTEXT_BASE_DIRECTORY", gameDir + Path.DirectorySeparatorChar );
		SurfaceDeclarations.SlangDirectory = EngineFolders.NativeFolder;

		// A device without vertex wave operations (Mesa lavapipe, some software and old drivers) asks for these vertex variants
		string[] vertexDefines = ["BOREALIS_NO_VERTEX_WAVES"];
		var failed = OfflineShaders.CompileAll( gameDir, log, vertexDefines: vertexDefines );
		var iron = Path.Combine( gameDir, "iron", "shaders" );
		if ( Directory.Exists( iron ) )
		{
			var sources = Directory.EnumerateFiles( iron, "*.shader" ).Order( StringComparer.Ordinal ).ToList();
			failed += Task.WhenAll( sources.Select( async s =>
			{
				var result = await OfflineShaders.CompileGameShaderAsync( gameDir, s, log, vertexDefines ).ConfigureAwait( false );
				log?.Invoke( $"{Path.GetFileName( s )}: {result}" );
				return result == OfflineResult.Failed ? 1 : 0;
			} ) ).GetAwaiter().GetResult().Sum();
		}

		if ( failed == 0 ) File.WriteAllText( completion, "1" );
		return failed;
	}
}
