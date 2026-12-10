// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/Channel/Connection.cs, Connection.Static.cs,
//   Connection.Filter.cs
// Adapted to Iron Engine: there is no platform identity, so a connection is identified by a Guid the host assigns
// (kept across host migration) and its replicated info lives in the "connections" string table.

namespace Iron.Networking;

/// <summary>
/// A participant in the current network session: the host, a client, or the local player when offline.
/// </summary>
public sealed class Connection
{
    private static readonly Connection OfflineLocal = new(null, Guid.NewGuid()) { _info = new ConnectionInfo { Name = Networking.DefaultName, State = ConnectionState.Connected } };

    internal readonly NetworkSystem? System;
    private ConnectionInfo _info = new();

    internal Connection(NetworkSystem? system, Guid id)
    {
        System = system;
        Id = id;
    }

    /// <summary>The local connection. Exists even when no session is active.</summary>
    public static Connection Local => NetworkSystem.Current?.LocalConnection ?? OfflineLocal;

    /// <summary>The host of the current session, or <c>null</c> when no session is active.</summary>
    public static Connection? Host => NetworkSystem.Current?.HostConnection;

    /// <summary>Every connection in the current session, including the local one.</summary>
    public static IReadOnlyList<Connection> All => NetworkSystem.Current?.AllConnections ?? (IReadOnlyList<Connection>)Array.Empty<Connection>();

    /// <summary>Find a connection by <see cref="Id"/>.</summary>
    public static Connection? Find(Guid id)
    {
        if (id == Guid.Empty)
            return null;
        if (NetworkSystem.Current is { } system)
            return system.FindConnection(id);
        return id == OfflineLocal.Id ? OfflineLocal : null;
    }

    /// <summary>Unique id of this connection. Survives host migration.</summary>
    public Guid Id { get; internal set; }

    internal ConnectionInfo Info
    {
        get => _info;
        set => _info = value;
    }

    /// <summary>Transport peer id on the host (1 is the host itself). 0 when unknown locally.</summary>
    internal int PeerId { get; set; }

    /// <summary>Host: the reconnect secret issued for the next Welcome to this connection (cleared once sent).</summary>
    internal byte[]? ReconnectToken { get; set; }

    /// <summary>Input replicated from this connection's user commands (host only).</summary>
    internal readonly InputState Input = new();

    /// <summary>Host: a connection added by <see cref="Networking.AddEmptyConnection"/>, with no peer behind it.</summary>
    internal bool IsEmpty { get; set; }

    /// <summary>Port this connection would listen on if it became host during host migration (0 = not a candidate).</summary>
    internal int MigrationPort => _info.MigrationPort;

    /// <summary>The player's name.</summary>
    public string Name => _info.Name;

    /// <summary>The player's display name. Same as <see cref="Name"/>.</summary>
    public string DisplayName => _info.Name;

    /// <summary>Whether this connection is the host of the session.</summary>
    public bool IsHost => System != null && System.HostConnection == this;

    /// <summary>Whether this is the local connection.</summary>
    public bool IsLocal => this == Local;

    /// <summary>Whether this connection is still loading the session.</summary>
    public bool IsConnecting => _info.State == ConnectionState.Connecting;

    /// <summary>Whether this connection has fully joined and receives updates.</summary>
    public bool IsActive => _info.State == ConnectionState.Connected;

    /// <summary>When this connection joined, on the host's clock.</summary>
    public DateTimeOffset ConnectionTime => DateTimeOffset.FromUnixTimeMilliseconds(_info.ConnectionTimeMs);

    /// <summary>Seconds since this connection joined.</summary>
    public double Time => (DateTimeOffset.UtcNow - ConnectionTime).TotalSeconds;

    /// <summary>Round-trip latency in seconds as measured by the transport. Only known for the host on clients, and for every connection on the host. 0 when unknown (<see cref="ConnectionStats.Ping"/> tells unmeasured, -1, from 0 ms).</summary>
    public float Latency => Math.Max(0f, System?.GetLatency(this) ?? 0f);

    /// <summary>Round-trip latency in milliseconds.</summary>
    public float Ping => Latency * 1000f;

    /// <summary>
    /// Ping, packet loss and traffic of this connection. Only known for the host on clients, and for every connection
    /// on the host. For <see cref="Local"/> it covers everything this machine sends and receives.
    /// </summary>
    public ConnectionStats Stats => System?.GetStats(this) ?? default;

    /// <summary>The remote address. Only known on the host (and for the host on clients).</summary>
    public string Address => System?.GetAddress(this) ?? "unknown";

