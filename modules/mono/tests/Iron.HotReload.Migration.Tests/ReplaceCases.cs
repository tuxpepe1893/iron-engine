using Iron.HotReload;
using static H;

internal static partial class Cases
{
    private static void Replace()
    {
        Add("StaticField1", () =>
        {
            using var fx = Build("public class Foo { public int Value = 1; } public class S { public static Foo Current; public static int Count = 3; }",
                                 "public class Foo { public int Value = 1; } public class S { public static Foo Current; public static int Count = 3; }");
            var foo = fx.Create("Foo"); Fx.Set(foo, "Value", 42);
            Fx.SetStatic(fx.OldType("S"), "Current", foo);
            Fx.SetStatic(fx.OldType("S"), "Count", 9);
            fx.MigrateStatics("S");
            var current = Fx.GetStatic(fx.NewType("S"), "Current")!;
            Check(current.GetType().Assembly == fx.New.Entry, "static not migrated to the new type");
            Check((int)Fx.Get(current, "Value")! == 42, "static instance state lost");
            Check((int)Fx.GetStatic(fx.NewType("S"), "Count")! == 9, "static value lost");
            Check(Fx.GetStatic(fx.OldType("S"), "Current") == foo, "old static modified");
        });

        Add("Field fields, base class, interface", () =>
        {
            const string src = "public interface IThing { int Id { get; } } public class Base { protected int baseValue = 7; public string Name = \"base\"; } public class Derived : Base, IThing { public int Id => 5; public double Ratio = 1.5; public Derived Child; public int Base => baseValue; }";
            using var fx = Build(src, src);
            var parent = fx.Create("Derived"); var child = fx.Create("Derived");
            Fx.Set(parent, "baseValue", 70); Fx.Set(parent, "Name", "parent"); Fx.Set(parent, "Ratio", 2.25); Fx.Set(parent, "Child", child);
            var moved = fx.Mig(parent)!;
            Check(moved.GetType().Assembly == fx.New.Entry, "type not replaced");
            Check((int)Fx.Call(moved, "get_Base")! == 70 && (string)Fx.Get(moved, "Name")! == "parent" && (double)Fx.Get(moved, "Ratio")! == 2.25, "base or derived field lost");
            Check(Fx.Get(moved, "Child")!.GetType().Assembly == fx.New.Entry, "child not replaced");
            Check(fx.NewType("IThing").IsAssignableFrom(moved.GetType()), "interface changed");
        });

        Add("Property1 auto property and renames", () =>
        {
            using var fx = Build("public class P { public int Value { get; set; } public string Text { get; private set; } = \"x\"; }",
                                 "[ReloadFormerName(\"P\")] public class Q { public int Value { get; set; } public string Text { get; private set; } = \"y\"; }");
            // Q declares P as its former name, so live P instances become Q instances.
            var p = fx.Create("P"); p.GetType().GetProperty("Value")!.SetValue(p, 11);
            var moved = fx.Mig(p)!;
            Check(moved.GetType().Name == "Q" && (int)moved.GetType().GetProperty("Value")!.GetValue(moved)! == 11, "renamed type or auto property lost");
            Check((string)moved.GetType().GetProperty("Text")!.GetValue(moved)! == "x", "private setter property reset to the new initializer");
        });

        Add("Field renamed via ReloadFormerName", () =>
        {
            using var fx = Build("public class C { public int Count; }", "public class C { [ReloadFormerName(\"Count\")] public int Total; }");
            var c = fx.Create("C"); Fx.Set(c, "Count", 17);
            Check((int)Fx.Get(fx.Mig(c)!, "Total")! == 17, "renamed field lost its value");
        });

        Add("Added field gets constructor initializer", () =>
        {
            using var fx = Build("public class C { public int A = 1; }",
                "public class C { public int A = 1; public int B = 99; public string S = \"hi\"; public List<int> L = new(); public double D = 2.5; public bool Flag = true; public Dictionary<string,int> Map = new(); }");
            var moved = fx.Mig(fx.Create("C"))!;
            Check((int)Fx.Get(moved, "B")! == 99 && (string)Fx.Get(moved, "S")! == "hi" && (double)Fx.Get(moved, "D")! == 2.5 && (bool)Fx.Get(moved, "Flag")!, "constant initializers not applied");
            Check(Fx.Get(moved, "L") is List<int> list && list.Count == 0, "new List initializer missing");
            Check(Fx.Get(moved, "Map") is Dictionary<string, int>, "new Dictionary initializer missing");
        });

        Add("Added field with generated metadata default", () =>
        {
            using var fx = Build("public class C { public int A; }",
                "[assembly: ReloadFieldDefault(\"C\", \"B\", 5)] public class C { public int A; public int B = 5; }");
            Check((int)Fx.Get(fx.Mig(fx.Create("C"))!, "B")! == 5, "ReloadFieldDefault not honored");
        });

        Add("Added field InitializedBy", () =>
        {
            using var fx = Build("public class C { public int A; }",
                "public class C { public int A; [InitializedBy(nameof(Init))] public List<string> Names; void Init() { Names = new List<string> { \"init\" }; } }");
            Check(((List<string>)Fx.Get(fx.Mig(fx.Create("C"))!, "Names")!)[0] == "init", "InitializedBy method not called");
        });

        Add("Removed field strict vs lenient", () =>
        {
            const string before = "public class C { public int A = 1; public int Gone = 2; }", after = "public class C { public int A = 1; }";
            using var lenient = Build(before, after);
            var c = lenient.Create("C"); Fx.Set(c, "A", 8);
            Check((int)Fx.Get(lenient.Mig(c)!, "A")! == 8, "kept field lost");
            using var strict = Build(before, after, MigrationOptions.StrictOptions);
            Throws<ReloadRejectedException>(() => strict.Mig(strict.Create("C")), "strict migration lost a removed field", "removed");
        });

        Add("Field type changed", () =>
        {
            using var fx = Build("public class C { public int X = 4; public int Same = 1; }", "public class C { public string X; public int Same = 1; }");
            var c = fx.Create("C");
            var moved = fx.Mig(c)!;
            Check(Fx.Get(moved, "X") == null && (int)Fx.Get(moved, "Same")! == 1, "retyped field handling");
            Check(fx.Ctx.Result.Warnings.Any(), "retype not reported");
        });

        Add("Removed type becomes null and IHotloadManaged.Failed", () =>
        {
            using var fx = Build(
                "public class Holder { public object G; public List<Gone> L = new(); } public class Gone : IHotloadManaged { public static int Failed; public void Failed() { Failed++; } }".Replace("public static int Failed;", "public static int Fails;").Replace("Failed++", "Fails++"),
                "public class Holder { public object G; public List<object> L = new(); }");
            var holder = fx.Create("Holder"); var gone = fx.Create("Gone");
            Fx.Set(holder, "G", gone); ((System.Collections.IList)Fx.Get(holder, "L")!).Add(gone);
            Check(true, "");
            var moved = fx.Mig(holder)!;
            Check(Fx.Get(moved, "G") == null, "removed type not replaced by null");
            Check(((System.Collections.IList)Fx.Get(moved, "L")!).Count == 0, "a list of a removed type must start over with the new initializer");
            Check((int)Fx.GetStatic(fx.OldType("Gone"), "Fails")! == 0, "Failed ran before the reload committed");
            fx.Ctx.Complete();
            Check((int)Fx.GetStatic(fx.OldType("Gone"), "Fails")! == 1, "Failed was not called once");
        });

        Add("IHotloadManaged state handoff", () =>
        {
            using var fx = Build(
                "public class Counter : IHotloadManaged { public int Hidden = 5; public void Destroyed(Dictionary<string,object> s) { s[\"hidden\"] = Hidden; } }",
                "public class Counter : IHotloadManaged { public int Hidden; public int Restored; public void Created(Dictionary<string,object> s) { Restored = (int)s[\"hidden\"] * 2; } }");
            var moved = fx.Mig(fx.Create("Counter"))!;
            Check((int)Fx.Get(moved, "Restored")! == 0, "Created ran before commit");
            fx.Ctx.Complete();
            Check((int)Fx.Get(moved, "Restored")! == 10, "state was not handed to the new instance");
        });

        Add("Instance and static readonly fields", () =>
        {
            const string src = "public class Item { public int Id; } public class C { public readonly Item Own = new Item { Id = 1 }; public static readonly List<Item> Cache = new(); public static readonly Item Singleton = new Item { Id = 3 }; }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var item = fx.Create("Item"); Fx.Set(item, "Id", 70);
            Fx.Set(c, "Own", item);
            ((System.Collections.IList)Fx.GetStatic(fx.OldType("C"), "Cache")!).Add(item);
            Fx.Set(Fx.GetStatic(fx.OldType("C"), "Singleton")!, "Id", 33);
            var moved = fx.Mig(c)!;
            Check((int)Fx.Get(Fx.Get(moved, "Own")!, "Id")! == 70, "readonly instance field lost");
            fx.MigrateStatics("C");
            var cache = (System.Collections.IList)Fx.GetStatic(fx.NewType("C"), "Cache")!;
            Check(cache.Count == 1 && cache[0]!.GetType().Assembly == fx.New.Entry && (int)Fx.Get(cache[0]!, "Id")! == 70, "static readonly list state was not carried into the new list");
            Check((int)Fx.Get(Fx.GetStatic(fx.NewType("C"), "Singleton")!, "Id")! == 33, "static readonly singleton state not carried");
        });

        Add("Enums", () =>
        {
            using var fx = Build("public enum Color { Red, Green } public class C { public Color Pick = Color.Green; public Dictionary<Color, int> Counts = new() { [Color.Green] = 2 }; public Color[] All = { Color.Red, Color.Green }; }",
                                 "public enum Color { Red, Green, Blue } public class C { public Color Pick = Color.Green; public Dictionary<Color, int> Counts = new(); public Color[] All; }");
            var moved = fx.Mig(fx.Create("C"))!;
            var pick = Fx.Get(moved, "Pick")!;
            Check(pick.GetType() == fx.NewType("Color") && pick.ToString() == "Green", "enum field not mapped");
            Check(((System.Collections.IDictionary)Fx.Get(moved, "Counts")!).Count == 1, "enum-keyed dictionary lost");
            Check(((Array)Fx.Get(moved, "All")!).GetValue(1)!.GetType() == fx.NewType("Color"), "enum array not mapped");
        });

        Add("Struct fields and struct arrays", () =>
        {
            const string src = "public class Ref { public int V; } public struct Pt { public int X, Y; public Ref R; } public struct Plain { public float A, B; } public class C { public Pt Point; public Pt[] Points = new Pt[3]; public Plain[] Plains = new Plain[1000]; public List<Plain> PlainList = new(); public List<Pt> PtList = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var r = fx.Create("Ref"); Fx.Set(r, "V", 5);
            var pt = Activator.CreateInstance(fx.OldType("Pt"))!; Fx.Set(pt, "X", 3); Fx.Set(pt, "R", r);
            Fx.Set(c, "Point", pt);
            var points = (Array)Fx.Get(c, "Points")!; points.SetValue(pt, 1);
            var plains = (Array)Fx.Get(c, "Plains")!;
            for (var i = 0; i < plains.Length; i++) { var p = Activator.CreateInstance(fx.OldType("Plain"))!; Fx.Set(p, "A", i * 2f); plains.SetValue(p, i); }
            ((System.Collections.IList)Fx.Get(c, "PtList")!).Add(pt);
            var moved = fx.Mig(c)!;
            var newPoint = Fx.Get(moved, "Point")!;
            Check(newPoint.GetType() == fx.NewType("Pt") && (int)Fx.Get(newPoint, "X")! == 3, "struct field not migrated");
            var newRef = Fx.Get(newPoint, "R")!;
            Check(newRef.GetType() == fx.NewType("Ref") && (int)Fx.Get(newRef, "V")! == 5, "reference inside struct not migrated");
            var np = (Array)Fx.Get(moved, "Points")!;
            Check(np.GetType().GetElementType() == fx.NewType("Pt") && ReferenceEquals(Fx.Get(np.GetValue(1)!, "R"), newRef), "struct array aliasing lost");
            var nplains = (Array)Fx.Get(moved, "Plains")!;
            Check((float)Fx.Get(nplains.GetValue(999)!, "A")! == 1998f, "unchanged struct array content lost");
            Check(((System.Collections.IList)Fx.Get(moved, "PtList")!)[0]!.GetType() == fx.NewType("Pt"), "struct list not migrated");
        });

        Add("Multi dimensional arrays", () =>
        {
            const string src = "public class E { public int V; } public class C { public E[,] Grid = new E[2,3]; public int[,] Ints = new int[2,2]; public E[][] Jagged = new E[2][]; }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var e = fx.Create("E"); Fx.Set(e, "V", 8);
            var grid = (Array)Fx.Get(c, "Grid")!; grid.SetValue(e, 1, 2);
            ((int[,])Fx.Get(c, "Ints")!)[1, 1] = 4;
            var jag = (Array)Fx.Get(c, "Jagged")!; var row = Array.CreateInstance(fx.OldType("E"), 2); row.SetValue(e, 1); jag.SetValue(row, 0);
            var moved = fx.Mig(c)!;
            var g = (Array)Fx.Get(moved, "Grid")!;
            Check(g.Rank == 2 && g.GetLength(1) == 3 && g.GetValue(1, 2)!.GetType() == fx.NewType("E") && (int)Fx.Get(g.GetValue(1, 2)!, "V")! == 8, "2D array of references lost");
            Check(((int[,])Fx.Get(moved, "Ints")!)[1, 1] == 4, "2D int array lost");
            var j = (Array)Fx.Get(moved, "Jagged")!;
            Check(((Array)j.GetValue(0)!).GetValue(1)!.GetType() == fx.NewType("E") && ReferenceEquals(((Array)j.GetValue(0)!).GetValue(1), g.GetValue(1, 2)), "jagged array aliasing lost");
        });

        Add("Class hierarchy changes", () =>
        {
            using var fx = Build("public class A { public int X = 1; } public class B : A { public int Y = 2; }",
                                 "public class Mid { public int M = 6; } public class A : Mid { public int X = 1; } public class B : A { public int Y = 2; }");
            var b = fx.Create("B"); Fx.Set(b, "X", 10); Fx.Set(b, "Y", 20);
            var moved = fx.Mig(b)!;
            Check((int)Fx.Get(moved, "X")! == 10 && (int)Fx.Get(moved, "Y")! == 20 && (int)Fx.Get(moved, "M")! == 6, "inserted base type");
            using var gone = Build("public class Mid { public int M = 6; } public class A : Mid { public int X = 1; }", "public class A { public int X = 1; }", MigrationOptions.Default);
            var a = gone.Create("A"); Fx.Set(a, "M", 9); Fx.Set(a, "X", 3);
            var m = gone.Mig(a)!;
            Check((int)Fx.Get(m, "X")! == 3, "removed base type lost derived field");
            using var gen = Build("public class Base<T> { public T V; } public class D : Base<int> { }", "public class Base<T> { public T V; } public class D : Base<long> { }");
            var d = gen.Create("D"); Fx.Set(d, "V", 5);
            Check(gen.Mig(d) != null, "changed base generic argument");
        });

        Add("Generics over swapped types", () =>
        {
            const string src = "public class Item { public int V; } public class Box<T> { public T Content; public static T Last; } public class Node<T> { public T Value; public Node<T> Next; } public class C { public Box<Item> B = new(); public List<Box<Item>> Boxes = new(); public Node<Item> Head; public Dictionary<string, List<Item>> Groups = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var item = fx.Create("Item"); Fx.Set(item, "V", 4);
            Fx.Set(Fx.Get(c, "B")!, "Content", item);
            var box = Activator.CreateInstance(fx.OldType("Box`1").MakeGenericType(fx.OldType("Item")))!; Fx.Set(box, "Content", item);
            ((System.Collections.IList)Fx.Get(c, "Boxes")!).Add(box);
            var head = Activator.CreateInstance(fx.OldType("Node`1").MakeGenericType(fx.OldType("Item")))!; Fx.Set(head, "Value", item); Fx.Set(head, "Next", head);
            Fx.Set(c, "Head", head);
            var list = new List<object>(); ((System.Collections.IDictionary)Fx.Get(c, "Groups")!)["a"] = Activator.CreateInstance(typeof(List<>).MakeGenericType(fx.OldType("Item")));
            ((System.Collections.IList)((System.Collections.IDictionary)Fx.Get(c, "Groups")!)["a"]!).Add(item);
            var moved = fx.Mig(c)!;
            var newItem = Fx.Get(Fx.Get(moved, "B")!, "Content")!;
            Check(newItem.GetType() == fx.NewType("Item") && (int)Fx.Get(newItem, "V")! == 4, "generic field not migrated");
            Check(ReferenceEquals(Fx.Get(((System.Collections.IList)Fx.Get(moved, "Boxes")!)[0]!, "Content"), newItem), "generic list element identity");
            var newHead = Fx.Get(moved, "Head")!;
            Check(ReferenceEquals(Fx.Get(newHead, "Next"), newHead) && newHead.GetType().GetGenericArguments()[0] == fx.NewType("Item"), "self-referencing generic");
            Check(ReferenceEquals(((System.Collections.IList)((System.Collections.IDictionary)Fx.Get(moved, "Groups")!)["a"]!)[0], newItem), "nested generic collection identity");
            // Statistics of a generic type closed over a swapped type.
            Fx.SetStatic(fx.OldType("Box`1").MakeGenericType(fx.OldType("Item")), "Last", item);
            foreach (var (field, value) in fx.Ctx.PrepareStatics(new[] { fx.OldType("Box`1").MakeGenericType(fx.OldType("Item")) }))
            {
                Check(field.DeclaringType!.GetGenericArguments()[0] == fx.NewType("Item") && ReferenceEquals(value, newItem), "generic static not migrated");
                field.SetValue(null, value);
            }
        });

        Add("Reflection caches map to the new assembly", () =>
        {
            const string src = "public class Target { public int F = 1; public int P { get; set; } public int M(int x) => x + 1; public static int S() => 5; } public class Cache { public Type T = typeof(Target); public System.Reflection.MethodInfo Method = typeof(Target).GetMethod(\"M\"); public System.Reflection.FieldInfo Field = typeof(Target).GetField(\"F\"); public System.Reflection.PropertyInfo Prop = typeof(Target).GetProperty(\"P\"); public System.Reflection.ParameterInfo Param = typeof(Target).GetMethod(\"M\").GetParameters()[0]; public System.Reflection.Assembly Asm = typeof(Target).Assembly; public Type[] Types = { typeof(Target), typeof(int) }; public Dictionary<Type, string> Names = new() { [typeof(Target)] = \"t\" }; public System.Reflection.MethodInfo Static = typeof(Target).GetMethod(\"S\"); }";
            using var fx = Build(src, src.Replace("x + 1", "x + 100").Replace("=> 5", "=> 6"));
            var cache = fx.Create("Cache");
            var moved = fx.Mig(cache)!;
            Check((Type)Fx.Get(moved, "T")! == fx.NewType("Target"), "Type not mapped");
            var method = (System.Reflection.MethodInfo)Fx.Get(moved, "Method")!;
            Check(method.DeclaringType == fx.NewType("Target"), "MethodInfo not mapped");
            Check((int)method.Invoke(fx.CreateNew("Target"), new object[] { 1 })! == 101, "mapped MethodInfo runs old code");
            Check(((System.Reflection.FieldInfo)Fx.Get(moved, "Field")!).DeclaringType == fx.NewType("Target"), "FieldInfo not mapped");
            Check(((System.Reflection.PropertyInfo)Fx.Get(moved, "Prop")!).DeclaringType == fx.NewType("Target"), "PropertyInfo not mapped");
            var parameter = (System.Reflection.ParameterInfo)Fx.Get(moved, "Param")!;
            Check(parameter.Member.DeclaringType == fx.NewType("Target"), "ParameterInfo not mapped");
            Check((System.Reflection.Assembly)Fx.Get(moved, "Asm")! == fx.New.Entry, "Assembly not mapped");
            Check(((Type[])Fx.Get(moved, "Types")!)[0] == fx.NewType("Target") && ((Type[])Fx.Get(moved, "Types")!)[1] == typeof(int), "Type[] not mapped");
            Check(((Dictionary<Type, string>)Fx.Get(moved, "Names")!).ContainsKey(fx.NewType("Target")), "Type-keyed dictionary not mapped");
            Check((int)((System.Reflection.MethodInfo)Fx.Get(moved, "Static")!).Invoke(null, null)! == 6, "static MethodInfo not mapped");
        });
    }
}
