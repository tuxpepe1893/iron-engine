// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd), API surface of:
//   engine/Sandbox.Engine/Systems/Networking/Networking.cs
// Adapted to Iron Engine: lobbies are listen servers on Godot transports (ENet/WebSocket) instead of platform
// lobbies; Connect takes "host:port" or a ws:// URL (plus an optional "#code" invite code); lobby discovery is LAN
// broadcast. Invites and join access live in Networking.Invite.cs.
// Synced with s&box 342a97b8: default update rate 60 Hz.

using System.ComponentModel;

namespace Iron.Networking;

/// <summary>
/// The global networking API: create or join a session and query its state.
/// </summary>
public static partial class Networking
{
    private static NetworkSystem? Current => NetworkSystem.Current;

    /// <summary>Whether a network session is active (hosting, joining or joined).</summary>
    public static bool IsActive => Current?.IsSessionActive ?? false;

    /// <summary>Whether this machine is the host. Also <c>true</c> when no session is active (singleplayer).</summary>
    public static bool IsHost => Current is not { IsSessionActive: true } system || system.IsHost;

    /// <summary>Whether this machine is a client of another host.</summary>
    public static bool IsClient => Current is { IsSessionActive: true, IsHost: false };

    /// <summary>Whether we are still joining a session.</summary>
    public static bool IsConnecting => Current?.IsConnecting ?? false;

    /// <summary>Whether this machine is a dedicated server.</summary>
    public static bool IsDedicatedServer => Current?.IsDedicatedServer ?? false;

    /// <summary>
    /// Whether the session moves to another player when the host leaves, crashes or times out (see
    /// <see cref="HostTimeout"/>).
    /// </summary>
    public static bool IsHostMigrationEnabled => Current is { IsSessionActive: true } system && (system.IsHost ? system.CanHandoffHost() : GetData("$migration") == "1");

    /// <summary>The host connection, or <c>null</c>.</summary>
    public static Connection? HostConnection => Connection.Host;

    /// <summary>Every connection in the session.</summary>
    public static IReadOnlyList<Connection> Connections => Connection.All;

    /// <summary>Find a connection by id.</summary>
    public static Connection? FindConnection(Guid id) => Connection.Find(id);

    /// <summary>Every networked object.</summary>
    public static IReadOnlyCollection<NetworkObject> Objects => Current?.Objects ?? (IReadOnlyCollection<NetworkObject>)Array.Empty<NetworkObject>();

    /// <summary>Find a networked object by id.</summary>
    public static NetworkObject? FindObject(Guid id) => Current?.FindObject(id);

    /// <summary>The networked object an engine object belongs to (as root or component), or <c>null</c>.</summary>
    public static NetworkObject? FindObjectOf(object component) =>
        Current is { } system && system.TryGetObjectOf(component, out var networkObject) ? networkObject : null;

    /// <summary>
    /// Network ticks per second for synchronized members. The host's value is the one that counts: it publishes it, and
    /// clients send and expect snapshots at that rate whatever they set. Default 60.
    /// </summary>
    public static float UpdateRate { get; set; } = 60f;

    /// <summary>
    /// How far in the past proxies render interpolated values, in seconds. By default it follows the network: two
    /// update intervals (<c>2 / UpdateRate</c>) plus the measured arrival jitter, so it grows on a jittery link and
    /// shrinks on a clean one. Setting a value above zero pins it; setting 0 returns to automatic. Reading it gives the
    /// delay in use.
    /// </summary>
    public static double InterpolationTime
    {
        get => Current?.InterpolationDelay ?? 2.0 / Math.Clamp(UpdateRate, 1, 500);
        set => InterpolationOverride = Math.Max(0, value);
    }

    internal static double InterpolationOverride { get; private set; }

    /// <summary>
    /// Seconds without a change after which a networked object goes dormant (see <see cref="NetworkObject.IsDormant"/>):
    /// it is then checked for changes only every few network ticks, which saves the per-tick cost of reading all its
    /// synchronized members. A change shows up on proxies up to 8 ticks later than for an awake object;
    /// <see cref="NetworkObject.Wake"/> removes that delay. 0 disables dormancy. Default 1.
    /// </summary>
    public static double DormancyDelay { get; set; } = 1.0;

