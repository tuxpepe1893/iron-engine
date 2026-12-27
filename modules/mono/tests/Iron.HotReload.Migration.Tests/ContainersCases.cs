using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using Iron.HotReload;
using static H;

internal static partial class Cases
{
    private static void Containers()
    {
        const string item = "public class Item { public int Id; public override int GetHashCode() => Id; public override bool Equals(object o) => o is Item i && i.Id == Id; } ";

        Add("List, Queue, Stack, LinkedList of swapped types", () =>
        {
            const string src = item + "public class C { public List<Item> L = new(); public Queue<Item> Q = new(); public Stack<Item> S = new(); public LinkedList<Item> LL = new(); public ConcurrentQueue<Item> CQ = new(); public ConcurrentStack<Item> CS = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var a = fx.Create("Item"); var b = fx.Create("Item"); Fx.Set(a, "Id", 1); Fx.Set(b, "Id", 2);
            foreach (var name in new[] { "L" }) { ((IList)Fx.Get(c, name)!).Add(a); ((IList)Fx.Get(c, name)!).Add(b); ((IList)Fx.Get(c, name)!).Add(a); }
            foreach (var name in new[] { "Q", "S", "LL", "CQ", "CS" })
            {
                var coll = Fx.Get(c, name)!;
                var add = coll.GetType().GetMethod(name switch { "Q" => "Enqueue", "S" => "Push", "LL" => "AddLast", "CQ" => "Enqueue", _ => "Push" }, new[] { fx.OldType("Item") })!;
                add.Invoke(coll, new[] { a }); add.Invoke(coll, new[] { b });
            }
            var moved = fx.Mig(c)!;
            var list = (IList)Fx.Get(moved, "L")!;
            Check(list.Count == 3 && ReferenceEquals(list[0], list[2]) && list[0]!.GetType() == fx.NewType("Item"), "list contents or aliasing");
            Check(((IEnumerable)Fx.Get(moved, "Q")!).Cast<object>().Select(o => (int)Fx.Get(o, "Id")!).SequenceEqual(new[] { 1, 2 }), "queue order");
            Check(((IEnumerable)Fx.Get(moved, "S")!).Cast<object>().Select(o => (int)Fx.Get(o, "Id")!).SequenceEqual(new[] { 2, 1 }), "stack order");
            Check(((IEnumerable)Fx.Get(moved, "LL")!).Cast<object>().Select(o => (int)Fx.Get(o, "Id")!).SequenceEqual(new[] { 1, 2 }), "linked list order");
            Check(((IEnumerable)Fx.Get(moved, "CQ")!).Cast<object>().Select(o => (int)Fx.Get(o, "Id")!).SequenceEqual(new[] { 1, 2 }), "concurrent queue order");
            Check(((IEnumerable)Fx.Get(moved, "CS")!).Cast<object>().Select(o => (int)Fx.Get(o, "Id")!).SequenceEqual(new[] { 2, 1 }), "concurrent stack order");
        });

        Add("Dictionaries of swapped keys and values", () =>
        {
            const string src = item + "public class C { public Dictionary<Item, Item> D = new(); public SortedDictionary<string, Item> SD = new(); public SortedList<int, Item> SL = new(); public ConcurrentDictionary<Item, string> CD = new(); public Dictionary<string, Item> Ci = new(StringComparer.OrdinalIgnoreCase); public Dictionary<Item, int> Counts = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var a = fx.Create("Item"); var b = fx.Create("Item"); Fx.Set(a, "Id", 1); Fx.Set(b, "Id", 2);
            ((IDictionary)Fx.Get(c, "D")!)[a] = b; ((IDictionary)Fx.Get(c, "SD")!)["x"] = a; ((IDictionary)Fx.Get(c, "SL")!)[5] = b;
            ((IDictionary)Fx.Get(c, "CD")!)[a] = "ca"; ((IDictionary)Fx.Get(c, "Ci")!)["Key"] = a; ((IDictionary)Fx.Get(c, "Counts")!)[b] = 4;
            var moved = fx.Mig(c)!;
            var d = (IDictionary)Fx.Get(moved, "D")!;
            var key = d.Keys.Cast<object>().Single();
            Check(key.GetType() == fx.NewType("Item") && d[key]!.GetType() == fx.NewType("Item") && (int)Fx.Get(key, "Id")! == 1, "dictionary entries not migrated");
            // Lookups use the new key type's hash and equality, so a fresh equal key must find the entry.
            var probe = fx.CreateNew("Item"); Fx.Set(probe, "Id", 1);
            Check(d.Contains(probe), "dictionary was not rehashed with the new key type");
            Check(((IDictionary)Fx.Get(moved, "SD")!)["x"]!.GetType() == fx.NewType("Item"), "SortedDictionary");
            Check(((IDictionary)Fx.Get(moved, "SL")!)[5]!.GetType() == fx.NewType("Item"), "SortedList");
            var cd = (IDictionary)Fx.Get(moved, "CD")!; Check(cd.Contains(probe) && (string)cd[probe]! == "ca", "ConcurrentDictionary");
            Check(((IDictionary)Fx.Get(moved, "Ci")!).Contains("KEY"), "dictionary comparer lost");
            var counts = (IDictionary)Fx.Get(moved, "Counts")!; var probe2 = fx.CreateNew("Item"); Fx.Set(probe2, "Id", 2);
            Check((int)counts[probe2]! == 4, "key in a second dictionary");
        });

        Add("Dictionary key collisions preserve the first value and warn", () =>
        {
            const string container = "public class C { public Dictionary<Item, string> D = new(); }";
            const string merged = "public class Item { public int Id; public override int GetHashCode() => 0; public override bool Equals(object o) => o is Item; } ";
            using var fx = Build(item + container, merged + container);
            var c = fx.Create("C");
            var source = (IDictionary)Fx.Get(c, "D")!;
            for (var i = 1; i <= 3; i++)
            {
                var key = fx.Create("Item");
                Fx.Set(key, "Id", i);
                source.Add(key, i.ToString());
            }
            var moved = (IDictionary)Fx.Get(fx.Mig(c)!, "D")!;
            Check(moved.Count == 1 && (string)moved[fx.CreateNew("Item")]! == "1", "collision overwrote the first entry");
            Check(source.Count == 3, "migration modified the original dictionary");
            Check(fx.Ctx.Result.Warnings.Count(w => w.Message.ToString().Contains("dictionary keys became duplicates")) == 1, "expected one collision warning");
        });

        Add("Dictionary identity keys", () =>
        {
            const string src = "public class Key { } public class C { public Dictionary<Key, string> D = new(); public HashSet<Key> Set = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var k = fx.Create("Key");
            ((IDictionary)Fx.Get(c, "D")!)[k] = "v";
            Fx.Get(c, "Set")!.GetType().GetMethod("Add")!.Invoke(Fx.Get(c, "Set"), new[] { k });
            var moved = fx.Mig(c)!;
            var key = ((IDictionary)Fx.Get(moved, "D")!).Keys.Cast<object>().Single();
            Check(((IDictionary)Fx.Get(moved, "D")!)[key]!.Equals("v"), "identity-hashed key must be reachable through the migrated instance");
            Check((bool)Fx.Get(moved, "Set")!.GetType().GetMethod("Contains")!.Invoke(Fx.Get(moved, "Set"), new[] { key })!, "HashSet of identity-hashed keys");
        });

        Add("HashSet and SortedSet", () =>
        {
            const string src = item + "public class C { public HashSet<Item> H = new(); public HashSet<string> Strings = new(StringComparer.OrdinalIgnoreCase); public SortedSet<int> Ints = new() { 3, 1 }; public HashSet<Item> Other = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var a = fx.Create("Item"); var b = fx.Create("Item"); Fx.Set(a, "Id", 1); Fx.Set(b, "Id", 2);
            var set = Fx.Get(c, "H")!; var add = set.GetType().GetMethod("Add")!; add.Invoke(set, new[] { a }); add.Invoke(set, new[] { b });
            var strings = (HashSet<string>)Fx.Get(c, "Strings")!; strings.Add("ABC");
            var moved = fx.Mig(c)!;
            var probe = fx.CreateNew("Item"); Fx.Set(probe, "Id", 2);
            var newSet = Fx.Get(moved, "H")!;
            Check((bool)newSet.GetType().GetMethod("Contains")!.Invoke(newSet, new[] { probe })!, "HashSet not rehashed");
            Check(((IEnumerable)newSet).Cast<object>().Count() == 2, "HashSet count");
            Check(((HashSet<string>)Fx.Get(moved, "Strings")!).Contains("abc"), "case-insensitive comparer lost");
            Check(((SortedSet<int>)Fx.Get(moved, "Ints")!).SequenceEqual(new[] { 1, 3 }), "SortedSet<int> changed");
            Check(ReferenceEquals(Fx.Get(c, "Ints"), Fx.Get(moved, "Ints")), "unaffected collection should be shared, not copied");
        });

        Add("List cleared and capacity", () =>
        {
            const string src = item + "public class C { public List<Item> L = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var list = (IList)Fx.Get(c, "L")!;
            for (var i = 0; i < 50; i++) list.Add(fx.Create("Item"));
            list.Clear(); list.Add(fx.Create("Item"));
            var moved = (IList)Fx.Get(fx.Mig(c)!, "L")!;
            Check(moved.Count == 1 && moved[0]!.GetType() == fx.NewType("Item"), "stale entries of a cleared list were migrated");
        });

        Add("WeakReference and ConditionalWeakTable", () =>
        {
            const string src = item + "public class C { public Item Strong; public WeakReference Weak; public WeakReference<Item> WeakT; public ConditionalWeakTable<Item, Item> Table = new(); }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var a = fx.Create("Item"); Fx.Set(a, "Id", 9);
            Fx.Set(c, "Strong", a);
            Fx.Set(c, "Weak", new WeakReference(a));
            Fx.Set(c, "WeakT", Activator.CreateInstance(typeof(WeakReference<>).MakeGenericType(fx.OldType("Item")), a));
            var table = Fx.Get(c, "Table")!; table.GetType().GetMethod("Add")!.Invoke(table, new[] { a, a });
            var moved = fx.Mig(c)!;
            var strong = Fx.Get(moved, "Strong")!;
            Check(ReferenceEquals(((WeakReference)Fx.Get(moved, "Weak")!).Target, strong), "WeakReference target");
            var weakT = Fx.Get(moved, "WeakT")!; var args = new object?[] { null };
            Check((bool)weakT.GetType().GetMethod("TryGetTarget")!.Invoke(weakT, args)! && ReferenceEquals(args[0], strong), "WeakReference<T> target");
            var newTable = Fx.Get(moved, "Table")!; var value = new object?[] { null };
            Check((bool)newTable.GetType().GetMethod("TryGetValue")!.Invoke(newTable, new object?[] { strong, null }.Take(1).Append(null).ToArray())!, "ConditionalWeakTable entry");
        });

        Add("KeyedCollection subclass", () =>
        {
            using var fx = Build("public class Rec { public string Name; } public class Recs : System.Collections.ObjectModel.KeyedCollection<string, Rec> { protected override string GetKeyForItem(Rec r) => r.Name; }",
                                 "public class Rec { public string Name; public int Extra = 1; } public class Recs : System.Collections.ObjectModel.KeyedCollection<string, Rec> { protected override string GetKeyForItem(Rec r) => r.Name; }");
            var recs = fx.Create("Recs"); var r = fx.Create("Rec"); Fx.Set(r, "Name", "k");
            ((IList)recs).Add(r);
            var moved = fx.Mig(recs)!;
            var lookup = moved.GetType().GetProperty("Item", new[] { typeof(string) })!.GetValue(moved, new object[] { "k" });
            Check(lookup != null && lookup.GetType() == fx.NewType("Rec"), "keyed collection lookup by key");
            Check(ReferenceEquals(lookup, ((IList)moved)[0]), "keyed collection list and dictionary diverged");
        });

        Add("JSON options and documents", () =>
        {
            const string src = "public class Dto { public int V = 1; public int P { get; set; } = 3; } public class C { public System.Text.Json.JsonSerializerOptions Options = new() { WriteIndented = true }; public System.Text.Json.JsonDocument Doc = System.Text.Json.JsonDocument.Parse(\"{\\\"a\\\":1}\"); public int V = 1; }";
            using var fx = Build(src, src);
            var c = fx.Create("C");
            var options = (System.Text.Json.JsonSerializerOptions)Fx.Get(c, "Options")!;
            System.Text.Json.JsonSerializer.Serialize(fx.Create("Dto"), fx.OldType("Dto"), options); // populates the contract cache of the old type
            var moved = fx.Mig(c)!;
            var newOptions = (System.Text.Json.JsonSerializerOptions)Fx.Get(moved, "Options")!;
            Check(!ReferenceEquals(options, newOptions) && newOptions.WriteIndented, "options not copied with settings");
            var text = System.Text.Json.JsonSerializer.Serialize(fx.CreateNew("Dto"), fx.NewType("Dto"), newOptions);
            Check(text.Contains("\"P\""), "migrated options cannot serialize the new types");
            var doc = (System.Text.Json.JsonDocument)Fx.Get(moved, "Doc")!;
            Check(doc.RootElement.GetProperty("a").GetInt32() == 1 && !ReferenceEquals(doc, Fx.Get(c, "Doc")), "document not copied");
        });

        Add("Large struct array copies in bulk", () =>
        {
            const string src = "public struct Voxel { public float A, B, C; public int D; } public class C { public Voxel[] Cells = new Voxel[2_000_000]; public Voxel[,,] Grid = new Voxel[40, 40, 40]; }";
            using var fx = Build(src, src);
            var c = fx.Create("C"); var cells = (Array)Fx.Get(c, "Cells")!;
            var v = Activator.CreateInstance(fx.OldType("Voxel"))!; Fx.Set(v, "A", 1.5f); Fx.Set(v, "D", 7); cells.SetValue(v, 1_999_999);
            var timer = Stopwatch.StartNew();
            var moved = fx.Mig(c)!;
            var elapsed = timer.Elapsed.TotalMilliseconds;
            var last = ((Array)Fx.Get(moved, "Cells")!).GetValue(1_999_999)!;
            Check((float)Fx.Get(last, "A")! == 1.5f && (int)Fx.Get(last, "D")! == 7 && last.GetType() == fx.NewType("Voxel"), "struct array content");
            Check(elapsed < 1500, $"bulk struct copy took {elapsed:0} ms: it must not box every element");
            Console.WriteLine($"  2M-element struct array and 64k grid migrated in {elapsed:0} ms");
        });

        Add("Deep linked list does not overflow the stack", () =>
        {
            const string src = "public class N { public N Next; public int V; }";
            using var fx = Build(src, src);
            var head = fx.Create("N"); var tail = head;
            for (var i = 0; i < 300_000; i++) { var n = fx.Create("N"); Fx.Set(n, "V", i); Fx.Set(tail, "Next", n); tail = n; }
            var moved = fx.Mig(head)!;
            var depth = 0; for (var n = Fx.Get(moved, "Next"); n != null; n = Fx.Get(n, "Next")) depth++;
            Check(depth == 300_000, "list truncated");
        });
    }
}