    /// <summary>Messages sent to this connection.</summary>
    public int MessagesSent { get; internal set; }

    /// <summary>Messages received from this connection.</summary>
    public int MessagesReceived { get; internal set; }

    /// <summary>Messages received from this connection (s&amp;box spelling).</summary>
    public int MessagesRecieved => MessagesReceived;

    /// <summary>Can this connection spawn networked objects? Only the host may change it.</summary>
    public bool CanSpawnObjects
    {
        get => IsHost || (_info.Permissions & ConnectionPermissions.SpawnObjects) != 0;
        set => SetPermissionBit(ConnectionPermissions.SpawnObjects, value);
    }

    /// <summary>Can this connection refresh networked objects that they own? Only the host may change it.</summary>
    public bool CanRefreshObjects
    {
        get => IsHost || (_info.Permissions & ConnectionPermissions.RefreshObjects) != 0;
        set => SetPermissionBit(ConnectionPermissions.RefreshObjects, value);
    }

    /// <summary>Can this connection destroy networked objects they own? Only the host may change it.</summary>
    public bool CanDestroyObjects
    {
        get => IsHost || (_info.Permissions & ConnectionPermissions.DestroyObjects) != 0;
        set => SetPermissionBit(ConnectionPermissions.DestroyObjects, value);
    }

    private void SetPermissionBit(ConnectionPermissions bit, bool value)
    {
        RequireHost();
        var permissions = value ? _info.Permissions | bit : _info.Permissions & ~bit;
        if (permissions == _info.Permissions)
            return;
        _info.Permissions = permissions;
        System?.PublishConnection(this);
    }

    /// <summary>Whether the host granted this connection the named permission. The host has every permission.</summary>
    public bool HasPermission(string permission) => IsHost || _info.Grants.Contains(permission);

    /// <summary>Grant a named permission (host only).</summary>
    public void GrantPermission(string permission)
    {
        RequireHost();
        if (_info.Grants.Add(permission))
            System?.PublishConnection(this);
    }

    /// <summary>Revoke a named permission (host only).</summary>
    public void RevokePermission(string permission)
    {
        RequireHost();
        if (_info.Grants.Remove(permission))
            System?.PublishConnection(this);
    }

    /// <summary>Longest player name the host keeps; longer names are cut.</summary>
    internal const int MaxNameLength = 256;

    /// <summary>Longest user data value (and key) the host keeps; longer entries are dropped.</summary>
    internal const int MaxUserDataLength = 16 * 1024;

    /// <summary>How many user data entries one client may publish.</summary>
    internal const int MaxUserDataEntries = 64;

    /// <summary>Whether the host takes a user data entry a client sent (see <see cref="Networking.UserData"/>).</summary>
    internal static bool IsValidUserData(string key, string value) =>
        key.Length > 0 && key.Length <= MaxNameLength && value.Length <= MaxUserDataLength;

    /// <summary>Data the client provided when connecting (see <see cref="Networking.UserData"/>).</summary>
    public string? GetUserData(string key) => _info.UserData.TryGetValue(key, out var value) ? value : null;

    /// <summary>Disconnect this connection with a reason shown to them (host only).</summary>
    public void Kick(string reason)
    {
        RequireHost();
        System?.Kick(this, reason);
    }

    /// <summary>
    /// Send a typed message to this connection, reliably. It runs the handlers registered with
    /// <see cref="Networking.AddMessageHandler{T}(Action{T, Connection, Guid})"/> on the receiving machine. Messages to
    /// other clients travel through the host; a message to <see cref="Local"/> is handled immediately.
    /// </summary>
    public void SendMessage<T>(T message) => SendMessage(message, NetFlags.Reliable);

    /// <summary>Send a typed message to this connection with the given delivery flags (reliable or unreliable).</summary>
    public void SendMessage<T>(T message, NetFlags flags)
    {
        ArgumentNullException.ThrowIfNull(message);
        RequireSession().SendMessage(this, message, flags);
    }

    /// <summary>
    /// Send a typed message to this connection and wait for its response, which a handler sends with
    /// <see cref="SendResponse{T}(Guid, T)"/> (or returns, with
    /// <see cref="Networking.AddRequestHandler{TRequest, TResponse}(Func{TRequest, Connection, TResponse})"/>). The task
    /// fails with <see cref="TimeoutException"/> after <see cref="Networking.RequestTimeout"/>, and with
    /// <see cref="OperationCanceledException"/> when this connection leaves or the session ends.
    /// </summary>
    public Task<object?> SendRequest<T>(T message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return RequireSession().SendRequest(this, message);
    }