    /// <summary>
    /// Outgoing state per connection in kilobytes per second. When more changed state is waiting than fits, the
    /// objects that were served least recently go first and the rest wait for the next tick. Clamped to 1 through
    /// 1048576. Default 5120.
    /// </summary>
    public static int SendRate { get; set; } = 5120;

    /// <summary>The most state packets sent to one connection in one network tick. Default 1024.</summary>
    public static int MaxOutgoingMessagesPerTick { get; set; } = 1024;

    /// <summary>
    /// Compress ENet packets with zstd. ENet applies the compressor to the whole connection, so host and clients must
    /// agree: set it identically before hosting or joining. Other transports ignore it. Default true.
    /// </summary>
    public static bool Compression { get; set; } = true;

    // Declared before LocalName: static initializers run in textual order.
    internal static readonly string DefaultName = "Player-" + Guid.NewGuid().ToString("N")[..4];

    /// <summary>
    /// The name this machine joins with. It is sent to every peer in the session (it is the connection's
    /// <see cref="Connection.Name"/>), so games should set it, for example to a player-chosen name, before hosting or
    /// joining. The default is a neutral "Player" name, never the operating system account name.
    /// </summary>
    public static string LocalName { get; set; } = DefaultName;

    private static readonly HashSet<string> Spawnables = new(StringComparer.Ordinal);

    /// <summary>
    /// Allow clients to spawn objects from the scene at <paramref name="scenePath"/>. Once any scene is registered,
    /// the host refuses client spawns of scenes that are not; with none registered, clients may spawn any scene of
    /// the game (never an engine class, a file outside <c>res://</c>, or a scene that came over the network).
    /// </summary>
    public static void RegisterSpawnable(string scenePath)
    {
        lock (Spawnables)
            Spawnables.Add(scenePath);
    }

    /// <summary>Whether clients may spawn <paramref name="scenePath"/> (see <see cref="RegisterSpawnable"/>).</summary>
    public static bool IsSpawnable(string scenePath)
    {
        lock (Spawnables)
            return Spawnables.Count == 0 || Spawnables.Contains(scenePath);
    }

    /// <summary>
    /// Password for joining a password-protected lobby. It never leaves this machine: the host sends a random
    /// challenge and the client answers with a proof derived from the password (see <see cref="JoinAccess"/>).
    /// </summary>
    public static string Password { get; set; } = "";

    /// <summary>
    /// Whom to trust when connecting to <c>dtls://</c> and <c>wss://</c> targets: a pinned certificate
    /// (<see cref="TransportSecurity.TrustedCertificatePath"/>), anything (<see cref="TransportSecurity.AllowUnverified"/>,
    /// encrypted but open to impersonation) or, by default, only certificates the system trusts.
    /// </summary>
    public static TransportSecurity Security { get; set; } = new();

    /// <summary>Data sent to the host when joining, readable there with <see cref="Connection.GetUserData"/>.</summary>
    public static Dictionary<string, string> UserData { get; } = new();

    /// <summary>
    /// The port this machine listens on if it becomes host through host migration. 0 (default) uses the port of the
    /// lobby it joined.
    /// </summary>
    public static int HostMigrationPort { get; set; }

    /// <summary>
    /// Seconds without any packet from the host after which a client considers it lost (the host sends a heartbeat
    /// twice a second). When host migration is enabled the remaining players then elect the earliest-joined one as
    /// the new host and carry on from its copy of the scene; otherwise the session ends. A host whose connection
    /// drops is handled the same way at once. Keep it longer than the longest stall the host can have (a blocking load,
    /// for example), or clients will move on without it. 0 or less turns the timeout off. Default 10.
    /// </summary>
    public static double HostTimeout { get; set; } = 10;

    /// <summary>Names and addresses the host refuses to let join.</summary>
    public static BanList Bans { get; } = new();

