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
}
