using System.Text;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Godot.SourceGenerators
{
    [Generator]
    public class GodotPluginsInitializerGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            GeneratorContext.Register(context, Execute);

        private static void Execute(GeneratorContext context)
        {
            if (context.IsGodotToolsProject() || context.IsGodotSourceGeneratorDisabled("GodotPluginsInitializer"))
                return;

            // The generated entry point calls into GodotSharp.
            if (!context.Compilation.ReferencesGodotSharp())
                return;

            var preservation = new StringBuilder();
            // Script constructors, RPC attributes and generated metadata entry
            // points are invoked by the engine rather than normal managed calls.
            // Root those script types precisely, never the complete game or API assembly.
            foreach (var assembly in context.Compilation.SourceModule.ReferencedAssemblySymbols.Prepend(context.Compilation.Assembly))
            {
                if (!SymbolEqualityComparer.Default.Equals(assembly, context.Compilation.Assembly)
                    && !assembly.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "Godot.AssemblyHasScriptsAttribute"))
                    continue;
                foreach (var type in EnumerateTypes(assembly.GlobalNamespace))
                {
                    if (!type.InheritsFrom("GodotSharp", GodotClasses.GodotObject)) continue;
                    preservation.Append("[global::System.Diagnostics.CodeAnalysis.DynamicDependency(")
                        .Append("global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors | ")
                        .Append("global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicConstructors | ")
                        .Append("global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods | ")
                        .Append("global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicMethods, ")
                        .Append(SymbolDisplay.FormatLiteral(MetadataName(type), true)).Append(", ")
                        .Append(SymbolDisplay.FormatLiteral(assembly.Name, true)).Append(")]\n");
                }
            }

            string source =
                @"using System;
using System.Runtime.InteropServices;
using Godot.Bridge;
using Godot.NativeInterop;

namespace GodotPlugins.Game
{
    internal static partial class Main
    {
        [UnmanagedCallersOnly(EntryPoint = ""godotsharp_game_main_init"")]
        // IRON_SCRIPT_PRESERVATION
        private static godot_bool InitializeFromGameProject(IntPtr godotDllHandle, IntPtr outManagedCallbacks,
            IntPtr unmanagedCallbacks, int unmanagedCallbacksSize)
        {
            try
            {
                NativeFuncs.Initialize(unmanagedCallbacks, unmanagedCallbacksSize);

                Marshaling.Initialize();

                DllImportResolver dllImportResolver = new GodotDllImportResolver(godotDllHandle).OnResolveDllImport;

                var coreApiAssembly = typeof(global::Godot.GodotObject).Assembly;

                NativeLibrary.SetDllImportResolver(coreApiAssembly, dllImportResolver);

                ManagedCallbacks.Create(outManagedCallbacks);

                var projectAssembly = typeof(global::GodotPlugins.Game.Main).Assembly;
#if DEBUG
                if (DevelopmentReload.Enabled)
                {
                    HotReloadBridge.Enable();
                    AlcReloadCfg.Configure(true);
                    projectAssembly = DevelopmentReload.Load(projectAssembly.Location, null, exported: true) ?? projectAssembly;
                }
#endif
                ScriptManagerBridge.LookupScriptsInAssembly(projectAssembly);

                return godot_bool.True;
            }
            catch (Exception e)
            {
                global::System.Console.Error.WriteLine(e);
                return false.ToGodotBool();
            }
        }
    }
}
";

            source = source.Replace("// IRON_SCRIPT_PRESERVATION", preservation.ToString());
            context.AddSource("GodotPlugins.Game.generated",
                SourceText.From(source, Encoding.UTF8));
        }

        private static IEnumerable<INamedTypeSymbol> EnumerateTypes(INamespaceOrTypeSymbol container)
        {
            foreach (var member in container.GetMembers())
            {
                if (member is INamedTypeSymbol type) yield return type;
                if (member is INamespaceOrTypeSymbol nested)
                    foreach (var descendant in EnumerateTypes(nested)) yield return descendant;
            }
        }

        private static string MetadataName(INamedTypeSymbol type)
        {
            if (type.ContainingType != null) return MetadataName(type.ContainingType) + "+" + type.MetadataName;
            return type.ContainingNamespace.IsGlobalNamespace ? type.MetadataName :
                type.ContainingNamespace.ToDisplayString() + "." + type.MetadataName;
        }
    }
}
