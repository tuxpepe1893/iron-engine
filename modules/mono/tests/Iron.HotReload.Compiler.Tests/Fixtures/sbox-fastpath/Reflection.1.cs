// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/Reflection.<version>.cs @ d8a8c6cefb6c5a98015e435745b914e911a53f9a.
using System.IO;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	public int Main( StringWriter output )
	{
		output.Write( typeof(Program).Assembly.FullName );

		return 0;
	}
}
