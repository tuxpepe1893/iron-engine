using System.Diagnostics;
using System.Reflection.Metadata;
using Iron.HotReload.Delta.Tests;

// The runtime reads DOTNET_MODIFIABLE_ASSEMBLIES once at start, so the suites run in child processes with the
// variable set (supported) and removed (unsupported) no matter how this one was started.
if (args.Length >= 2 && args[0] == "--suite")
    return args[1] switch
    {
        "supported" => Suites.Supported(),
        "unsupported" => Suites.Unsupported(),
        _ => 2,
    };

if (args.Length >= 1 && args[0] == "--bench") return ErikFuryBench.Run();
if (args.Length >= 2 && args[0] == "--emit-fixture") return Fixture.Emit(args[1]);

var exit = 0;
foreach (var (suite, modifiable) in new[] { ("supported", true), ("unsupported", false) })
{
    var start = new ProcessStartInfo(Environment.ProcessPath!);
    var host = Path.GetFileNameWithoutExtension(Environment.ProcessPath!);
    if (host.Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Suites).Assembly.Location);
    start.ArgumentList.Add("--suite");
    start.ArgumentList.Add(suite);
    start.Environment.Remove("DOTNET_MODIFIABLE_ASSEMBLIES");
    if (modifiable) start.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
    using var process = Process.Start(start)!;
    process.WaitForExit();
    if (process.ExitCode != 0) { Console.Error.WriteLine($"suite '{suite}' failed ({process.ExitCode})"); exit = 1; }
}
if (exit == 0) Console.WriteLine("IRON_HOT_RELOAD_DELTA_PASS");
return exit;
