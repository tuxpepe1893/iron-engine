using Iron.HotReload;
using static H;

internal static partial class Cases
{
    // Lambdas, closures, local functions and events are mapped by Roslyn's generated-name ordinals.
    private static void Delegates()
    {
        Add("Lambda kinds", () =>
        {
            const string before = "public class C { public int N = 2; public Func<int> Static() => () => 1; public Func<int> Instance() => () => N * 10; public Func<int> Closure() { int local = 5; return () => local + N; } public Func<int,int> Local() { int Twice(int x) => x * 2; return Twice; } }";
            using var fx = Build(before, before.Replace("=> 1;", "=> 100;").Replace("N * 10", "N * 11").Replace("x * 2", "x * 3"));
            var c = fx.Create("C"); Fx.Set(c, "N", 4);
            var staticLambda = (Func<int>)Fx.Call(c, "Static")!; var instance = (Func<int>)Fx.Call(c, "Instance")!;
            var closure = (Func<int>)Fx.Call(c, "Closure")!; var local = (Func<int, int>)Fx.Call(c, "Local")!;
            var moved = fx.Mig(c)!;
            var m = fx.Mig<Func<int>>(staticLambda); Check(m() == 100 && m.Method.DeclaringType!.Assembly == fx.New.Entry, "static lambda not rebound");
            var i = fx.Mig<Func<int>>(instance); Check(i() == 44 && ReferenceEquals(i.Target, moved), "instance-capturing lambda must run on the migrated instance with the new body");
            var cl = fx.Mig<Func<int>>(closure); Check(cl() == 9 && !ReferenceEquals(cl.Target, closure.Target), "closure display class not migrated");
            var lf = fx.Mig<Func<int, int>>(local); Check(lf(5) == 15, "local function not rebound");
            Check(staticLambda() == 1 && instance() == 40, "old delegates changed");
        });

        Add("Lambda ordinals shift when lambdas are added before", () =>
        {
            const string before = "public class C { public Func<int> A() => () => 1; public Func<int> B() => () => 2; }";
            const string after = "public class C { public Func<int> Extra() => () => 99; public Func<int> A() => () => 11; public Func<int> B() => () => 22; }";
            using var fx = Build(before, after);
            var c = fx.Create("C");
            Check(fx.Mig<Func<int>>(Fx.Call(c, "A")!)() == 11 && fx.Mig<Func<int>>(Fx.Call(c, "B")!)() == 22, "lambdas are matched by their scope method, not by position");
        });

        Add("Multicast and events", () =>
        {
            const string before = "public class C { public event Action Fired; public static event Action Global; public List<string> Log = new(); void A() => Log.Add(\"a\"); public void Hook() { Fired += A; Fired += () => Log.Add(\"lambda\"); Global += () => { }; } public void Raise() => Fired?.Invoke(); public int GlobalCount() => Global?.GetInvocationList().Length ?? 0; }";
            using var fx = Build(before, before.Replace("Log.Add(\"a\")", "Log.Add(\"A2\")").Replace("\"lambda\"", "\"lambda2\""));
            var c = fx.Create("C"); Fx.Call(c, "Hook");
            var moved = fx.Mig(c)!;
            Fx.Call(moved, "Raise");
            var log = (List<string>)Fx.Get(moved, "Log")!;
            Check(log.SequenceEqual(new[] { "A2", "lambda2" }), "multicast event not rebound: " + string.Join(",", log));
            fx.MigrateStatics("C");
            Check((int)Fx.Call(moved, "GlobalCount")! == 1, "static event subscription lost");
        });

        Add("Delegate to removed lambda errors when invoked", () =>
        {
            using var fx = Build("public class C { public Func<int> L() => () => 3; }", "public class C { }");
            var c = fx.Create("C");
            var lambda = (Func<int>)Fx.Call(c, "L")!;
            var moved = fx.Mig<Func<int>>(lambda);
            H.Throws<NotImplementedException>(() => moved(), "removed lambda must throw when called");
            Check(fx.Ctx.Result.Warnings.Any(), "removed lambda not reported");
            using var strict = Build("public class C { public Func<int> L() => () => 3; }", "public class C { }", MigrationOptions.StrictOptions);
            H.Throws<ReloadRejectedException>(() => strict.Mig(Fx.Call(strict.Create("C"), "L")), "strict migration kept a removed lambda");
        });

        Add("Lambda signature change", () =>
        {
            using var fx = Build("public class C { public Func<int,int> L() => x => x; }", "public class C { public Func<string,int> L() => x => 1; }");
            var moved = fx.Mig(Fx.Call(fx.Create("C"), "L"));
            try { ((Delegate)moved).DynamicInvoke(1); throw new Exception("signature change must produce an error delegate"); }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is NotImplementedException) { }
        });

