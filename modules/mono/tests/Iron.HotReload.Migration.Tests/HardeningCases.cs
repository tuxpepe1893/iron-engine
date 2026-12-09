using Iron.HotReload;
using static H;

// Cases for the hotload fixes s&box made after the pinned revision (type confusion, delegate rebinding),
// adapted from Sandbox.Test.Unit/Hotload (Delegates.cs, Collections.cs; MIT, Facepunch/sbox-public d8a8c6ce).
internal static partial class Cases
{
    private static void Hardening()
    {
        Add("Delegate ref parameter becomes out", () =>
        {
            // A ref return can't be rebound to a delegate whose parameter became out: callers assume out can't be returned.
            using var fx = Build("public delegate ref int Echo(ref int value); public class C { public Echo Field; public static ref int Impl(ref int value) => ref value; public void Assign() { Field = Impl; } }",
                                 "public delegate ref int Echo(out int value); public class C { public Echo Field; public static ref int Impl(ref int value) => ref value; public void Assign() { } }");
            var c = fx.Create("C"); Fx.Call(c, "Assign");
            var moved = fx.Mig(c)!;
            var field = (Delegate)Fx.Get(moved, "Field")!;
            Check(field != null, "delegate field dropped");
            try { field.DynamicInvoke(new object?[] { 0 }); throw new Exception("rebinding a ref kind mismatch must produce an error delegate"); }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is NotImplementedException) { }
            Check(fx.Ctx.Result.Warnings.Count() == 1, "ref kind mismatch not reported once: " + fx.Ctx.Result.Warnings.Count());
            using var strict = Build("public delegate ref int Echo(ref int value); public class C { public Echo Field; public static ref int Impl(ref int value) => ref value; public void Assign() { Field = Impl; } }",
                                     "public delegate ref int Echo(out int value); public class C { public Echo Field; public static ref int Impl(ref int value) => ref value; }", MigrationOptions.StrictOptions);
            var s = strict.Create("C"); Fx.Call(s, "Assign");
            H.Throws<ReloadRejectedException>(() => strict.Mig(s), "strict migration rebound a ref kind mismatch");
        });

