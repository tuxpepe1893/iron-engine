// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/PropertyGetter1.<version>.cs @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
using System.IO;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	public string Message
	{
		get
		{
			return "Hello Blorld!";
		}
	}


	public int Main( StringWriter output )
	{
		output.Write( Message );
		return 0;
	}
}
