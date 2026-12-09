// Modelled on Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/Networking.cs (FakeLag, FakePacketLoss, LocalStats, HostStats) and
//   Networking.Debug.cs (AddEmptyConnection)
// Adapted to Iron Engine: the conditions are applied by MeteredTransport on top of any transport.

namespace Iron.Networking;

public static partial class Networking
{
    /// <summary>
    /// Latency in milliseconds added to every packet this machine sends. Takes effect at once, on any transport.
    /// The other end's sends are not slowed: set it on both machines to delay both directions. Default 0.
    /// </summary>
    public static int FakeLag { get; set; }

    /// <summary>Up to this many extra milliseconds, picked at random per packet, on top of <see cref="FakeLag"/>. Unreliable packets can overtake each other; reliable ones keep their order. Default 0.</summary>
    public static int FakeJitter { get; set; }

    /// <summary>Percent (0 to 100) of the unreliable packets this machine sends that are dropped. Reliable packets are never dropped, as a real transport resends them. Default 0.</summary>
    public static float FakePacketLoss { get; set; }

    /// <summary>Percent (0 to 100) of the unreliable packets this machine sends that arrive twice. Default 0.</summary>
    public static float FakePacketDuplication { get; set; }

    /// <summary>Measurements of everything this machine sends and receives (<see cref="Connection.Local"/>).</summary>
    public static ConnectionStats LocalStats => Connection.Local.Stats;

    /// <summary>Measurements of the host: on a client the link to the host, on the host everything it exchanges with all clients.</summary>
    public static ConnectionStats HostStats => Connection.Host?.Stats ?? default;

    /// <summary>
    /// How many messages of each protocol message type this machine sent and received since the session started, for
    /// profiling. Types that never occurred are left out.
    /// </summary>
    public static IReadOnlyList<MessageTypeStats> MessageStatistics => Current?.GetMessageStatistics() ?? Array.Empty<MessageTypeStats>();

    /// <summary>
    /// Add a connection that has no peer behind it, to fill a lobby for load tests (host only). It is active, counts
    /// against <see cref="MaxPlayers"/>, receives the host's <see cref="INetworkListener"/> callbacks and is not visible
    /// to clients. It can send and receive nothing; <see cref="Connection.Kick"/> removes it.
    /// </summary>
    public static Connection AddEmptyConnection(string? name = null) =>
        Current is { IsSessionActive: true, IsHost: true } system ? system.AddEmptyConnection(name) : throw new InvalidOperationException("Only a host can add empty connections");
}
