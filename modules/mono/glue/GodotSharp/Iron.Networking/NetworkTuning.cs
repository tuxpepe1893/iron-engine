namespace Iron.Networking;

/// <summary>
/// The tuning settings of one <see cref="NetworkSystem"/>. Each is unset by default and then follows the process-wide
/// value on <see cref="Networking"/>; setting one here changes only this system, so two systems in one process (a
/// host and a client in the editor, or tests) can differ.
/// </summary>
internal sealed class NetworkTuning
{
    /// <summary>Overrides <see cref="Networking.FakeLag"/>.</summary>
    public int? FakeLag { get; set; }

    /// <summary>Overrides <see cref="Networking.FakeJitter"/>.</summary>
    public int? FakeJitter { get; set; }

    /// <summary>Overrides <see cref="Networking.FakePacketLoss"/>.</summary>
    public float? FakePacketLoss { get; set; }

    /// <summary>Overrides <see cref="Networking.FakePacketDuplication"/>.</summary>
    public float? FakePacketDuplication { get; set; }

    /// <summary>Overrides the interpolation delay set with <see cref="Networking.InterpolationTime"/> (0 is automatic).</summary>
    public double? InterpolationTime { get; set; }

    /// <summary>Overrides <see cref="Networking.DormancyDelay"/>.</summary>
    public double? DormancyDelay { get; set; }

    /// <summary>Overrides <see cref="Networking.SendRate"/>.</summary>
    public int? SendRate { get; set; }

    /// <summary>Overrides <see cref="Networking.UpdateRate"/> on a host. A client uses the host's, see <see cref="HostUpdateRate"/>.</summary>
    public float? UpdateRate { get; set; }

    /// <summary>The update rate the host published, or 0 on a host and while there is none. It beats the client's own setting: senders and receivers have to agree on the interval between snapshots.</summary>
    public float HostUpdateRate { get; set; }

    internal int EffectiveFakeLag => FakeLag ?? Networking.FakeLag;
    internal int EffectiveFakeJitter => FakeJitter ?? Networking.FakeJitter;
    internal float EffectiveFakePacketLoss => FakePacketLoss ?? Networking.FakePacketLoss;
    internal float EffectiveFakePacketDuplication => FakePacketDuplication ?? Networking.FakePacketDuplication;
    internal double EffectiveInterpolation => InterpolationTime ?? Networking.InterpolationOverride;
    internal double EffectiveDormancyDelay => DormancyDelay ?? Networking.DormancyDelay;
    internal int EffectiveSendRate => SendRate ?? Networking.SendRate;
    internal float EffectiveUpdateRate => Math.Clamp(HostUpdateRate > 0 ? HostUpdateRate : UpdateRate ?? Networking.UpdateRate, 1, 500);
}
