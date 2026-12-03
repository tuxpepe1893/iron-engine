// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/Overloads.<version>.cs @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
using System.IO;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	public int Main( StringWriter output, int extraParam )
	{
		output.Write( "Hello World!" );
		return 1;
	}

	public int Main( StringWriter output )
	{
		return 0;
	}
}