    /// <summary>The lobby name.</summary>
    public static string ServerName => GetData("$name");

    /// <summary>The scene the host is running.</summary>
    public static string MapName => GetData("$map");

    /// <summary>The lobby's maximum player count.</summary>
    public static int MaxPlayers => int.TryParse(GetData("$max_players"), out var max) ? max : 0;

    /// <summary>Raised on a client when it has joined and loaded the host's snapshot.</summary>
    public static event Action? Connected;

    /// <summary>Raised when the local session ends, with the reason.</summary>
    public static event Action<string>? Disconnected;

    internal static void RaiseConnected() => Connected?.Invoke();

    // Inside Godot nodes the name `Rpc` binds to Node.Rpc(), so `Rpc.Caller` does not compile there. These forward
    // to the Rpc class for code that runs in nodes.

    /// <summary>Same as <see cref="Rpc.Caller"/>, usable inside Godot nodes where <c>Rpc</c> means <c>Node.Rpc</c>.</summary>
    public static Connection Caller => Rpc.Caller;

    /// <summary>Same as <see cref="Rpc.CallerId"/>.</summary>
    public static Guid CallerId => Rpc.CallerId;

    /// <summary>Same as <see cref="Rpc.Calling"/>.</summary>
    public static bool IsCallingRpc => Rpc.Calling;

    /// <summary>Same as <see cref="Rpc.FilterInclude(Predicate{Connection})"/>.</summary>
    public static IDisposable FilterInclude(Predicate<Connection> predicate) => Rpc.FilterInclude(predicate);

    /// <summary>Same as <see cref="Rpc.FilterInclude(IEnumerable{Connection})"/>.</summary>
    public static IDisposable FilterInclude(IEnumerable<Connection> connections) => Rpc.FilterInclude(connections);

    /// <summary>Same as <see cref="Rpc.FilterInclude(Connection)"/>.</summary>
    public static IDisposable FilterInclude(Connection connection) => Rpc.FilterInclude(connection);

    /// <summary>Same as <see cref="Rpc.FilterExclude(Predicate{Connection})"/>.</summary>
    public static IDisposable FilterExclude(Predicate<Connection> predicate) => Rpc.FilterExclude(predicate);

    /// <summary>Same as <see cref="Rpc.FilterExclude(IEnumerable{Connection})"/>.</summary>
    public static IDisposable FilterExclude(IEnumerable<Connection> connections) => Rpc.FilterExclude(connections);

    /// <summary>Same as <see cref="Rpc.FilterExclude(Connection)"/>.</summary>
    public static IDisposable FilterExclude(Connection connection) => Rpc.FilterExclude(connection);

    /// <summary>Set lobby data (host only). Keys starting with <c>$</c> are reserved.</summary>
    public static void SetData(string key, string value)
    {
        if (key.StartsWith('$'))
            throw new ArgumentException("Keys starting with '$' are reserved", nameof(key));
        Current?.GetTable(NetworkSystem.LobbyTable).SetString(key, value);
        if (Current is { IsHost: true } system)
            system.Config.Data[key] = value;
    }

    /// <summary>Get lobby data.</summary>
    public static string GetData(string key, string defaultValue = "") =>
        Current?.GetTable(NetworkSystem.LobbyTable).GetString(key, defaultValue) ?? defaultValue;

    /// <summary>Get (or create) a replicated string table. Only the host can change it.</summary>
    public static StringTable GetStringTable(string name)
    {
        if (name.StartsWith('$'))
            throw new ArgumentException("Table names starting with '$' are reserved", nameof(name));
        return (Current ?? throw new InvalidOperationException("No network session")).GetTable(name);
    }

    /// <summary>The live session state, for the hot-reload quiesce participant.</summary>
    public static INetworkSessionState SessionState => Current ?? (INetworkSessionState)OfflineSession.Instance;

    private sealed class OfflineSession : INetworkSessionState
    {
        public static readonly OfflineSession Instance = new();
        public bool HasPeer => false;
        public int RemotePeerCount => 0;
        public bool ReplicationInFlight => false;
    }

