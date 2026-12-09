// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/AddedField.<version>.cs @ d8a8c6ce.
using System.IO;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	private int Value = 5;

	public int Main( StringWriter output )
	{
		output.Write( Value * 2 );
		return 0;
	}
}
