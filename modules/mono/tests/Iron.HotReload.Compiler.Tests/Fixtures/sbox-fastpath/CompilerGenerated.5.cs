// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/CompilerGenerated.<version>.cs @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	public int Main( StringWriter output )
	{

		AsyncMethod( output ).Wait();
		return 0;
	}

	public async Task AsyncMethod( StringWriter output )
	{
		await Task.CompletedTask;

		output.Write( "Hello Blorld!" );
	}
}
