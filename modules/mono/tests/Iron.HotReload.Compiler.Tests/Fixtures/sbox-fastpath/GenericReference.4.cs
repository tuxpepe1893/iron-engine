// Copyright (c) 2025 Facepunch Studios Ltd, MIT License.
// From Facepunch/sbox-public engine/Tests/Sandbox.Test.Unit/Data/code/fastpath/GenericReference.<version>.cs @ d8a8c6cefb6c5a98015e435745b914e911a53f9a.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TestPackage;

public record Example( int Property );

public class Program : CompilingTests.IProgram
{
	public IDictionary<int, Example> Dict { get; } = new Dictionary<int, Example>();

	public int Main( StringWriter output )
	{
		output.Write( $"Count: {((Dictionary<int, Example>)Dict).Count}" );


		Dict[1] = new Example( 123 );

		var query = Dict.Where( x => x.Value.Property < 200 );
		var items = query.ToList();

		return items.Count;
	}
}
