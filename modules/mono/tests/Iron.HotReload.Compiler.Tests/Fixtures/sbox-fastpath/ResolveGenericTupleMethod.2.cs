// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/ResolveGenericTupleMethod.<version>.cs @ d8a8c6cefb6c5a98015e435745b914e911a53f9a.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Sandbox;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	public static class ExampleClass<T>
	{
		public static void ExampleMethod( T value )
		{

		}
	}

	public int Main( StringWriter output )
	{
		ExampleClass<(int, int)[]>.ExampleMethod( default );

		return 1;
	}
}
