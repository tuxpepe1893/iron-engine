// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/DeltaSnapshots/LocalSnapshotState.cs
//   engine/Sandbox.Engine/Scene/Networking/DeltaSnapshots/RemoteSnapshotState.cs
//   engine/Sandbox.Engine/Scene/Networking/DeltaSnapshots/DeltaSnapshotSystem.cs (ObjectState, SentValue)
// Algorithm: every value change is numbered; for each connection and object the sender keeps, per entry, the
// newest change the connection acknowledged and the newest one in flight, so deciding what a connection needs
// is a comparison. Values not acknowledged within the resend time go again. Receivers keep, per slot, the newest
// snapshot id a value came from and ignore older ones.
// Adapted to Iron Engine: values are compared byte-for-byte instead of hashed, entries remember which connection
// authored them (the host relays client-authored values in a star topology), and pooling is omitted.

namespace Iron.Networking;

/// <summary>
/// The current serialized state of one networked object that this machine sends to others.
/// </summary>
internal sealed class LocalSnapshotState
{
    internal sealed class Entry
    {
        public int Slot;
        public byte[] Value = Array.Empty<byte>();
        public int Index;
        public long Change;
        public Guid Author;
    }

    private static long _nextChange;
    private readonly Stack<int> _freeIndices = new();

    public readonly List<Entry> Entries = new();
    public readonly Dictionary<int, Entry> Lookup = new();

    /// <summary>Latest change number of any entry.</summary>
    public long LastChange { get; private set; }

    /// <summary>One more than the highest entry index in use.</summary>
    public int IndexCount { get; private set; }

    /// <summary>Bumped to make every connection forget what it acknowledged for this object.</summary>
    public int ClearGeneration { get; private set; }

    /// <summary>Ownership version; deltas carrying another version are ignored.</summary>
    public ushort Version { get; set; }

    public void ClearConnections() => ClearGeneration++;

    /// <summary>Store <paramref name="value"/> for <paramref name="slot"/>. Returns whether it changed.</summary>
    public bool Set(int slot, ReadOnlySpan<byte> value, Guid author)
    {
        if (Lookup.TryGetValue(slot, out var entry))
        {
            entry.Author = author;
            if (value.SequenceEqual(entry.Value))
                return false;
            entry.Value = value.ToArray();
        }
        else
        {
            entry = new Entry
            {
                Slot = slot,
                Value = value.ToArray(),
                Author = author,
                Index = _freeIndices.Count > 0 ? _freeIndices.Pop() : IndexCount++,
            };
            Entries.Add(entry);
            Lookup[slot] = entry;
        }
        entry.Change = LastChange = Interlocked.Increment(ref _nextChange);
        return true;
    }

    public void SetAuthor(int slot, Guid author)
    {
        if (Lookup.TryGetValue(slot, out var entry))
            entry.Author = author;
    }

    public void Remove(int slot)
    {
        if (!Lookup.Remove(slot, out var entry))
            return;
        Entries.Remove(entry);
        _freeIndices.Push(entry.Index);
        LastChange = Interlocked.Increment(ref _nextChange);
    }
}

/// <summary>
/// What one connection has acknowledged of one object, by entry index.
/// </summary>
internal sealed class ConnectionObjectState
{
    private static int _nextReset;

    public int ClearGeneration = -1;
    public int Resets;
    public long[] Acked = Array.Empty<long>();
    public long[] Sent = Array.Empty<long>();
    public double[] SentAt = Array.Empty<double>();

    /// <summary>When a value of this object last went to the connection (congestion ordering: least recently served first).</summary>
    public double LastSentAt = double.MinValue;

    private long _settledChange = -1;
    private ushort _settledVersion;

    public void Reset(LocalSnapshotState local)
    {
        ClearGeneration = local.ClearGeneration;
        Resets = Interlocked.Increment(ref _nextReset);
        Array.Clear(Acked);
        Array.Clear(Sent);
        _settledChange = -1;
    }

    public void EnsureSize(int count)
    {
        if (Acked.Length >= count)
            return;
        int size = Math.Max(count, Math.Max(8, Acked.Length * 2));
        Array.Resize(ref Acked, size);
        Array.Resize(ref Sent, size);
        Array.Resize(ref SentAt, size);
    }

    /// <summary>Whether <paramref name="entry"/> should go in the next snapshot to this connection.</summary>
    public bool NeedsSend(LocalSnapshotState.Entry entry, double now, double resendTime)
    {
        EnsureSize(entry.Index + 1);
        if (entry.Change <= Acked[entry.Index])
            return false;
        return entry.Change > Sent[entry.Index] || now - SentAt[entry.Index] >= resendTime;
    }

    /// <summary>
    /// Whether the connection acknowledged everything of <paramref name="local"/> the last time it was checked and nothing
    /// changed since, so the object can be skipped without looking at its entries.
    /// </summary>
    public bool IsSettled(LocalSnapshotState local) =>
        _settledChange == local.LastChange && _settledVersion == local.Version && ClearGeneration == local.ClearGeneration;

    public void Settle(LocalSnapshotState local)
    {
        _settledChange = local.LastChange;
        _settledVersion = local.Version;
    }