    /// <summary>Host a lobby with default options.</summary>
    public static void CreateLobby() => CreateLobby(new LobbyConfig());

    /// <summary>Host a lobby.</summary>
    public static void CreateLobby(LobbyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var system = CreateSystem();
        try
        {
            system.StartHost(config);
        }
        catch
        {
            NetworkSystem.Current = null;
            throw;
        }
        Advertise(system);
    }

    private static NetworkSystem? _advertised;

    /// <summary>List the lobby this system hosts on the LAN and in the directory.</summary>
    private static void Advertise(NetworkSystem? system)
    {
        _advertised = system;
        NetworkBackend.Advertise?.Invoke(system?.Config);
        PublishToDirectory(system?.Config);
    }

    /// <summary>
    /// URL of a lobby directory (see <see cref="LobbyDirectoryClient"/>), or <c>null</c> for LAN discovery only. While
    /// it is set, a public, not hidden lobby is listed in it from <see cref="CreateLobby(LobbyConfig)"/> until
    /// <see cref="Disconnect"/>, and <see cref="QueryLobbies(float)"/> also returns what it lists. Set it before hosting or querying.
    /// </summary>
    public static string? LobbyDirectory { get; set; }

    private static DirectoryPublisher? _directoryPublisher;

    private static void PublishToDirectory(LobbyConfig? config)
    {
        _directoryPublisher?.Dispose();
        _directoryPublisher = null;
        if (config == null || LobbyDirectory is not { } url || config.Privacy != LobbyPrivacy.Public || config.Hidden)
            return;
        _directoryPublisher = new DirectoryPublisher(url, () => Current is { IsHost: true } system ? new LobbyListing(
            ServerName, config.Port, system.PlayerCount(), config.MaxPlayers, MapName, config.Game, system.Access.HasPassword, config.Transport, config.Encrypted, config.Data) : null,
            message => Current?.World.Log(message, true));
    }

    /// <summary>
    /// Join a lobby. <paramref name="target"/> is <c>host:port</c> (ENet), <c>[ipv6]:port</c>, a
    /// <c>ws://</c>/<c>wss://</c> URL (WebSocket) or a <c>webrtc://host:port</c>/<c>webrtcs://host:port</c> URL
    /// (WebRTC, signaling through the host's WebSocket on that port), optionally followed by <c>#code</c> with an
    /// invite code from <see cref="CreateInvite"/>.
    /// </summary>
    public static void Connect(string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        var system = CreateSystem();
        try
        {
            system.StartClient(target);
        }
        catch
        {
            NetworkSystem.Current = null;
            throw;
        }
    }

    /// <summary>
    /// Leave the session. The host hands the game to another player first when host migration is possible; use
    /// <see cref="DisconnectAsync"/> to wait for that before quitting.
    /// </summary>
    public static void Disconnect()
    {
        Advertise(null);
        Current?.Disconnect();
    }

    /// <summary>Leave the session and wait until any host handoff has completed.</summary>
    public static Task DisconnectAsync()
    {
        var system = Current;
        if (system == null)
            return Task.CompletedTask;
        Disconnect();
        return system.LeaveTask;
    }

    /// <summary>Find public lobbies on the local network and, when <see cref="LobbyDirectory"/> is set, in the directory.</summary>
    public static Task<IReadOnlyList<LobbyInformation>> QueryLobbies(float timeoutSeconds = 1f) => QueryLobbies(null, timeoutSeconds);

