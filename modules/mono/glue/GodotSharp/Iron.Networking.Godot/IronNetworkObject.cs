using Godot;
using Iron.Networking;

namespace Iron.Networking.Godot;

// Ease-of-use replication node, s&box NetworkObject-style: mark instance
// fields or properties with [IronSync] and they replicate from the sender to
// all peers every physics tick. The sender is the multiplayer authority,
// except FromHost members which only the server (peer id 1) may send.
// Delivery is a node-scoped RPC, so routing needs no extra identity: the
// payload executes on the same node path remotely. NetworkId is the stable
// object identity used by quiesce diagnostics and the spawn protocol.
public partial class IronNetworkObject : Node
{
    public string NetworkId { get; set; } = "";

    // Drain refinement seam: while a quiesce lease is held on this
    // participant, emission suspends instead of racing a reload generation.
    // Wired by the session bootstrap; null keeps the previous always-emit
    // behavior for scenes without a reload coordinator.
    public static NetworkQuiesceParticipant? EmissionGate { get; set; }

    // Approach rate for Interpolate members, per second. Higher values track
    // the authority more tightly; lower values smooth harder.
    public float InterpolationRate { get; set; } = 12.0f;

    private readonly Dictionary<string, object> _interpTargets = new();

    private IReadOnlyList<SyncMember>? _members;
    private IReadOnlyDictionary<string, SyncMember>? _byName;
    private IReadOnlyDictionary<string, Type>? _schema;
    private SyncState? _state;
    private bool _ready;

    public override void _Ready()
    {
        if (_ready)
            return;
        _ready = true;
        if (string.IsNullOrEmpty(NetworkId))
            NetworkId = Guid.NewGuid().ToString();
        _members = GodotSyncModel.Scan(GetType());
        _byName = _members.ToDictionary(m => m.Name);
        _schema = _members.ToDictionary(m => m.Name, m => m.MemberType);
        _state = new SyncState(this, _members);
        GetMultiplayer().PeerConnected += OnPeerConnected;
    }

