using System.Text;
using Iron.HotReload;

namespace Iron.Networking;

/// <summary>
/// Replicated-schema fingerprint and compatibility guard (Phase 5): a reload generation that removes,
/// renames, or retypes a replicated member must be rejected before it can desynchronize peers. The
/// fingerprint is stable across processes (sorted FNV-1a over name and type), so host and joiners can
/// compare schemas during snapshot resync.
/// </summary>
public static class SyncSchema
{
    /// <summary>Stable fingerprint of a member list.</summary>
    public static string Fingerprint(IReadOnlyList<SyncMember> members)
    {
        var text = new StringBuilder();
        foreach (var member in members.OrderBy(m => m.Name, StringComparer.Ordinal))
            text.Append(member.Name).Append(':').Append(member.MemberType.FullName).Append(';');
        uint hash = 2166136261;
        foreach (var ch in text.ToString())
        {
            hash ^= ch;
            hash *= 16777619;
        }
        return hash.ToString("x8");
    }

    /// <summary>Stable fingerprint of a type's replicated members.</summary>
    public static string Fingerprint(Type type) => Fingerprint(SyncModel.Scan(type));

    /// <summary>Throw <see cref="ReloadRejectedException"/> if the schema changed across a reload.</summary>
    public static void RequireCompatible(IReadOnlyList<SyncMember> before, IReadOnlyList<SyncMember> after, string path)
    {
        if (Fingerprint(before) == Fingerprint(after)) return;
        var oldByName = before.ToDictionary(m => m.Name);
        var newByName = after.ToDictionary(m => m.Name);
        var removed = oldByName.Keys.Where(n => !newByName.ContainsKey(n)).Order().ToArray();
        var added = newByName.Keys.Where(n => !oldByName.ContainsKey(n)).Order().ToArray();
        var retyped = oldByName.Keys.Where(newByName.ContainsKey).Where(n => oldByName[n].MemberType != newByName[n].MemberType).Order().ToArray();
        throw new ReloadRejectedException(path,
            $"replicated schema changed (removed: {string.Join(",", removed)}; added: {string.Join(",", added)}; retyped: {string.Join(",", retyped)})");
    }
}
