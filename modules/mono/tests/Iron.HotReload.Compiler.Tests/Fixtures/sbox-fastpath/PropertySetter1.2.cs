// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/PropertySetter1.<version>.cs @ 28ee8249131622d4dfd60be0ffe606ccbed57f14.
using System.IO;

namespace TestPackage;

public class Program : CompilingTests.IProgram
{
	private string _backingField;

	public string Message
	{
		set
		{
			_backingField = value.Replace( "World", "Blorld" );
		}
	}


	public int Main( StringWriter output )
	{
		Message = "Hello World!";

		output.Write( _backingField );
		return 0;
	}
}