    /// <summary>
    /// Like <see cref="QueryLobbies(float)"/>, but only lobbies that pass <paramref name="filter"/>: by game
    /// (<see cref="LobbyConfig.Game"/>), map, lobby data, free slots or password. A directory that cannot be reached
    /// leaves its lobbies out; the LAN ones are still returned.
    /// </summary>
    public static async Task<IReadOnlyList<LobbyInformation>> QueryLobbies(LobbyFilter? filter, float timeoutSeconds = 1f)
    {
        NetworkBackend.EnsureEngineHooks();
        var local = NetworkBackend.QueryLobbies?.Invoke(timeoutSeconds) ?? Task.FromResult<IReadOnlyList<LobbyInformation>>(Array.Empty<LobbyInformation>());
        var remote = QueryDirectory(filter, timeoutSeconds);
        var found = new Dictionary<string, LobbyInformation>();
        foreach (var lobby in (await local.ConfigureAwait(true)).Concat(await remote.ConfigureAwait(true)))
            if ((filter == null || filter.Matches(lobby)) && !found.ContainsKey(lobby.ConnectTarget))
                found[lobby.ConnectTarget] = lobby;
        return found.Values.ToList();
    }

    private static async Task<IReadOnlyList<LobbyInformation>> QueryDirectory(LobbyFilter? filter, float timeoutSeconds)
    {
        if (LobbyDirectory is not { } url)
            return Array.Empty<LobbyInformation>();
        try
        {
            using var client = new LobbyDirectoryClient(url);
            // Reaching a server over the internet takes longer than a broadcast on the LAN.
            return await client.QueryAsync(filter, Math.Max(timeoutSeconds, 3f)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or ArgumentException or InvalidDataException or System.Text.Json.JsonException)
        {
            Current?.World.Log($"Lobby directory query failed: {e.Message}", true);
            return Array.Empty<LobbyInformation>();
        }
    }

    /// <summary>Join the fullest non-full public lobby on the local network. Returns whether one was found.</summary>
    public static async Task<bool> JoinBestLobby(float timeoutSeconds = 1f)
    {
        var lobbies = await QueryLobbies(timeoutSeconds).ConfigureAwait(true);
        var best = lobbies.Where(l => !l.IsFull && !l.HasPassword).OrderByDescending(l => l.Members).FirstOrDefault();
        if (best == null)
            return false;
        Connect(best.ConnectTarget);
        return true;
    }

    /// <summary>
    /// Spawn an engine object on the network. Engine integrations wrap this (for example <c>node.NetworkSpawn()</c>).
    /// When no session is active the object is networked as soon as a lobby is created.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public static bool Spawn(object root, NetworkSpawnOptions options, NetworkMode mode = NetworkMode.Object)
    {
        ArgumentNullException.ThrowIfNull(root);
        NetworkBackend.EnsureEngineHooks();
        if (Current is not { IsSessionActive: true } system)
        {
            NetworkSystem.QueueOfflineSpawn(root, options);
            return true;
        }
        return system.Spawn(root, options, mode);
    }

    private static NetworkSystem CreateSystem()
    {
        NetworkBackend.EnsureEngineHooks();
        if (Current is { IsSessionActive: true })
            throw new InvalidOperationException("A network session is already active. Call Networking.Disconnect first.");
        var world = NetworkBackend.World ?? throw new InvalidOperationException("No network world is installed (NetworkBackend.World)");
        var factory = NetworkBackend.TransportFactory ?? throw new InvalidOperationException("No transport factory is installed (NetworkBackend.TransportFactory)");
        var system = new NetworkSystem(world, factory);
        system.Ended += reason =>
        {
            if (NetworkSystem.Current == system)
                NetworkSystem.Current = null;
            Disconnected?.Invoke(reason);
        };
        NetworkSystem.Current = system;
        NetworkBackend.SystemCreated?.Invoke();
        return system;
    }

    /// <summary>Process the active session. Engine integrations call this once per frame.</summary>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public static void Tick()
    {
        Current?.Tick();
        // A player that became host through a handoff or a host loss lists the lobby it now hosts.
        if (Current is { IsHost: true } host)
        {
            if (_advertised != host)
                Advertise(host);
            _directoryPublisher?.Tick(System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
        }
        else if (_advertised != null)
            Advertise(null);
    }

    private static IReadOnlyList<string>? _inputActions;

    /// <summary>
    /// The input actions clients replicate to the host (at most 64, in the same order on every machine); the host
    /// reads them with <see cref="Connection.Down"/>, <see cref="Connection.Pressed"/> and
    /// <see cref="Connection.Released"/>. <c>null</c> (the default) uses the engine's list: in Godot, the project's
    /// input map actions except the built-in <c>ui_*</c> ones, sorted by name.
    /// </summary>
    public static IReadOnlyList<string>? InputActions
    {
        get => _inputActions;
        set
        {
            if (value != null)
            {
                if (value.Count > 64)
                    throw new ArgumentException("At most 64 input actions can be replicated", nameof(value));
                if (value.Any(string.IsNullOrEmpty) || value.Distinct(StringComparer.Ordinal).Count() != value.Count)
                    throw new ArgumentException("Input actions must be unique and non-empty", nameof(value));
            }
            _inputActions = value;
        }
    }

    /// <summary>
    /// Start a frame of the update (<paramref name="fixedStep"/> false) or fixed (physics) context: input edges that
    /// arrived since the previous frame of that context become visible to <see cref="Connection.Pressed"/> and
    /// <see cref="Connection.Released"/>. Engine integrations call this once per frame of each context.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Advanced)]
    public static void BeginInputFrame(bool fixedStep) => Current?.BeginInputFrame(fixedStep);
}

/// <summary>
/// Extension points used by engine integrations (GodotSharp installs the Godot scene world and the
/// <c>MultiplayerPeer</c> transports). Games can replace <see cref="TransportFactory"/> to add transports.
/// </summary>
public static class NetworkBackend
{
    private static int _hooksProbed;

    /// <summary>The scene the network system operates on.</summary>
    public static INetworkWorld? World { get; set; }

    /// <summary>Creates transports for lobbies and joins.</summary>
    public static INetTransportFactory? TransportFactory { get; set; }

    /// <summary>Called after a session's system is created, so the engine can start ticking it.</summary>
    public static Action? SystemCreated { get; set; }

    /// <summary>Starts (non-null) or stops (null) advertising a lobby for <see cref="Networking.QueryLobbies(float)"/>.</summary>
    public static Action<LobbyConfig?>? Advertise { get; set; }

    /// <summary>Implements <see cref="Networking.QueryLobbies(float)"/>.</summary>
    public static Func<float, Task<IReadOnlyList<LobbyInformation>>>? QueryLobbies { get; set; }

    /// <summary>Local input, sampled into the <see cref="UserCommand"/>s clients send and read for the local connection.</summary>
    public static INetworkInput? Input { get; set; }

    /// <summary>The actions replicated when <see cref="Networking.InputActions"/> is <c>null</c>.</summary>
    public static Func<IEnumerable<string>>? DefaultInputActions { get; set; }

    /// <summary>Whether code is running in the fixed (physics) update, which selects the input context.</summary>
    public static Func<bool>? IsFixedUpdate { get; set; }

    /// <summary>
    /// The object that replaced <c>old</c> in a hot reload (for example the new managed wrapper of a Godot node whose
    /// script was reloaded), or <c>null</c>. Lets the session follow its objects across a reload instead of treating
    /// the old wrappers as destroyed.
    /// </summary>
    public static Func<object, object?>? ReloadSuccessor { get; set; }

    /// <summary>
    /// A hot reload replaced objects (<paramref name="replacementOf"/> maps an old object to its replacement): point
    /// the current session at the new objects.
    /// </summary>
    public static void NotifyReloadCommitted(Func<object, object?>? replacementOf = null)
    {
        if (NetworkSystem.Current is { } system)
            system.RebindAfterReload(replacementOf);
        else
            NetworkSystem.RebindOfflineSpawns(replacementOf);
    }

    /// <summary>
    /// Give the engine integration a chance to install itself (once). GodotSharp's integration type is looked up by
    /// name so this assembly does not depend on it.
    /// </summary>
    public static void EnsureEngineHooks()
    {
        if (Interlocked.Exchange(ref _hooksProbed, 1) != 0)
            return;
        var type = Type.GetType("Iron.Networking.GodotNetworking, GodotSharp", throwOnError: false);
        if (type != null)
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(type.TypeHandle);
    }
}
