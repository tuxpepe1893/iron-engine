// Ported in part from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Chat/VoiceChatSystem.cs (VoiceChatBroadcastMsg: a voice id plus the packet, sent
//   unreliably without delay to a filter, and only played through a voice its speaker owns)
// Adapted to Iron Engine: clients send voice to the host, which checks the speaker, applies host-side mutes and
// NetworkVoice.CanHear, and relays it, so a modified client cannot reach players the game's rules exclude.

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    private const NetFlags VoiceFlags = NetFlags.Unreliable | NetFlags.SendImmediate;

    /// <summary>Raised when voice arrives for this machine: speaker, voice id, packet.</summary>
    internal event Action<Connection, Guid, byte[]>? VoiceReceived;

    private readonly HashSet<Guid> _voiceMuted = new();

    internal bool IsVoiceMuted(Guid connectionId) => _voiceMuted.Contains(connectionId);

    internal void SetVoiceMuted(Guid connectionId, bool muted)
    {
        if (muted)
            _voiceMuted.Add(connectionId);
        else
            _voiceMuted.Remove(connectionId);
    }

    /// <summary>Send a voice packet from the local connection. Returns false if it could not be sent.</summary>
    internal bool SendVoice(Guid voiceId, ReadOnlySpan<byte> packet, Connection.Filter? filter)
    {
        if (!IsSessionActive || _transport == null || packet.Length == 0 || packet.Length > NetworkVoice.MaxPacketBytes)
            return false;
        if ((!IsHost && Phase != ClientPhase.Active) || _migration != MigrationPhase.None)
            return false;
        List<Guid>? recipients = null;
        if (filter is { } f)
            recipients = _connectionList.Where(c => c != LocalConnection && f.IsRecipient(c)).Select(c => c.Id).ToList();
        // The host checks the voice id and the listeners; see OnVoiceFromClient.
        if (IsHost)
        {
            RouteVoice(LocalConnection, voiceId, packet.ToArray(), recipients);
            return true;
        }
        var w = Begin(MsgType.Voice);
        w.WriteGuid(voiceId);
        w.WriteBool(recipients != null);
        if (recipients != null)
        {
            w.WriteVarUInt((uint)recipients.Count);
            foreach (var id in recipients)
                w.WriteGuid(id);
        }
        w.WriteBytes(packet);
        SendToHost(w, VoiceFlags);
        return true;
    }

    /// <summary>Host: a client's voice packet.</summary>
    private void OnVoiceFromClient(NetReader r, Connection source)
    {
        var voiceId = r.ReadGuid();
        List<Guid>? recipients = null;
        if (r.ReadBool())
        {
            uint count = r.ReadVarUInt();
            if (count > 4096)
                throw new NetReadException("too many voice recipients");
            var seen = new HashSet<Guid>();
            recipients = new List<Guid>(Math.Min((int)count, _connectionList.Count));
            for (uint i = 0; i < count; i++)
            {
                var id = r.ReadGuid();
                if (id != source.Id && seen.Add(id) && _connections.ContainsKey(id))
                    recipients.Add(id);
            }
        }
        var packet = r.ReadBytesSpan();
        if (packet.Length == 0 || packet.Length > NetworkVoice.MaxPacketBytes || !source.IsActive)
            return;
        // Voice through a networked object only plays there, so only its owner may talk through it.
        if (voiceId != Guid.Empty && (FindObject(voiceId) is not { } voiceObject || voiceObject.OwnerId != source.Id))
            return;
        RouteVoice(source, voiceId, packet.ToArray(), recipients);
    }

    /// <summary>Host: deliver <paramref name="speaker"/>'s voice to its recipients, here included.</summary>
    private void RouteVoice(Connection speaker, Guid voiceId, byte[] packet, List<Guid>? recipients)
    {
        if (_voiceMuted.Contains(speaker.Id))
            return;
        // A set: a listener named many times still gets one copy.
        var targets = new HashSet<Connection>(recipients == null ? _connectionList : recipients.Select(FindConnection).OfType<Connection>(), ReferenceEqualityComparer.Instance);
        byte[]? message = null;
        foreach (var listener in targets)
        {
            if (listener == speaker)
                continue;
            if (NetworkVoice.CanHear != null && !NetworkVoice.CanHear(speaker, listener))
                continue;
            if (listener == LocalConnection)
            {
                DeliverVoice(speaker, voiceId, packet);
                continue;
            }
            if (!_welcomed.Contains(listener.Id) || !listener.IsActive)
                continue;
            if (message == null)
            {
                var w = Begin(MsgType.Voice);
                w.WriteGuid(speaker.Id);
                w.WriteGuid(voiceId);
                w.WriteBytes(packet);
                message = w.ToArray();
            }
            SendTo(listener, message, VoiceFlags);
        }
    }

    /// <summary>Client: voice relayed by the host.</summary>
    private void OnVoiceFromHost(NetReader r)
    {
        var speakerId = r.ReadGuid();
        var voiceId = r.ReadGuid();
        var packet = r.ReadBytesSpan();
        if (packet.Length == 0 || FindConnection(speakerId) is not { } speaker || speaker == LocalConnection)
            return;
        DeliverVoice(speaker, voiceId, packet.ToArray());
    }

    private void DeliverVoice(Connection speaker, Guid voiceId, byte[] packet)
    {
        if (_voiceMuted.Contains(speaker.Id))
            return;
        VoiceReceived?.Invoke(speaker, voiceId, packet);
        NetworkVoice.RaiseReceived(speaker, voiceId, packet);
    }
}