    // Late-joiner catch-up for pre-existing scene objects: spawn RPCs cover
    // spawned instances, but static scene members only flow on change, so a
    // newcomer would sit on defaults until the next edit. Push the full
    // snapshot we author directly to the joining peer instead.
    private void OnPeerConnected(long id)
    {
        if (_state == null || _members == null)
            return;
        var multiplayer = GetMultiplayer();
        if (!multiplayer.HasMultiplayerPeer() || id == multiplayer.GetUniqueId())
            return;
        bool isServer = multiplayer.IsServer();
        int self = multiplayer.GetUniqueId();
        int authority = GetMultiplayerAuthority();
        var full = _state.CollectAll()
            .Where(m => IsSender(isServer, self, authority, _byName![m.Name].Flags))
            .ToList();
        if (full.Count == 0)
            return;
        RpcId(id, new StringName(nameof(ReceiveDelta)), SyncCodec.Encode(full));
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_state == null || _members == null)
            return;
        var multiplayer = GetMultiplayer();
        if (!multiplayer.HasMultiplayerPeer())
            return;
        if (EmissionGate?.IsQuiesced == true)
            return;
        // A dead peer can stay installed after a disconnect; asking it for
        // ids logs an engine error every tick, so stop quietly instead.
        if (multiplayer.MultiplayerPeer is { } peer && peer.GetConnectionStatus() == MultiplayerPeer.ConnectionStatus.Disconnected)
            return;
        int self = multiplayer.GetUniqueId();
        bool isServer = multiplayer.IsServer();
        int authority = GetMultiplayerAuthority();
        var dirty = _state.CollectDirty();
        if (dirty.Count == 0)
            return;
        var sendable = dirty
            .Where(d => IsSender(isServer, self, authority, _byName![d.Name].Flags))
            .ToList();
        if (sendable.Count == 0)
            return;
        Rpc(new StringName(nameof(ReceiveDelta)), SyncCodec.Encode(sendable));
    }

    [Rpc(MultiplayerApi.RpcMode.AnyPeer, TransferMode = MultiplayerPeer.TransferModeEnum.Unreliable)]
    private void ReceiveDelta(byte[] payload)
    {
        if (_state == null || _schema == null || _byName == null)
            return;
        List<(string Name, object? Value)> decoded;
        try
        {
            decoded = SyncCodec.Decode(payload, _schema);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        var multiplayer = GetMultiplayer();
        int sender = multiplayer.GetRemoteSenderId();
        int authority = GetMultiplayerAuthority();
        bool isServerSender = sender == 1;
        var accepted = decoded
            .Where(d => IsAuthoritativeSender(isServerSender, sender, authority, _byName[d.Name].Flags))
            .ToList();
        if (accepted.Count == 0)
            return;
        ApplyDecoded(accepted);
    }

    // Snapshot of everything this node authors, encoded for one peer or for
    // a spawn broadcast. Empty when nothing is locally authored.
    public byte[] CaptureSnapshot()
    {
        if (_state == null || _byName == null)
            return Array.Empty<byte>();
        var multiplayer = GetMultiplayer();
        bool isServer = multiplayer.IsServer();
        int self = multiplayer.GetUniqueId();
        int authority = GetMultiplayerAuthority();
        var full = _state.CollectAll()
            .Where(m => IsSender(isServer, self, authority, _byName[m.Name].Flags))
            .ToList();
        return full.Count == 0 ? Array.Empty<byte>() : SyncCodec.Encode(full);
    }

    // Applies a spawn-time snapshot from the server: same partition as live
    // deltas, but no authority check — the spawn broadcast is authoritative
    // by construction and only carries members the server authors.
    public void ApplyInitialState(byte[] payload)
    {
        if (payload == null || payload.Length == 0 || _state == null || _schema == null || _byName == null)
            return;
        List<(string Name, object? Value)> decoded;
        try
        {
            decoded = SyncCodec.Decode(payload, _schema);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        ApplyDecoded(decoded);
    }

    private void ApplyDecoded(List<(string Name, object? Value)> decoded)
    {
        if (_state == null || _byName == null)
            return;
        var direct = new List<(string Name, object? Value)>();
        try
        {
            // Accepted deltas are always remotely authored, so stashing a
            // smoothing target never corrupts this node's own dirty tracking.
            SyncPartition.Partition(decoded, name => _byName.TryGetValue(name, out var member) ? (member.MemberType, member.Flags) : null, direct, _interpTargets);
        }
        catch (InvalidOperationException)
        {
            return;
        }
        if (direct.Count == 0)
            return;
        try
        {
            _state.Apply(direct);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public override void _Process(double delta)
    {
        if (_state == null || _byName == null || _interpTargets.Count == 0)
            return;
        float alpha = SyncInterpolation.Alpha(InterpolationRate, (float)delta);
        foreach (var pair in _interpTargets.ToArray())
        {
            if (!_byName.TryGetValue(pair.Key, out var member))
            {
                _interpTargets.Remove(pair.Key);
                continue;
            }
            try
            {
                if (member.MemberType == typeof(float) && pair.Value is float ft && member.Read(this) is float fc)
                    member.Write(this, SyncInterpolation.Step(fc, ft, alpha));
                else if (member.MemberType == typeof(double) && pair.Value is double dt && member.Read(this) is double dc)
                    member.Write(this, SyncInterpolation.Step(dc, dt, alpha));
                else
                    _interpTargets.Remove(pair.Key);
            }
            catch (InvalidOperationException)
            {
                _interpTargets.Remove(pair.Key);
            }
        }
    }

    private static bool IsSender(bool isServer, int self, int authority, IronSyncFlags flags) =>
        flags.HasFlag(IronSyncFlags.FromHost) ? isServer : authority == self;

    private static bool IsAuthoritativeSender(bool isServerSender, int sender, int authority, IronSyncFlags flags) =>
        flags.HasFlag(IronSyncFlags.FromHost) ? isServerSender : sender == authority;
}
