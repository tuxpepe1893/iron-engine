using System;
using Iron.Borealis;

// Iron.Borealis.Precompile <game dir> <slang dir> <scratch dir>
if ( args.Length != 3 )
{
	Console.Error.WriteLine( "usage: Iron.Borealis.Precompile <game dir: core/shaders, iron/shaders> <slang dir> <scratch dir>" );
	return 2;
}

var failed = ShaderPrecompiler.Run( args[0], args[1], args[2], Console.WriteLine );
Console.WriteLine( failed == 0 ? "Shader precompile done." : $"Shader precompile: {failed} source(s) failed." );
return failed == 0 ? 0 : 1;
