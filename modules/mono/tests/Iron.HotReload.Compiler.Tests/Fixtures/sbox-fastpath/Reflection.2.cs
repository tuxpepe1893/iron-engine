// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/Reflection.<version>.cs @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
using System.IO;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	public int Main( StringWriter output )
	{
		output.Write( typeof(Program).Assembly.FullName );

		return 1;
	}
}