    /// <summary>Send a request and wait for a response of type <typeparamref name="TResponse"/>. See <see cref="SendRequest{T}(T)"/>.</summary>
    public async Task<TResponse> SendRequest<TRequest, TResponse>(TRequest message)
    {
        Networking.RegisterMessageType<TResponse>();
        var response = await SendRequest(message).ConfigureAwait(false);
        return response is TResponse typed ? typed
            : throw new InvalidCastException($"Expected a {typeof(TResponse).Name} response, got {response?.GetType().Name ?? "null"}");
    }

    /// <summary>Answer the request <paramref name="requestId"/> that this connection sent.</summary>
    public void SendResponse<T>(Guid requestId, T message)
    {
        ArgumentNullException.ThrowIfNull(message);
        RequireSession().SendResponse(this, requestId, message);
    }

    /// <summary>
    /// Whether <paramref name="action"/> is held by this connection. For the local connection this is local input; for
    /// clients it is known on the host, from the <see cref="UserCommand"/>s they send every network tick (see
    /// <see cref="Networking.InputActions"/>). Other machines' input is not known on clients.
    /// </summary>
    public bool Down(string action)
    {
        if (IsLocal)
            return NetworkBackend.Input?.IsDown(action) ?? false;
        return Bit(action, Input.Actions);
    }

    /// <summary>Whether <paramref name="action"/> was pressed by this connection in the current frame (update or fixed).</summary>
    public bool Pressed(string action)
    {
        if (IsLocal)
            return NetworkBackend.Input?.IsPressed(action) ?? false;
        return Bit(action, Input.Pressed(NetworkBackend.IsFixedUpdate?.Invoke() ?? false));
    }

    /// <summary>Whether <paramref name="action"/> was released by this connection in the current frame (update or fixed).</summary>
    public bool Released(string action)
    {
        if (IsLocal)
            return NetworkBackend.Input?.IsReleased(action) ?? false;
        return Bit(action, Input.Released(NetworkBackend.IsFixedUpdate?.Invoke() ?? false));
    }

    /// <summary>
    /// The latest <see cref="UserCommand"/> the host applied for this connection (default when none). Its
    /// <see cref="UserCommand.CommandNumber"/> tells which inputs the host's simulation has seen.
    /// </summary>
    public UserCommand LastUserCommand => Input.Last;

    /// <summary>
    /// The view direction (Euler angles in degrees: x pitch, y yaw, z roll) from the latest command of this connection,
    /// or <c>null</c> when it sent none. For the local connection it is the local view direction.
    /// </summary>
    public System.Numerics.Vector3? AimAngles => IsLocal ? NetworkBackend.Input?.AimAngles : Input.Last.AimAngles;

    /// <summary>
    /// Mouse movement received from this connection and not yet taken (host only; zero for the local connection).
    /// Commands add up until <see cref="TakeMouseDelta"/> reads and clears it, so no movement is lost or counted twice.
    /// </summary>
    public System.Numerics.Vector2 MouseDelta => IsLocal ? default : Input.PendingMouseDelta;

    /// <summary>Mouse wheel movement received from this connection and not yet taken (host only; zero for the local connection).</summary>
    public System.Numerics.Vector2 MouseWheel => IsLocal ? default : Input.PendingMouseWheel;

    /// <summary>Returns <see cref="MouseDelta"/> and clears it. Call once per host frame.</summary>
    public System.Numerics.Vector2 TakeMouseDelta() => IsLocal ? default : Input.TakeMouseDelta();

    /// <summary>Returns <see cref="MouseWheel"/> and clears it. Call once per host frame.</summary>
    public System.Numerics.Vector2 TakeMouseWheel() => IsLocal ? default : Input.TakeMouseWheel();

    private bool Bit(string action, ulong bits)
    {
        if (string.IsNullOrEmpty(action) || System == null)
            return false;
        int index = System.ActionIndex(action);
        return index >= 0 && (bits & (1UL << index)) != 0;
    }

    private NetworkSystem RequireSession() =>
        System is { IsSessionActive: true } system ? system : throw new InvalidOperationException("No network session is active");

    private void RequireHost()
    {
        if (System != null && !System.IsHost)
            throw new InvalidOperationException("Only the host can do this");
    }

    /// <inheritdoc />
    public override string ToString() => string.IsNullOrEmpty(Name) ? Id.ToString() : $"{Name} ({Id.ToString()[..8]})";

