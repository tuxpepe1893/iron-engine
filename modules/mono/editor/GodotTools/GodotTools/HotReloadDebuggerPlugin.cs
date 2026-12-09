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
        session.Stopped += () =>
        {
            GodotSharpEditor.Instance.MSBuildPanel.ClearRemoteReloadStatus(sessionId);
            Godot.Bridge.DevelopmentReload.Hub?.Detach(sessionId);
        };
    }

    private sealed class SessionPeer(EditorDebuggerSession session) : IReloadPeer
    {
        public void Send(string message, object?[] fields) =>
            session.SendMessage(SharedReloadMessage.Capture + ":" + message, Godot.Bridge.ReloadDebuggerWire.ToArray(fields));
    }

    public override bool _HasCapture(string capture) => capture == ReloadStatusMessage.Capture;

    public override bool _Capture(string message, Godot.Collections.Array data, int sessionId)
    {
        if (message.StartsWith(SharedReloadMessage.Capture + ":", System.StringComparison.Ordinal) && message != ReloadStatusMessage.Message)
        {
            var kind = message.Substring(SharedReloadMessage.Capture.Length + 1);
            var hub = Godot.Bridge.DevelopmentReload.Hub;
            var peer = new SessionPeer(GetSession(sessionId));
            if (kind == SharedReloadMessage.Hello)
            {
                if (hub != null) hub.Attach(sessionId, peer);
                else peer.Send(SharedReloadMessage.Decline, System.Array.Empty<object?>());
                return true;
            }
            return hub != null && hub.Handle(sessionId, kind, ToObjects(data));
        }
        if (message != ReloadStatusMessage.Message) return false;
        var report = ReloadStatusMessage.Decode(ToObjects(data));
        if (report == null) return false;
        GodotSharpEditor.Instance.MSBuildPanel.SetRemoteReloadReport(sessionId, report);
        return true;
    }

    // The first five fields are the original payload; a game that appends more is understood, an older game still works.
    private static List<object?> ToObjects(Godot.Collections.Array data) => Godot.Bridge.ReloadDebuggerWire.ToObjects(data);
}
