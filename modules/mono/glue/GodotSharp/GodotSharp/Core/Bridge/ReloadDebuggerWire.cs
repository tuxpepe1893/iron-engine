#nullable enable
using System.Collections.Generic;
using Godot;

namespace Godot.Bridge;

/// <summary>Converts the `iron_hotreload` payloads (strings, numbers and byte arrays) to and from debugger arrays.</summary>
public static class ReloadDebuggerWire
{
    public static Godot.Collections.Array ToArray(IEnumerable<object?> fields)
    {
        var data = new Godot.Collections.Array();
        foreach (var field in fields)
        {
            data.Add(field switch
            {
                double number => (Variant)number,
                byte[] bytes => (Variant)bytes,
                _ => (Variant)(field as string ?? ""),
            });
        }
        return data;
    }

    public static List<object?> ToObjects(Godot.Collections.Array data)
    {
        var result = new List<object?>(data.Count);
        foreach (var item in data)
        {
            result.Add(item.VariantType switch
            {
                Variant.Type.Float => item.AsDouble(),
                Variant.Type.Int => item.AsInt64(),
                Variant.Type.PackedByteArray => item.AsByteArray(),
                _ => item.AsString(),
            });
        }
        return result;
    }
}