    public void MarkSent(LocalSnapshotState.Entry entry, double now)
    {
        LastSentAt = now;
        EnsureSize(entry.Index + 1);
        Sent[entry.Index] = entry.Change;
        SentAt[entry.Index] = now;
    }
}

/// <summary>
/// How much state one connection may be sent: a bucket that refills at <see cref="NetworkTuning.SendRate"/> and is
/// drained by the packets sent. Ported idea: s&amp;box Networking.SendRate and MaxOutgoingMessagesPerTick.
/// </summary>
internal sealed class SendBudget
{
    public double Credit;
    public double LastRefill;

    /// <summary>Whether the last tick stopped sending because the budget ran out (so the next orders by waiting time).</summary>
    public bool Congested;

    private readonly NetworkTuning _tuning;

    public SendBudget(double now, NetworkTuning tuning)
    {
        _tuning = tuning;
        LastRefill = now;
        Credit = Capacity;
    }

    private double PerSecond => Math.Clamp(_tuning.EffectiveSendRate, 1, 1024 * 1024) * 1024.0;

    // Two ticks' worth (and never less than two packets) so a pause does not save up a burst.
    private double Capacity => Math.Max(PerSecond * 2.0 / _tuning.EffectiveUpdateRate, NetworkSystem.MaxDeltaPacket * 2);

    public void Refill(double now)
    {
        double elapsed = Math.Clamp(now - LastRefill, 0, 1.0);
        LastRefill = now;
        Credit = Math.Min(Credit + PerSecond * elapsed, Capacity);
    }
}

/// <summary>
/// A value in a snapshot packet, applied to <see cref="ConnectionObjectState.Acked"/> when the packet is acknowledged.
/// </summary>
internal readonly record struct SentValue(Guid ObjectId, int Resets, int Index, long Change);

internal sealed class SentPacket
{
    public readonly List<SentValue> Values = new();
    public double SentTime;
}

/// <summary>
/// For an object another connection sends us snapshots of: the newest snapshot each slot's value came from, so
/// values from older snapshots arriving late are ignored.
/// </summary>
internal sealed class RemoteSnapshotState
{
    private readonly Dictionary<int, uint> _snapshotIds = new();

    /// <summary>Whether <paramref name="newId"/> is newer than <paramref name="lastId"/>, handling wrap-around.</summary>
    internal static bool IsNewer(uint newId, uint lastId) => (int)(newId - lastId) > 0;

    /// <summary>A value for <paramref name="slot"/> arrived in <paramref name="snapshotId"/>. Returns whether it is the newest seen.</summary>
    public bool Accept(int slot, uint snapshotId)
    {
        if (_snapshotIds.TryGetValue(slot, out var last) && !IsNewer(snapshotId, last))
            return false;
        _snapshotIds[slot] = snapshotId;
        return true;
    }

    public void Clear() => _snapshotIds.Clear();
}

/// <summary>
/// Estimates the offset between a remote clock and ours from timestamped packets, so values interpolate on the
/// sender's timeline rather than by when packets happened to arrive.
/// </summary>
internal sealed class ClockOffset
{
    private bool _known;
    private double _offset;
    private double _lastSample;
    private double _jitter;

    /// <summary>
    /// How late packets arrive beyond the fastest ones seen, in seconds: rises at once with a late packet and falls
    /// slowly, so it tracks the high end of the arrival variation. 0 when no packet arrived for two seconds.
    /// </summary>
    public double Jitter(double localNow) => localNow - _lastSample > 2.0 ? 0 : _jitter;

    /// <summary>Remote time mapped onto the local clock.</summary>
    public double ToLocal(double remoteTime) => remoteTime + _offset;

    public void Sample(double remoteTime, double localNow)
    {
        double sample = localNow - remoteTime;
        if (!_known || sample < _offset)
        {
            _offset = sample;
            _known = true;
        }
        else
        {
            // Drift slowly toward later samples so a single lucky low-latency packet does not pin the offset forever.
            double elapsed = Math.Max(0, localNow - _lastSample);
            _offset = Math.Min(sample, _offset + elapsed * 0.02);
        }
        double late = localNow - remoteTime - _offset;
        _jitter = late > _jitter ? late : _jitter + (late - _jitter) * 0.02;
        _lastSample = localNow;
    }

    private double _delay;
    private double _delayUpdated;

    /// <summary>The interpolation delay for values from this sender (see <see cref="UpdateDelay"/>), or <paramref name="baseDelay"/> before it was measured.</summary>
    public double Delay(double baseDelay) => _delay > 0 ? _delay : baseDelay;

    /// <summary>
    /// Two update intervals (<paramref name="baseDelay"/>) plus this sender's arrival jitter. A bigger target is taken at
    /// once (starving the buffer shows as stutter); a smaller one is approached slowly so the render time does not jump
    /// back and forth.
    /// </summary>
    public void UpdateDelay(double now, double baseDelay)
    {
        double target = Math.Clamp(baseDelay + Jitter(now), baseDelay, 1.0);
        double elapsed = Math.Clamp(now - _delayUpdated, 0, 1.0);
        _delayUpdated = now;
        _delay = _delay <= 0 || target > _delay ? target : Math.Max(target, _delay - elapsed * 0.05);
    }
}
