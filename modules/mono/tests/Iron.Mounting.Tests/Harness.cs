using System.Reflection;
using Iron.Mounting;

namespace Iron.Mounting.Tests;

/// <summary>Marks a test method. Every marked method in the assembly runs.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class MountTestAttribute : Attribute;

internal sealed class TestFailure(string message) : Exception(message);

internal static class T
{
    public static void Check(bool condition, string message)
    {
        if (!condition)
            throw new TestFailure(message);
    }

    public static void Eq<TValue>(TValue expected, TValue actual, string what)
    {
        if (!EqualityComparer<TValue>.Default.Equals(expected, actual))
            throw new TestFailure($"{what}: expected <{expected}>, got <{actual}>");
    }

    public static void SequenceEq<TValue>(IEnumerable<TValue> expected, IEnumerable<TValue> actual, string what)
    {
        var e = expected.ToArray();
        var a = actual.ToArray();
        if (!e.SequenceEqual(a))
            throw new TestFailure($"{what}: expected [{string.Join(", ", e)}], got [{string.Join(", ", a)}]");
    }

    public static void Throws<TException>(Action action, string what) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new TestFailure($"{what}: expected {typeof(TException).Name}");
    }

    /// <summary>A scratch directory that is deleted afterwards.</summary>
    public sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "iron-mounting-" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Path);

        public string File(string relative, string content = "")
        {
            var full = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            try { Directory.Delete(Path, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

internal static class Runner
{
    public static readonly List<(MountLogLevel Level, string Source, string Message)> Logged = new();

    public static int Run()
    {
        MountLogging.Sink = (level, source, message) =>
        {
            lock (Logged) Logged.Add((level, source, message));
        };

        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<MountTestAttribute>() is not null)
            .OrderBy(m => m.DeclaringType!.Name, StringComparer.Ordinal)
            .ThenBy(m => m.Name, StringComparer.Ordinal)
            .ToArray();

        int passed = 0, failed = 0;
        foreach (var test in tests)
        {
            var name = $"{test.DeclaringType!.Name}.{test.Name}";
            lock (Logged) Logged.Clear();
            try
            {
                test.Invoke(null, null);
                passed++;
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception e)
            {
                failed++;
                var inner = e is TargetInvocationException { InnerException: { } i } ? i : e;
                Console.WriteLine($"FAIL {name}: {inner}");
            }
        }

        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 && passed > 0 ? 0 : 1;
    }
}
