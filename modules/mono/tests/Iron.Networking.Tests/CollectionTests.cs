using System.Collections;
using Iron.Networking;
using Change = System.Collections.Specialized.NotifyCollectionChangedAction;

namespace Iron.Networking.Tests;

internal static partial class SessionTests
{
    private static void NetworkCollectionEvents()
    {
        var list = new NetList<int>([1, 2, 3]);
        var edits = new List<NetListChangeEvent<int>>();
        list.OnItemChanged += edits.Add;
        int changes = 0;
        list.OnChanged += () => changes++;
        list.AddRange([4, 5]);
        var visited = new List<int>();
        int removed = list.RemoveAll(value =>
        {
            Check(list.Count == 5, "predicates see the original list");
            visited.Add(value);
            return value % 2 == 0;
        });
        Check(removed == 2 && visited.SequenceEqual([1, 2, 3, 4, 5]), "predicate runs in order");
        Check(edits.SequenceEqual([
            new(Change.Add, 3, 3, 4), new(Change.Add, 4, 4, 5),
            new(Change.Remove, 3, -1, OldValue: 4), new(Change.Remove, 1, -1, OldValue: 2)
        ]), "bulk removal reports descending indices and original values");
        visited.Clear();
        list.ForEach(visited.Add);
        Check(visited.SequenceEqual([1, 3, 5]) && changes == 4, "ForEach reads the remaining elements without edits");

        IList untyped = list;
        untyped[1] = 7;
        Check(edits[^1] == new NetListChangeEvent<int>(Change.Replace, 1, 1, 7, 3), "untyped indexer reports both values");
        Check(untyped.Add(8) == 3 && untyped.Contains(8), "untyped Add returns its index");
        untyped.Insert(0, 9);
        untyped.Remove(8);
        Check(untyped.IndexOf(9) == 0 && edits[^1].OldValue == 8, "untyped insertion and removal use the same storage");
        list.AddRange(list);
        Check(list.SequenceEqual([9, 1, 7, 5, 9, 1, 7, 5]), "self-append uses the initial contents");
        untyped.Clear();
        Check(edits[^1].Type == Change.Reset && edits.Count == changes, "one legacy notification per edit");

        var dictionary = new NetDictionary<string, int>();
        var updates = new List<NetDictionaryChangeEvent<string, int>>();
        dictionary.OnItemChanged += updates.Add;
        IDictionary map = dictionary;
        map.Add("apples", 1);
        map["apples"] = 4;
        map["pears"] = 9;
        var entries = new DictionaryEntry[2];
        map.CopyTo(entries, 0);
        Check(entries.Any(e => (string)e.Key == "pears" && (int)e.Value! == 9), "untyped dictionary copies entries");
        map.Remove("apples");
        map.Remove("missing");
        map.Clear();
        Check(updates.SequenceEqual([
            new(Change.Add, "apples", 1), new(Change.Replace, "apples", 4, 1), new(Change.Add, "pears", 9),
            new(Change.Remove, "apples", OldValue: 4), new(Change.Reset)
        ]), "dictionary edits preserve key and old/new values and ignore absent removals");
        Pass("network collections report typed changes through bulk, generic and untyped operations");
    }

    private static void CollectionEventsReplicate()
    {
        var lan = new Lan();
        var host = lan.Host();
        var client = lan.Join("observer");
        var source = SpawnPlayer(host, "Bag");
        source.Items.AddRange([1, 3]);
        source.Inventory["arrows"] = 12;
        lan.Pump(0.3);
        var proxy = Find(client, "Bag")!;
        var list = proxy.Items;
        var map = proxy.Inventory;
        var edits = new List<NetListChangeEvent<int>>();
        var updates = new List<NetDictionaryChangeEvent<string, int>>();
        list.OnItemChanged += edits.Add;
        map.OnItemChanged += updates.Add;
        source.Items.Insert(1, 2);
        source.Inventory["arrows"] = 8;
        lan.Pump(0.3);
        Check(edits.Single() == new NetListChangeEvent<int>(Change.Add, 1, 1, 2), "replicated insert preserves index");
        Check(updates.Single() == new NetDictionaryChangeEvent<string, int>(Change.Replace, "arrows", 8, 12), "replicated change reports both counts");
        source.Items[2] = 9;
        source.Inventory.Remove("arrows");
        lan.Pump(0.3);
        Check(edits[^1] == new NetListChangeEvent<int>(Change.Replace, 2, 2, 9, 3), "replicated replacement reports both values");
        Check(updates[^1] == new NetDictionaryChangeEvent<string, int>(Change.Remove, "arrows", OldValue: 8), "replicated removal reports old value");
        source.Items.RemoveAt(0);
        source.Inventory.Add("stone", 5);
        lan.Pump(0.3);
        Check(edits[^1] == new NetListChangeEvent<int>(Change.Remove, 0, -1, OldValue: 1), "replicated removal preserves index");
        Check(updates[^1] == new NetDictionaryChangeEvent<string, int>(Change.Add, "stone", 5), "replicated addition reports key");
        source.Items.AddRange([11, 12]);
        source.Inventory["stone"] = 3;
        source.Inventory["wood"] = 6;
        lan.Pump(0.3);
        Check(edits.Count == 4 && updates.Count == 4 && edits[^1].Type == Change.Reset && updates[^1].Type == Change.Reset,
            "multi-edit snapshots invalidate each view once");
        Check(ReferenceEquals(proxy.Items, list) && ReferenceEquals(proxy.Inventory, map) &&
              list.SequenceEqual(source.Items) && map["stone"] == 3 && map["wood"] == 6, "subscriptions and references survive replacement");
        Pass("network collection snapshots notify subscribed proxies in place");
    }
}
