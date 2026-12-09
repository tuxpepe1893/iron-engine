// ---------------------------------------------------------------------------------------------------------------------
// IRON ENGINE STUB: this is the only file in thirdparty/borealis/engine/Sandbox.System that is not an upstream
// Facepunch/sbox-public file. It stands in for what upstream's Sandbox.System would pull in from NuGet packages
// (NLog logging, attribute packs, Assembly.cs), so that this slim assembly has zero package references.
// ---------------------------------------------------------------------------------------------------------------------
global using System;
global using System.Collections.Generic;
global using System.Diagnostics;
global using System.Linq;
global using System.Text;
global using System.Text.Json;
global using static Sandbox.Internal.GlobalSystemNamespace;
using System.Runtime.CompilerServices;

// Same as upstream Assembly.cs for the assemblies that are vendored here.
[assembly: InternalsVisibleTo( "Borealis" )]

namespace Sandbox.Diagnostics
{
	/// <summary>Minimal stand-in for upstream's NLog-backed Logger: writes to stderr, Trace is dropped.</summary>
	public class Logger
	{
		readonly string name;
		public Logger( string name ) { this.name = name; }
		public void Trace( object message ) { }
		public void Info( object message ) => System.Console.Error.WriteLine( $"[{name}] {message}" );
		public void Warning( object message ) => System.Console.Error.WriteLine( $"[{name}] warning: {message}" );
		public void Error( object message ) => System.Console.Error.WriteLine( $"[{name}] error: {message}" );
	}
}

namespace Sandbox
{
	// Upstream defines these in Attributes/ActionGraphs.cs on top of the Facepunch.ActionGraphs package. They only mark
	// members for the visual-scripting editor, so here they are empty markers with the same signatures.
	[AttributeUsage( AttributeTargets.Method )]
	public sealed class PureAttribute : Attribute { }

	// Editor metadata attributes (upstream: Attributes/EditorAtributes.cs, Attributes/UtilityAttributes.cs). Markers only.
	[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
	public class HideAttribute : Attribute { }


	[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
	public class ActionGraphNodeAttribute : Attribute
	{
		public ActionGraphNodeAttribute() { }
		public ActionGraphNodeAttribute( string name ) { }
	}

	[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
	public sealed class ActionGraphIncludeAttribute : Attribute
	{
		public ActionGraphIncludeAttribute() { }
		public ActionGraphIncludeAttribute( bool autoExpand ) { }
		public bool AutoExpand { get; set; }
	}
}

// Upstream declares these in the global namespace (Attributes/EditorAtributes.cs).
[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
public class TitleAttribute : Attribute { public TitleAttribute( string title ) { } }

[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
public class DescriptionAttribute : Attribute { public DescriptionAttribute( string description ) { } }

[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
public class GroupAttribute : Attribute { public GroupAttribute( string group ) { } }

[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
public class CategoryAttribute : Attribute { public CategoryAttribute( string category ) { } }

[AttributeUsage( AttributeTargets.All, AllowMultiple = true )]
public class IconAttribute : Attribute { public IconAttribute( string icon ) { } }

// The Humanizer package's metric formatter, which upstream's NumberExtensions.ToMetric calls (1100 -> "1.1k").
namespace Humanizer
{
	public static class MetricNumeralExtensions
	{
		public static string ToMetric( double input, int? decimals = null )
		{
			string[] suffix = { "", "k", "M", "G", "T" };
			int i = 0;
			while ( System.Math.Abs( input ) >= 1000 && i < suffix.Length - 1 ) { input /= 1000; i++; }
			return (decimals is int d ? System.Math.Round( input, d ) : input).ToString( System.Globalization.CultureInfo.InvariantCulture ) + suffix[i];
		}
	}
}
