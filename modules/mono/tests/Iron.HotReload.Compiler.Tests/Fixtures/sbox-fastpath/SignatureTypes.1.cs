// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/SignatureTypes.<version>.cs @ d8a8c6cefb6c5a98015e435745b914e911a53f9a.
using System.IO;

namespace TestPackage;

public record ExampleType(int Property);

public class Program : CompilingTests.IProgram
{
	public ExampleType ExampleMethod( ExampleType parameter )
	{
		return new ExampleType( parameter.Property + 0 );
	}

	public int Main( StringWriter output )
	{
		return ExampleMethod( new ExampleType( 0 ) ).Property;
	}
}
