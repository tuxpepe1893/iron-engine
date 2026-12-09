namespace Iron.HotReload.Delta.Tests;

internal static class Sources
{
    public const string Counter = @"
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace T
{
    public class Counter
    {
        public static List<Counter> All = new List<Counter>();
        public static int Created;
        public int Field = 10;
        public string Marker;
        public Counter() { Marker = ""ctor-1""; Created++; All.Add(this); }
        public static int Static() => 1;
        public int Instance() => Field * 2;
        public int Prop { get { return Field + 1; } set { Field = value; } }
        public int Expression => Field + 7;
        public Func<int> MakeLambda() { int local = Field; return () => local + Field + 100; }
        public async Task<int> AsyncWork(Task gate) { await gate; return 1; }
        public async Task<int> AsyncOptional(Task gate, int extra = 5, string tag = ""t"") { await gate; return extra; }
        public static T Identity<T>(T value) { return value; }
        public int Two() => 1;
    }
}";

    /// <summary>A type a strict reload accepts (no plain async methods), with the fingerprint the source generator would emit for the lambda owner MakeLambda.</summary>
    public const string StrictCounter = @"
using System;
[assembly: Iron.HotReload.ReloadLambdaOwner(""T.Counter"", ""MakeLambda"", ""fingerprint-1"")]
namespace T
{
    public class Counter
    {
        public int Field = 10;
        public Func<int> MakeLambda() { int local = Field; return () => local + Field + 100; }
    }
}";

    /// <summary>An assembly carrying the metadata NativeDependenciesGenerator writes (for a body that uses the native class Node).</summary>
    public const string NativeUse = @"
[assembly: System.Reflection.AssemblyMetadata(""Iron.NativeDependencies.Version"", ""1"")]
[assembly: System.Reflection.AssemblyMetadata(""Iron.NativeDependencies.Class"", ""Node"")]
namespace T
{
    public class User
    {
        public static string Use() { return ""Node""; }
    }
}";

    /// <summary>A closed generic type with static state that no method touches until a delta makes M read it.</summary>
    public const string GenericStatic = @"
namespace T
{
    public class G<TValue> { public static int N; }
    public class C
    {
        public static int M() => 0;
        public static int Plain;
    }
}";
}
