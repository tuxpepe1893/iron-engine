// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/MixedGenericMethod.<version>.cs @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
using System;
using System.IO;

namespace TestPackage;

public class GenericClass<T1>
{
	public string Greet<T2>( T1 arg1, T2 arg2 )
	{
		return $"Hello {arg1} {arg2}";
	}
}

public class Program : CompilingTests.IProgram
{
	public int Main( StringWriter output )
	{
		var inst = new GenericClass<int>();

		output.Write( inst.Greet( 35, "Blorld" ) );

		return 0;
	}
}
