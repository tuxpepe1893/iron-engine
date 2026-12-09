using System;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Godot.SourceGenerators
{
    /// <summary>
    /// What a generator sees when it runs: the compilation, the build properties, and the sinks for generated
    /// sources and diagnostics. The generators are <see cref="IIncrementalGenerator"/>s that register one source
    /// output over the compilation and the analyzer config options; this carries both into the generation code,
    /// with the member names the code used when it ran on the legacy <c>GeneratorExecutionContext</c>.
    /// </summary>
    internal readonly struct GeneratorContext
    {
        private readonly SourceProductionContext _output;

        public GeneratorContext(SourceProductionContext output, Compilation compilation, AnalyzerConfigOptionsProvider options)
        {
            _output = output;
            Compilation = compilation;
            AnalyzerConfigOptions = options;
        }

        public Compilation Compilation { get; }

        public AnalyzerConfigOptionsProvider AnalyzerConfigOptions { get; }

        public CancellationToken CancellationToken => _output.CancellationToken;

        public void AddSource(string hintName, string source) => _output.AddSource(hintName, source);

        public void AddSource(string hintName, SourceText source) => _output.AddSource(hintName, source);

        public void ReportDiagnostic(Diagnostic diagnostic) => _output.ReportDiagnostic(diagnostic);

        /// <summary>Runs <paramref name="execute"/> for every compilation, with the build properties of the project.</summary>
        public static void Register(IncrementalGeneratorInitializationContext context, Action<GeneratorContext> execute)
        {
            var inputs = context.CompilationProvider.Combine(context.AnalyzerConfigOptionsProvider);
            context.RegisterSourceOutput(inputs, (output, input) => execute(new GeneratorContext(output, input.Left, input.Right)));
        }
    }
}
