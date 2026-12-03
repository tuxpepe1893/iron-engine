// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/SignatureTypes.<version>.cs @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
using System.IO;

namespace TestPackage;

public record ExampleType(int Property);

public class Program : CompilingTests.IProgram
{
	public ExampleType ExampleMethod( ExampleType parameter )
	{
		return new ExampleType( parameter.Property + 1 );
	}

	public int Main( StringWriter output )
	{
		return ExampleMethod( new ExampleType( 0 ) ).Property;
	}
}
