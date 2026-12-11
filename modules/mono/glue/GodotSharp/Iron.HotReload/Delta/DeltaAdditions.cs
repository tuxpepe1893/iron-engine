// Iron Engine, MIT License.

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Iron.HotReload;

/// <summary>
/// The one definition of what a metadata delta adds to a module, shared by the compiler (<c>DeltaEmitter</c>)
/// and the applier (<c>DeltaInspector</c>). A delta only replaces the bodies of methods that already exist.
/// </summary>
internal static class DeltaAdditions
{
    public static string? Find(IEnumerable<EditAndContinueLogEntry> log, Func<TableIndex, int, bool> isNewRow)
    {
        var parts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var entry in log)
        {
            if (entry.Operation != EditAndContinueOperation.Default)
            {
                parts.Add(entry.Operation.ToString());
                continue;
            }
            var row = MetadataTokens.GetRowNumber(entry.Handle);
            if (!MetadataTokens.TryGetTableIndex(entry.Handle.Kind, out var table)) continue;
            if (table == TableIndex.TypeDef && isNewRow(table, row)) parts.Add("types");
            else if (table == TableIndex.MethodDef && isNewRow(table, row)) parts.Add("methods");
            else if (table == TableIndex.Field && isNewRow(table, row)) parts.Add("fields");
        }
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }
}
