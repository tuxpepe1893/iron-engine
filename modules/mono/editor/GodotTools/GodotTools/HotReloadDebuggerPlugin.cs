using System.Collections.Generic;
using Godot;
using Iron.HotReload;

namespace GodotTools;

public partial class HotReloadDebuggerPlugin : EditorDebuggerPlugin
{
    public override void _SetupSession(int sessionId)
    {
        var session = GetSession(sessionId);
        session.Started += () => GodotSharpEditor.Instance.MSBuildPanel.ClearRemoteReloadStatus(sessionId);
        session.Stopped += () => GodotSharpEditor.Instance.MSBuildPanel.ClearRemoteReloadStatus(sessionId);
    }

    public override bool _HasCapture(string capture) => capture == ReloadStatusMessage.Capture;

    public override bool _Capture(string message, Godot.Collections.Array data, int sessionId)
    {
        if (message != ReloadStatusMessage.Message) return false;
        var report = ReloadStatusMessage.Decode(ToObjects(data));
        if (report == null) return false;
        GodotSharpEditor.Instance.MSBuildPanel.SetRemoteReloadReport(sessionId, report);
        return true;
    }

    // The first five fields are the original payload; a game that appends more is understood, an older game still works.
    private static List<object?> ToObjects(Godot.Collections.Array data)
    {
        var result = new List<object?>(data.Count);
        foreach (var item in data)
        {
            result.Add(item.VariantType switch
            {
                Variant.Type.Float => item.AsDouble(),
                Variant.Type.Int => item.AsInt64(),
                _ => item.AsString(),
            });
        }
        return result;
    }
}