    /// <summary>
    /// A set of recipient connections, used by <see cref="Rpc.FilterInclude(IEnumerable{Connection})"/> and friends.
    /// </summary>
    public readonly struct Filter
    {
        /// <summary>Whether the filter lists the recipients or the excluded connections.</summary>
        public enum FilterType
        {
            /// <summary>Only matching connections receive the message.</summary>
            Include,

            /// <summary>Matching connections do not receive the message.</summary>
            Exclude,
        }

        private readonly Predicate<Connection>? _predicate;
        private readonly HashSet<Guid>? _ids;

        /// <summary>The filter kind.</summary>
        public FilterType Type { get; }

        /// <summary>Filter by predicate.</summary>
        public Filter(FilterType type, Predicate<Connection> predicate)
        {
            Type = type;
            _predicate = predicate;
            _ids = null;
        }

        /// <summary>Filter by an explicit set of connections.</summary>
        public Filter(FilterType type, IEnumerable<Connection> connections)
        {
            Type = type;
            _predicate = null;
            _ids = new HashSet<Guid>(connections.Where(c => c != null).Select(c => c.Id));
        }

        /// <summary>Whether <paramref name="connection"/> should receive the message.</summary>
        public bool IsRecipient(Connection connection)
        {
            bool matches = _ids != null ? _ids.Contains(connection.Id) : _predicate?.Invoke(connection) ?? false;
            return Type == FilterType.Include ? matches : !matches;
        }
    }
}

/// <summary>
/// Join state of a <see cref="Connection"/>.
/// </summary>
public enum ConnectionState : byte
{
    /// <summary>Handshake and snapshot are in progress.</summary>
    Connecting,

    /// <summary>Fully joined.</summary>
    Connected,
}

[Flags]
internal enum ConnectionPermissions : byte
{
    None = 0,
    SpawnObjects = 1,
    RefreshObjects = 2,
    DestroyObjects = 4,
    All = SpawnObjects | RefreshObjects | DestroyObjects,
}

/// <summary>
/// Replicated description of one connection (a row of the "connections" string table).
/// </summary>
internal sealed class ConnectionInfo
{
    public string Name = "";
    public ConnectionState State;
    public long ConnectionTimeMs;
    /// <summary>Host-assigned join sequence; orders host-migration successors deterministically.</summary>
    public long JoinOrder;
    public ConnectionPermissions Permissions = ConnectionPermissions.All;
    public int MigrationPort;
    /// <summary>The address the host sees for this connection; published only when host migration is possible.</summary>
    public string Address = "";
    public bool IsHost;
    public HashSet<string> Grants = new();
    public Dictionary<string, string> UserData = new();
    /// <summary>
    /// SHA-256 of the secret the host gave this connection in its Welcome. It travels with the row so that whoever
    /// becomes host can check a reconnecting peer really is this connection; the secret itself is never published.
    /// </summary>
    public byte[] ReconnectTokenHash = Array.Empty<byte>();

    public void Write(NetWriter w)
    {
        w.WriteString(Name);
        w.WriteByte((byte)State);
        w.WriteInt64(ConnectionTimeMs);
        w.WriteVarUInt((uint)JoinOrder);
        w.WriteByte((byte)Permissions);
        w.WriteVarInt(MigrationPort);
        w.WriteString(Address);
        w.WriteBool(IsHost);
        w.WriteVarUInt((uint)Grants.Count);
        foreach (var grant in Grants.Order(StringComparer.Ordinal)) w.WriteString(grant);
        w.WriteVarUInt((uint)UserData.Count);
        foreach (var (key, value) in UserData.OrderBy(p => p.Key, StringComparer.Ordinal)) { w.WriteString(key); w.WriteString(value); }
        w.WriteBytes(ReconnectTokenHash);
    }

    public static ConnectionInfo Read(NetReader r)
    {
        var info = new ConnectionInfo
        {
            Name = r.ReadString() ?? "",
            State = (ConnectionState)r.ReadByte(),
            ConnectionTimeMs = r.ReadInt64(),
            JoinOrder = r.ReadVarUInt(),
            Permissions = (ConnectionPermissions)r.ReadByte(),
            MigrationPort = r.ReadVarInt(),
            Address = r.ReadString() ?? "",
            IsHost = r.ReadBool(),
        };
        uint grants = r.ReadVarUInt();
        for (uint i = 0; i < grants; i++) info.Grants.Add(r.ReadString() ?? "");
        uint data = r.ReadVarUInt();
        for (uint i = 0; i < data; i++) info.UserData[r.ReadString() ?? ""] = r.ReadString() ?? "";
        info.ReconnectTokenHash = r.ReadBytes() ?? Array.Empty<byte>();
        return info;
    }

    public byte[] ToBytes()
    {
        var w = new NetWriter();
        Write(w);
        return w.ToArray();
    }
}
