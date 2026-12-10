// Modelled on Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/ConnectionStats.cs
// Adapted to Iron Engine: the numbers come from the transport wrapper (MeteredTransport) instead of Steam, so they are
// the same on every transport. Rates cover the last second.

using System.Globalization;

namespace Iron.Networking;

/// <summary>
/// Measurements of one connection, or of all of this machine's traffic (see <see cref="Connection.Stats"/>).
/// Every transport packet is one Iron network message.
/// </summary>
public readonly struct ConnectionStats
{
    /// <summary>Round-trip time in milliseconds, including <see cref="Networking.FakeLag"/>. -1 when the transport has not measured one (yet): the simulated lag is not added to it.</summary>
    public float Ping { get; init; }

    /// <summary>How much the round-trip time varies, in milliseconds (the transport's variance plus the measured variation of the delay <see cref="Networking.FakeJitter"/> adds to this machine's sends).</summary>
    public float Jitter { get; init; }

    /// <summary>Fraction (0 to 1) of outgoing packets lost, as the transport reports it plus those dropped by <see cref="Networking.FakePacketLoss"/>.</summary>
    public float PacketLoss { get; init; }

    /// <summary>Bytes received per second.</summary>
    public float InBytesPerSecond { get; init; }

    /// <summary>Bytes sent per second.</summary>
    public float OutBytesPerSecond { get; init; }

    /// <summary>Messages received per second.</summary>
    public float InMessagesPerSecond { get; init; }

    /// <summary>Messages sent per second.</summary>
    public float OutMessagesPerSecond { get; init; }

    /// <summary>Bytes received since the session started.</summary>
    public long InBytes { get; init; }

    /// <summary>Bytes sent since the session started.</summary>
    public long OutBytes { get; init; }

    /// <summary>Messages received since the session started.</summary>
    public long InMessages { get; init; }

    /// <summary>Messages sent since the session started.</summary>
    public long OutMessages { get; init; }

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"ConnectionStats(ping {(Ping < 0 ? "?" : Ping.ToString("0", CultureInfo.InvariantCulture))}ms, jitter {Jitter:0}ms, loss {PacketLoss * 100:0.#}%, in {InBytesPerSecond:0} B/s {InMessagesPerSecond:0} msg/s, out {OutBytesPerSecond:0} B/s {OutMessagesPerSecond:0} msg/s)");
}

/// <summary>
/// How many messages of one protocol message type crossed the wire since the session started (see <see cref="Networking.MessageStatistics"/>).
/// </summary>
/// <param name="Type">The message type's name, such as <c>Delta</c>, <c>Rpc</c> or <c>Message</c>.</param>
/// <param name="InMessages">Messages received.</param>
/// <param name="InBytes">Bytes received.</param>
/// <param name="OutMessages">Messages sent.</param>
/// <param name="OutBytes">Bytes sent.</param>
public readonly record struct MessageTypeStats(string Type, long InMessages, long InBytes, long OutMessages, long OutBytes);

/// <summary>Counts packets and bytes, and their rate over the last second (ten buckets of 100 ms).</summary>
internal sealed class RateMeter
{
    private const int Buckets = 10;
    private readonly long[] _bytes = new long[Buckets];
    private readonly long[] _packets = new long[Buckets];
    private readonly long[] _stamp = new long[Buckets];

    public long TotalBytes { get; private set; }
    public long TotalPackets { get; private set; }

    public void Add(int bytes, double now)
    {
        long index = (long)(now * Buckets);
        int slot = (int)(index % Buckets);
        if (_stamp[slot] != index)
        {
            _stamp[slot] = index;
            _bytes[slot] = 0;
            _packets[slot] = 0;
        }
        _bytes[slot] += bytes;
        _packets[slot]++;
        TotalBytes += bytes;
        TotalPackets++;
    }

    public float BytesPerSecond(double now) => Sum(_bytes, now);

    public float PacketsPerSecond(double now) => Sum(_packets, now);

    private float Sum(long[] values, double now)
    {
        long index = (long)(now * Buckets);
        long sum = 0;
        for (int i = 0; i < Buckets; i++)
            if (_stamp[i] > index - Buckets && _stamp[i] <= index)
                sum += values[i];
        return sum;
    }
}