        Add("Delegates to methods", () =>
        {
            const string before = "public class C { public int V = 3; public int Inst(int x) => x + V; public static int Stat(int x) => x * 2; public Func<int,int> I() => Inst; public Func<int,int> S() => Stat; public Func<int,int> Bound(C other) => other.Inst; }";
            using var fx = Build(before, before.Replace("x + V", "x + V + 1000").Replace("x * 2", "x * 3"));
            var c = fx.Create("C"); var other = fx.Create("C"); Fx.Set(other, "V", 50);
            var i = fx.Mig<Func<int, int>>(Fx.Call(c, "I")); var s = fx.Mig<Func<int, int>>(Fx.Call(c, "S"));
            var b = fx.Mig<Func<int, int>>(Fx.Call(c, "Bound", other));
            Check(i(1) == 1004 && s(2) == 6 && b(1) == 1051, $"method delegates not rebound: {i(1)} {s(2)} {b(1)}");
            Check(b.Target!.GetType().Assembly == fx.New.Entry, "delegate target not migrated");
        });

        Add("Generic scope lambdas", () =>
        {
            const string before = "public class G<T> { public T V; public Func<T> L() => () => V; public Func<int> K() { int k = 1; return () => k; } } public class C { public static Func<T> M<T>(T value) => () => value; public Func<string> Use() => M(\"s\"); }";
            using var fx = Build(before, before.Replace("() => k;", "() => k + 100;"));
            var g = Activator.CreateInstance(fx.OldType("G`1").MakeGenericType(typeof(int)))!; Fx.Set(g, "V", 7);
            var lambda = (Func<int>)Fx.Call(g, "L")!;
            var moved = fx.Mig<Func<int>>(lambda);
            Check(moved() == 7 && ((object)moved.Target!).GetType().Assembly == fx.New.Entry, "lambda in generic type");
            var kv = fx.Mig<Func<int>>(Fx.Call(g, "K"))();
            Check(kv == 101, "closure in generic type returned " + kv);
            Check(fx.Mig<Func<string>>(Fx.Call(fx.Create("C"), "Use"))() == "s", "generic method lambda");
        });

        Add("Constructor, static and nested scopes", () =>
        {
            const string before = "public class C { public Func<int> FromCtor; public static Func<int> FromStatic = () => 4; public Func<Func<int>> Nested = () => () => 5; public C() { int v = 9; FromCtor = () => v; } }";
            using var fx = Build(before, before.Replace("=> v;", "=> v + 1;").Replace("() => 4", "() => 40").Replace("() => () => 5", "() => () => 50"));
            var c = fx.Create("C");
            var moved = fx.Mig(c)!;
            Check(((Func<int>)Fx.Get(moved, "FromCtor")!)() == 10, "ctor lambda");
            Check(((Func<Func<int>>)Fx.Get(moved, "Nested")!)()() == 50, "nested lambda");
            fx.MigrateStatics("C");
            Check(((Func<int>)Fx.GetStatic(fx.NewType("C"), "FromStatic")!)() == 40, "static field lambda");
        });

        Add("Anonymous types", () =>
        {
            using var fx = Build("public class C { public object A = new { X = 1, Y = \"a\" }; public object B = new { P = 1 }; public object D = new { Gone = 1 }; }",
                                 "public class C { public object A = new { X = 1, Y = \"a\" }; public object B = new { P = 1, Q = 2 }; public object D = new { Other = 1 }; }");
            var moved = fx.Mig(fx.Create("C"))!;
            var a = Fx.Get(moved, "A")!;
            Check(a.GetType().Assembly == fx.New.Entry && a.GetType().GetProperty("Y")!.GetValue(a)!.Equals("a"), "unchanged anonymous type");
            Check(Fx.Get(moved, "D") == null || Fx.Get(moved, "D")!.GetType().GetProperty("Gone") == null, "changed anonymous type kept");
        });

        Add("Compiler generated read-only list", () =>
        {
            using var fx = Build("public class C { public IEnumerable<int> Items; public C() { int x = 1; Items = [x, 2, 3]; } }", "public class C { public IEnumerable<int> Items; public C() { int x = 1; Items = [x, 2, 3]; } }");
            var moved = fx.Mig(fx.Create("C"))!;
            Check(((IEnumerable<int>)Fx.Get(moved, "Items")!).SequenceEqual(new[] { 1, 2, 3 }), "collection expression type not mapped");
        });
    }
}