        Add("Delegate scoped ref parameter removed", () =>
        {
            const string types = "public struct Big { public long Value; } public delegate Span<Big> Grab(scoped ref Big value); ";
            using var fx = Build(types + "public class C { public Grab Field; public static Span<Big> Impl(scoped ref Big value) => default; public void Assign() { Field = Impl; } public void Run() { var big = new Big(); Field(ref big); } }",
                                 types + "public class C { public Grab Field; public static Span<Big> Impl(ref Big value) => default; public void Assign() { } public void Run() { var big = new Big(); Field(ref big); } }");
            var c = fx.Create("C"); Fx.Call(c, "Assign");
            var moved = fx.Mig(c)!;
            try { Fx.Call(moved, "Run"); throw new Exception("dropping scoped from a Span-returning ref parameter must not keep the delegate"); }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException is NotImplementedException) { }
        });

        Add("Dropped void callback leaves other subscribers running", () =>
        {
            const string before = "public class C { public event Action Fired; public List<string> Log = new(); public void Hook() { Fired += () => Log.Add(\"gone\"); Fired += () => Log.Add(\"kept\"); } public void Raise() => Fired?.Invoke(); }";
            // The first lambda disappears, so its scope can't be matched; the second stays at ordinal 1 of the same scope.
            using var fx = Build(before, "public class C { public event Action Fired; public List<string> Log = new(); public void Hook() { Fired += Kept; } void Kept() => Log.Add(\"kept\"); public void Raise() => Fired?.Invoke(); }");
            var c = fx.Create("C"); Fx.Call(c, "Hook");
            var moved = fx.Mig(c)!;
            Fx.Call(moved, "Raise");
            var log = (List<string>)Fx.Get(moved, "Log")!;
            Check(log.Count == 0, "removed lambdas are dropped without throwing, nothing else is invented: " + string.Join(",", log));
            Check(fx.Ctx.Result.Warnings.Any(), "dropped callback not reported");
            using var strict = Build(before, "public class C { public event Action Fired; public List<string> Log = new(); public void Hook() { } public void Raise() => Fired?.Invoke(); }", MigrationOptions.StrictOptions);
            var s = strict.Create("C"); Fx.Call(s, "Hook");
            H.Throws<ReloadRejectedException>(() => strict.Mig(s), "strict migration dropped a callback");
        });

        Add("Static local function keeps its own capture mode", () =>
        {
            const string before = "public class C { public int N = 3; public Func<int,int> Local() { static int Twice(int x) => x * 2; return Twice; } public Func<int,int> Instance() { int Add(int x) => x + N; return Add; } }";
            using var fx = Build(before, before.Replace("x * 2", "x * 20").Replace("x + N", "x + N + 1000"));
            var c = fx.Create("C");
            var local = fx.Mig<Func<int, int>>(Fx.Call(c, "Local"));
            Check(local(2) == 40 && local.Target == null, "static local function not rebound: " + local(2));
            var moved = fx.Mig(c)!;
            var inst = fx.Mig<Func<int, int>>(Fx.Call(c, "Instance"));
            Check(inst(1) == 1004 && inst.Target!.GetType().Assembly == fx.New.Entry, "instance-capturing local function not rebound: " + inst(1));
            _ = moved;
        });

        Add("Shared closure gaining a capture only breaks the callbacks that use it", () =>
        {
            const string before = "public class C { public Func<int> A, B; public void Hook() { int x = 1; A = () => x; B = () => x + 1; } }";
            const string after = "public class C { public Func<int> A, B; public void Hook() { int x = 1; int y = 5; A = () => x; B = () => x + y; } }";
            using var fx = Build(before, after);
            var c = fx.Create("C"); Fx.Call(c, "Hook");
            var moved = fx.Mig(c)!;
            var a = (Func<int>)Fx.Get(moved, "A")!; var b = (Func<int>)Fx.Get(moved, "B")!;
            Check(a() == 1, "callback that doesn't use the new capture was dropped");
            H.Throws<NotImplementedException>(() => b(), "callback that reads a capture the old closure never had must not run on zeroed state");
            using var strict = Build(before, after, MigrationOptions.StrictOptions);
            var s = strict.Create("C"); Fx.Call(s, "Hook");
            H.Throws<ReloadRejectedException>(() => strict.Mig(s), "strict migration accepted a closure with a new capture");
        });

        Add("Struct field that becomes a class is not block copied", () =>
        {
            // The array element keeps its size, but the old field's bytes must never become an object reference.
            using var fx = Build("public struct Inner { public long X; } public struct Outer { public Inner In; } public class C { public Outer[] Array = new Outer[1]; public C() { Array[0].In.X = 0x1234; } }",
                                 "public class Inner { public long X; } public struct Outer { public Inner In; } public class C { public Outer[] Array = new Outer[1]; }");
            var moved = fx.Mig(fx.Create("C"))!;
            var array = (Array)Fx.Get(moved, "Array")!;
            ref var data = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(array);
            Check(System.Runtime.CompilerServices.Unsafe.ReadUnaligned<long>(ref data) != 0x1234L, "struct bytes were copied into an object reference slot");
        });

        Add("Readonly static whose new initializer has another type", () =>
        {
            // A readonly static is upgraded into the value its new initializer created, which must be the replacement of the old value's type.
            const string lookalike = "public struct Item { public long A; } public class Lookalike<T> { public object[] Items = new object[4]; public int Count; } ";
            using var fx = Build(lookalike + "public class C { public static readonly List<Item> Values = new() { new Item { A = 0x1234 } }; }",
                                 lookalike + "public class C { public static readonly Lookalike<Item> Values = new(); }");
            fx.MigrateStatics("C");
            var created = Fx.GetStatic(fx.NewType("C"), "Values")!;
            Check((int)Fx.Get(created, "Count")! == 0 && ((object?[])Fx.Get(created, "Items")!)[0] == null, "readonly static received state of an unrelated type");
        });

        Add("Constraint tightened on a generic definition", () =>
        {
            using var fx = Build("public class G<T> { public T V; } public class C { public G<string> Value = new G<string> { V = \"x\" }; }",
                                 "public class G<T> where T : struct { public T V; } public class C { public int Marker = 7; }");
            var moved = fx.Mig(fx.Create("C"))!;
            Check((int)Fx.Get(moved, "Marker")! == 7, "a constructed generic that no longer satisfies its constraint must be dropped, not crash the migration");
        });
    }
}
