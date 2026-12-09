// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/ExecutingAssembly.<version>.cs @ d8a8c6cefb6c5a98015e435745b914e911a53f9a.
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace TestPackage;

public record Example( int Property );

public class Program : CompilingTests.IProgram
{
	public int Main( StringWriter output )
	{
		output.Write( Assembly.GetExecutingAssembly().FullName );

		return 1;
	}
}
