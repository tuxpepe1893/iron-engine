using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Godot.SourceGenerators;

var framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Where(p => !Path.GetFileName(p).StartsWith("Microsoft.CodeAnalysis") && Path.GetFileName(p) != "Newtonsoft.Json.dll"
        && p != typeof(NativeDependenciesGenerator).Assembly.Location && p != System.Reflection.Assembly.GetExecutingAssembly().Location)
    .Select(p => MetadataReference.CreateFromFile(p)).ToArray();
var stub = CSharpCompilation.Create("GodotSharp", new[] { CSharpSyntaxTree.ParseText("""
namespace Godot {
 [System.AttributeUsage(System.AttributeTargets.Class)] public sealed class GodotClassNameAttribute : System.Attribute { public GodotClassNameAttribute(string name) {} }
 [GodotClassName("Object")] public class GodotObject {}
 public class Node : GodotObject {}
 public class Node3D : Node {}
 public class BoxMesh : GodotObject {}
 public class RigidBody3D : Node3D {}
 public static class ClassDB { public static GodotObject Instantiate(string name) => null; }
 public static class GD { public static T Load<T>(string path) => default; }
 public class StringName {}
 public class ResourceResidencyGroup {}
 public struct Vector3 {}
 [GodotClassName("Engine")] public class EngineInstance : GodotObject {}
 public static class Engine { private static StringName NativeName; public static EngineInstance Singleton => null; public static int Frames => 0; }
}
""") }, framework, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
using var image = new MemoryStream();
if (!stub.Emit(image).Success) throw new Exception("Stub compilation failed");
var refs = framework.Concat(new[] { MetadataReference.CreateFromImage(image.ToArray()) }).ToArray();
string Analyze(string source, IEnumerable<MetadataReference>? references = null) {
 var compilation = CSharpCompilation.Create("Game", new[] { CSharpSyntaxTree.ParseText(source) }, references ?? refs,
     new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
 var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
 if (errors.Length > 0) throw new Exception(string.Join("\n", errors.Select(d => d.ToString())));
 GeneratorDriver driver = CSharpGeneratorDriver.Create(new NativeDependenciesGenerator().AsSourceGenerator());
 driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);
 if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || updated.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
     throw new Exception(string.Join("\n", diagnostics.Concat(updated.GetDiagnostics())));
 return driver.GetRunResult().GeneratedTrees.Single().ToString();
}
void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
var basic = Analyze("using Alias = Godot.RigidBody3D; class Game : Godot.Node3D { Alias body = new(); Godot.BoxMesh[] meshes; }");
foreach (string name in new[] { "Object", "Node", "Node3D", "RigidBody3D", "BoxMesh" })
 Require(basic.Contains("\"Iron.NativeDependencies.Class\", \"" + name + "\""), "Missing " + name);
Require(!basic.Contains(NativeDependenciesGenerator.UnresolvedKey), "Framework references should be resolved");
var paths = Analyze("class Game { void Run() { Godot.ClassDB.Instantiate(\"Camera3D\"); Godot.GD.Load<Godot.Node>(\"res://arena.tscn\"); } }");
Require(paths.Contains("\"Camera3D\""), "Literal native construction");
Require(paths.Contains("\"res://arena.tscn\""), "Literal resource");
Require(!paths.Contains("\"Iron.NativeDependencies.Class\", \"GD\""), "Managed helpers are not native classes");
var helpers = Analyze("class Game { Godot.ResourceResidencyGroup group; Godot.Vector3 vector; int Frames => Godot.Engine.Frames; }");
Require(!helpers.Contains("\"Iron.NativeDependencies.Class\", \"ResourceResidencyGroup\""), "Managed residency helper is not a ClassDB dependency");
Require(helpers.Contains("\"Iron.NativeDependencies.Class\", \"Engine\""), "Generated singleton facade remains a native dependency");
var dynamicUse = Analyze("class Game { void Run(string path, dynamic value) { Godot.GD.Load<Godot.Node>(path); Godot.ClassDB.Instantiate(path); value.Foo(); System.Activator.CreateInstance(typeof(Game)); } }");
foreach (string reason in new[] { "Dynamic resource path", "Dynamic ClassDB", "Dynamic dispatch", "Reflection or runtime code generation" })
 Require(dynamicUse.Contains(reason), "Missing conservative retention: " + reason);
var constraints = Analyze("class Game<T> where T : Godot.BoxMesh { T field; }");
Require(constraints.Contains("\"BoxMesh\""), "Generic constraints");
Require(Analyze("class Game { [System.Runtime.InteropServices.DllImport(\"plugin\")] static extern void Native(); }")
    .Contains("Native import requires native-class preservation"), "Native imports remain conservative in library manifests");
// The .NET 11 shared framework includes the Microsoft.Extensions abstractions (issue #183): they count as framework
// references when signed with the .NET libraries key and loaded from a Microsoft.NETCore.App pack, but an unsigned
// assembly that only borrows the name, or a signed copy the game ships itself (a NuGet package), is a third-party
// dependency without a manifest.
var primitives = framework.OfType<PortableExecutableReference>().FirstOrDefault(r => Path.GetFileName(r.FilePath) == "Microsoft.Extensions.Primitives.dll");
if (primitives != null)
{
 Require(!Analyze("class Game { Microsoft.Extensions.Primitives.StringValues values; }").Contains(NativeDependenciesGenerator.UnresolvedKey), "Shared-framework Microsoft.Extensions references should be resolved");
 var shippedCopy = MetadataReference.CreateFromImage(File.ReadAllBytes(primitives.FilePath!));
 var shippedRefs = refs.Where(r => (r as PortableExecutableReference)?.FilePath != primitives.FilePath).Concat(new[] { shippedCopy });
 Require(Analyze("class Game { Microsoft.Extensions.Primitives.StringValues values; }", shippedRefs).Contains(NativeDependenciesGenerator.UnresolvedKey), "A signed Microsoft.Extensions copy outside the framework packs stays unresolved");
}
var impostorImage = new MemoryStream();
Require(CSharpCompilation.Create("Microsoft.Extensions.Impostor", new[] { CSharpSyntaxTree.ParseText("namespace Impostor { public class Thing {} }") }, framework,
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(impostorImage).Success, "Impostor compilation");
var impostorRefs = refs.Concat(new[] { MetadataReference.CreateFromImage(impostorImage.ToArray()) });
Require(Analyze("class Game { Impostor.Thing thing; }", impostorRefs).Contains(NativeDependenciesGenerator.UnresolvedKey), "Unsigned Microsoft.Extensions lookalike stays unresolved");
Console.WriteLine("NATIVE_DEPENDENCY_ANALYZER_PASS: aliases, inheritance, arrays, generics, paths, dynamic dispatch, reflection");

var aotCompilation = CSharpCompilation.Create("Game", new[] { CSharpSyntaxTree.ParseText("""
namespace Gameplay {
    public class Actor : Godot.Node { private void HiddenRpc() {} }
    public class Holder { private class Nested<T> : Godot.Node {} }
    public class Unrelated { public void Unused() {} }
}
""") }, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
GeneratorDriver aotDriver = CSharpGeneratorDriver.Create(new GodotPluginsInitializerGenerator());
aotDriver = aotDriver.RunGenerators(aotCompilation);
var aotResult = aotDriver.GetRunResult();
Require(!aotResult.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error), "AOT generator execution");
string aotSource = aotResult.GeneratedTrees.Single().ToString();
Require(aotSource.Contains("\"Gameplay.Actor\""), "Engine-invoked script members preserved");
Require(aotSource.Contains("\"Gameplay.Holder+Nested`1\""), "Nested generic metadata identity");
Require(!aotSource.Contains("\"Gameplay.Unrelated\""), "Unrelated code is not rooted");
Require(!aotSource.Contains("DynamicallyAccessedMemberTypes.All"), "Nested delegates and enums must remain trimmable");
Require(aotSource.Contains("EntryPoint = \"godotsharp_game_main_init\""), "Native game entry point preserved");
Console.WriteLine("AOT_SCRIPT_PRESERVATION_PASS: precise script roots, nested generic types, unrelated types remain trimmable");

var emitted = CSharpCompilation.Create("WithManifest", new[] { CSharpSyntaxTree.ParseText(basic), CSharpSyntaxTree.ParseText("class NeverExecute { static NeverExecute() { throw new System.Exception(); } }") }, framework,
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
string directory = Path.Combine(AppContext.BaseDirectory, "metadata-" + Guid.NewGuid());
Directory.CreateDirectory(directory);
string assemblyPath = Path.Combine(directory, "Game.dll");
try {
 var receipt = emitted.Emit(assemblyPath);
 Require(receipt.Success, "Manifest assembly compilation");
 var manifest = GodotTools.Export.NativeDependencyManifest.Read(assemblyPath);
 Require(manifest.IsComplete && manifest.Classes.Contains("RigidBody3D"), "Metadata-only read");
 File.WriteAllBytes(Path.Combine(directory, "GodotSharp.dll"), image.ToArray());
 var late = CSharpCompilation.Create("Generated", new[] {
     CSharpSyntaxTree.ParseText(Analyze("class Entry {}")),
     CSharpSyntaxTree.ParseText("class LateGenerated : Godot.GodotObject { Godot.BoxMesh mesh; Godot.ResourceResidencyGroup group; Godot.Vector3 vector; int Frames => Godot.Engine.Frames; }")
 }, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
 Require(late.Emit(assemblyPath).Success, "Late-generated source emission");
 manifest = GodotTools.Export.NativeDependencyManifest.Read(assemblyPath);
 Require(manifest.IsComplete && manifest.Classes.Contains("Object") && manifest.Classes.Contains("BoxMesh"), "Compiled generated references and native aliases");
 Require(manifest.Classes.Contains("Engine") && !manifest.Classes.Contains("ResourceResidencyGroup") && !manifest.Classes.Contains("Vector3"), "Compiled singleton facades are retained without treating managed helpers or structs as native classes");
 var literalLoads = late.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class LiteralLoads { void Run() { Godot.GD.Load<Godot.Node>(\"res://generated.tscn\"); Godot.ClassDB.Instantiate(\"Camera3D\"); } }"));
 Require(literalLoads.Emit(assemblyPath).Success, "Generated literal dependency calls compile");
 manifest = GodotTools.Export.NativeDependencyManifest.Read(assemblyPath);
 Require(manifest.IsComplete && manifest.Resources.Contains("res://generated.tscn") && manifest.Classes.Contains("Camera3D"), "Compiled literal targets are retained without disabling safe stripping");
 var mixedLoads = literalLoads.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class DynamicLoad { void Run(string path) { Godot.GD.Load<Godot.Node>(path); } }"));
 Require(mixedLoads.Emit(assemblyPath).Success, "Mixed literal and dynamic calls compile");
 Require(!GodotTools.Export.NativeDependencyManifest.Read(assemblyPath).IsComplete, "One literal call cannot hide another dynamic call to the same member");
 var conditionalLoad = late.WithOptions(late.Options.WithOptimizationLevel(OptimizationLevel.Release)).AddSyntaxTrees(CSharpSyntaxTree.ParseText("class ConditionalLoad { void Run(bool choose, string path) { Godot.GD.Load<Godot.Node>(choose ? path : \"res://literal.tscn\"); } }"));
 Require(conditionalLoad.Emit(assemblyPath).Success, "Conditional dependency calls compile");
 Require(!GodotTools.Export.NativeDependencyManifest.Read(assemblyPath).IsComplete, "Branches that bypass literal producers remain conservative");
 var delegatedLoad = literalLoads.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class DelegateLoad { System.Func<string, Godot.Node> Factory => Godot.GD.Load<Godot.Node>; }"));
 Require(delegatedLoad.Emit(assemblyPath).Success, "Delegate dependency calls compile");
 Require(!GodotTools.Export.NativeDependencyManifest.Read(assemblyPath).IsComplete, "Taking a dependency loader's address cannot be proven by a separate literal call");
 var resolver = late.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Resolver { void Register() { System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(Resolver).Assembly, (name, assembly, path) => System.IntPtr.Zero); } }"));
 Require(resolver.Emit(assemblyPath).Success, "Resolver registration compilation");
 Require(GodotTools.Export.NativeDependencyManifest.Read(assemblyPath).IsComplete, "Registering the SDK-style resolver does not itself load native dependencies");
 var nativeResolver = late.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Resolver { void Register() { System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(Resolver).Assembly, (name, assembly, path) => System.Runtime.InteropServices.NativeLibrary.Load(name)); } }"));
 Require(nativeResolver.Emit(assemblyPath).Success, "Native-loading resolver compilation");
 Require(!GodotTools.Export.NativeDependencyManifest.Read(assemblyPath).IsComplete, "Native loads inside a registered resolver remain conservative");
 var unsafeLate = late.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class MoreGenerated { void Run(string name) { Godot.ClassDB.Instantiate(name); } }"));
 Require(unsafeLate.Emit(assemblyPath).Success, "Late-generated dynamic invocation");
 Require(!GodotTools.Export.NativeDependencyManifest.Read(assemblyPath).IsComplete, "Unobserved generated dynamic calls must retain native classes");
 var library = CSharpCompilation.Create("GameLibrary", new[] { CSharpSyntaxTree.ParseText("public class Lib : Godot.RigidBody3D {}") }, refs,
     new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
 using var libraryImage = new MemoryStream();
 Require(library.Emit(libraryImage).Success, "Library compilation");
 Require(Analyze("class Entry {}", refs.Concat(new[] { MetadataReference.CreateFromImage(libraryImage.ToArray()) })).Contains("No native dependency manifest: GameLibrary"), "Unanalysed libraries");
 library = library.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Analyze("class Lib : Godot.RigidBody3D {}")));
 libraryImage.SetLength(0);
 Require(library.Emit(libraryImage).Success, "Annotated library compilation");
 Require(Analyze("class Entry {}", refs.Concat(new[] { MetadataReference.CreateFromImage(libraryImage.ToArray()) })).Contains("\"RigidBody3D\""), "Referenced library manifest propagation");
 library = library.WithOptions(library.Options.WithAllowUnsafe(true)).AddSyntaxTrees(CSharpSyntaxTree.ParseText(
     "public unsafe class GeneratedNativeCall { public void Run(delegate* unmanaged<void> target) { target(); } public int Literal() => 41; }"));
 libraryImage.SetLength(0);
 Require(library.Emit(libraryImage).Success, "Generated library function pointer compilation");
 File.WriteAllBytes(Path.Combine(directory, "GameLibrary.dll"), libraryImage.ToArray());
 var withLibrary = refs.Concat(new[] { MetadataReference.CreateFromImage(libraryImage.ToArray()) }).ToArray();
 var consumer = CSharpCompilation.Create("Consumer", new[] {
     CSharpSyntaxTree.ParseText("public class Consumer { public Lib Value; }"),
     CSharpSyntaxTree.ParseText(Analyze("class Consumer { Lib value; }", withLibrary))
 }, withLibrary, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
 Require(consumer.Emit(assemblyPath).Success, "Library consumer compilation");
 var indirectManifest = GodotTools.Export.NativeDependencyManifest.Read(assemblyPath);
 Require(indirectManifest.Unresolved.Any(reason => reason.Contains("Indirect compiled call")), "Transitive generated IL calls are analyzed");
 File.WriteAllText(assemblyPath, "invalid executable");
 Require(!GodotTools.Export.NativeDependencyManifest.Read(assemblyPath).IsComplete, "Invalid assemblies must remain conservative");
} finally { Directory.Delete(directory, true); }
Console.WriteLine("NATIVE_DEPENDENCY_METADATA_PASS: metadata-only decoding, generated code, aliases, dependencies, corrupt assembly fallback");

Require(GodotTools.Export.ExportOptimization.PublishProperties(0, false).Length == 0, "Default exports preserve project properties");
Require(GodotTools.Export.ExportOptimization.PublishProperties(1, true).Contains("PublishAot=false"), "Explicit managed selection");
Require(GodotTools.Export.ExportOptimization.PublishProperties(2, true).Contains("NativeLib=Shared"), "NativeAOT native-library entry point");
Require(GodotTools.Export.ExportOptimization.PublishProperties(1, false, 1, 1).Contains("ServerGarbageCollection=false"), "Workstation GC can be measured independently of release optimization");
Require(GodotTools.Export.ExportOptimization.PublishProperties(1, true, 2, 2).Contains("PublishReadyToRun=true"), "Explicit managed ReadyToRun experiment");
foreach (int runtime in new[] { 0, 2 }) {
 try {
  GodotTools.Export.ExportOptimization.PublishProperties(runtime, true, 0, 2);
  throw new Exception("Ambiguous or NativeAOT ReadyToRun override was accepted");
 } catch (InvalidOperationException error) when (error.Message.Contains("explicit Managed .NET")) { }
}
string reportDirectory = Path.Combine(AppContext.BaseDirectory, "report-" + Guid.NewGuid());
Directory.CreateDirectory(reportDirectory);
try {
 string app = Path.Combine(reportDirectory, "LargeGame.app");
 Directory.CreateDirectory(app);
 using (var payload = System.IO.File.Create(Path.Combine(app, "content.pck"))) payload.SetLength(2_000_000_000);
 GodotTools.Export.ExportOptimization.WriteReport(app, 1, true, 1_000_000_000, 1_000_000_000);
 string report = System.IO.File.ReadAllText(app + ".iron-export.json");
 Require(report.Contains("above_recommendation"), "Large games remain exportable and advisory");
 Require(report.Contains("unverified"), "Memory is never inferred from installed size");
 GodotTools.Export.ExportOptimization.WriteReport(app, 1, true, 0, 0);
 Require(System.IO.File.ReadAllText(app + ".iron-export.json").Contains("disabled"), "Advisory targets can be disabled");
 string publish = Path.Combine(reportDirectory, "publish");
 string symbols = Path.Combine(reportDirectory, "symbols");
 Directory.CreateDirectory(Path.Combine(publish, "Game.dylib.dSYM", "Contents", "Resources", "DWARF"));
 File.WriteAllText(Path.Combine(publish, "Game.pdb"), "portable symbols");
 File.WriteAllText(Path.Combine(publish, "Game.dll"), "game code");
 File.WriteAllText(Path.Combine(publish, "Game.dylib.dSYM", "Contents", "Resources", "DWARF", "Game"), "native symbols");
 GodotTools.Export.ExportOptimization.PreserveSymbols(publish, symbols);
 Require(Directory.GetFiles(symbols, "*", SearchOption.AllDirectories).Length == 2, "Preserve managed and native symbols outside the game");
 Require(!File.Exists(Path.Combine(symbols, "Game.dll")), "Symbol archive does not duplicate runtime binaries");
 GodotTools.Export.ExportOptimization.WriteReport(app, 1, true, 0, 0, symbols);
 report = File.ReadAllText(app + ".iron-export.json");
 Require(report.Contains("Game.pdb") && report.Contains("sha256"), "External symbols have file identity in the export report");
} finally { Directory.Delete(reportDirectory, true); }
Console.WriteLine("EXPORT_OPTIMIZATION_PASS: explicit runtime selection and advisory-only size targets");
