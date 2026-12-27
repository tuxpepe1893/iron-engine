// Gameplay timers adapted from Facepunch's s&box (MIT, see THIRD_PARTY_NOTICES.md).
#nullable enable

using System;
using System.Threading;

namespace Godot;

internal static class GameplayClock
{
    private static double _seconds;

    internal static double Now => Volatile.Read(ref _seconds);
    internal static double RealNow => Time.GetTicksUsec() * 0.000001;

    // The root's process delta already includes time scale and the engine's frame cap.
    internal static void EndFrame()
    {
        if (Engine.GetMainLoop() is SceneTree { Paused: false } tree)
            Volatile.Write(ref _seconds, Now + tree.Root.GetProcessDeltaTime());
    }
}

/// <summary>Elapsed seconds since an event, using scaled, unpaused scene time.</summary>
public readonly struct TimeSince : IEquatable<TimeSince>
{
    private readonly double _target;

    private TimeSince(double now, double seconds)
    {
        _target = now - seconds;
    }

    /// <summary>Absolute event time in seconds.</summary>
    public float Absolute => (float)_target;
    /// <summary>Seconds since the event.</summary>
    public float Relative => (float)(GameplayClock.Now - _target);
    public static implicit operator TimeSince(double seconds) => new(GameplayClock.Now, seconds);
    public static implicit operator TimeSince(float seconds) => new(GameplayClock.Now, seconds);
    public static explicit operator double(TimeSince value) => GameplayClock.Now - value._target;
    public static implicit operator float(TimeSince value) => (float)(double)value;

    public bool Equals(TimeSince other) => _target.Equals(other._target);
    public override bool Equals(object? obj) => obj is TimeSince other && Equals(other);
    public override int GetHashCode() => _target.GetHashCode();
    public override string ToString() => Relative.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static bool operator ==(TimeSince left, TimeSince right) => left.Equals(right);
    public static bool operator !=(TimeSince left, TimeSince right) => !left.Equals(right);
}

/// <summary>A countdown that converts to true when expired, using scaled, unpaused scene time.</summary>
public readonly struct TimeUntil : IEquatable<TimeUntil>
{
    private readonly double _target;
    private readonly double _start;

    private TimeUntil(double now, double seconds)
    {
        _start = now;
        _target = now + seconds;
    }

    /// <summary>Absolute deadline in seconds.</summary>
    public float Absolute => (float)_target;
    /// <summary>Seconds remaining, negative after expiry.</summary>
    public float Relative => (float)(_target - GameplayClock.Now);
    /// <summary>Seconds since the countdown was assigned.</summary>
    public float Passed => (float)(GameplayClock.Now - _start);
    /// <summary>Progress from zero to one. A nonpositive duration is already complete.</summary>
    public float Fraction => _target <= _start ? 1 : (float)Math.Clamp((GameplayClock.Now - _start) / (_target - _start), 0, 1);

    public static implicit operator bool(TimeUntil value) => GameplayClock.Now >= value._target;
    public static implicit operator TimeUntil(double seconds) => new(GameplayClock.Now, seconds);
    public static implicit operator TimeUntil(float seconds) => new(GameplayClock.Now, seconds);
    public static explicit operator double(TimeUntil value) => value._target - GameplayClock.Now;
    public static implicit operator float(TimeUntil value) => (float)(double)value;

    public bool Equals(TimeUntil other) => _target.Equals(other._target);
    public override bool Equals(object? obj) => obj is TimeUntil other && Equals(other);
    public override int GetHashCode() => _target.GetHashCode();
    public override string ToString() => Relative.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static bool operator ==(TimeUntil left, TimeUntil right) => left.Equals(right);
    public static bool operator !=(TimeUntil left, TimeUntil right) => !left.Equals(right);
}

/// <summary>Elapsed seconds since an event, using monotonic real time.</summary>
public readonly struct RealTimeSince : IEquatable<RealTimeSince>
{
    private readonly double _target;

    private RealTimeSince(double now, double seconds)
    {
        _target = now - seconds;
    }

    /// <summary>Absolute event time in seconds.</summary>
    public double Absolute => _target;
    /// <summary>Seconds since the event.</summary>
    public double Relative => (GameplayClock.RealNow - _target);
    public static implicit operator RealTimeSince(double seconds) => new(GameplayClock.RealNow, seconds);
    public static implicit operator RealTimeSince(float seconds) => new(GameplayClock.RealNow, seconds);
    public static explicit operator double(RealTimeSince value) => GameplayClock.RealNow - value._target;
    public static implicit operator float(RealTimeSince value) => (float)(double)value;

    public bool Equals(RealTimeSince other) => _target.Equals(other._target);
    public override bool Equals(object? obj) => obj is RealTimeSince other && Equals(other);
    public override int GetHashCode() => _target.GetHashCode();
    public override string ToString() => Relative.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static bool operator ==(RealTimeSince left, RealTimeSince right) => left.Equals(right);
    public static bool operator !=(RealTimeSince left, RealTimeSince right) => !left.Equals(right);
}

/// <summary>A countdown that converts to true when expired, using monotonic real time.</summary>
public readonly struct RealTimeUntil : IEquatable<RealTimeUntil>
{
    private readonly double _target;
    private readonly double _start;

    private RealTimeUntil(double now, double seconds)
    {
        _start = now;
        _target = now + seconds;
    }

    /// <summary>Absolute deadline in seconds.</summary>
    public double Absolute => _target;
    /// <summary>Seconds remaining, negative after expiry.</summary>
    public double Relative => (_target - GameplayClock.RealNow);
    /// <summary>Seconds since the countdown was assigned.</summary>
    public double Passed => (GameplayClock.RealNow - _start);
    /// <summary>Progress from zero to one. A nonpositive duration is already complete.</summary>
    public double Fraction => _target <= _start ? 1 : Math.Clamp((GameplayClock.RealNow - _start) / (_target - _start), 0, 1);

    public static implicit operator bool(RealTimeUntil value) => GameplayClock.RealNow >= value._target;
    public static implicit operator RealTimeUntil(double seconds) => new(GameplayClock.RealNow, seconds);
    public static implicit operator RealTimeUntil(float seconds) => new(GameplayClock.RealNow, seconds);
    public static explicit operator double(RealTimeUntil value) => value._target - GameplayClock.RealNow;
    public static implicit operator float(RealTimeUntil value) => (float)(double)value;

    public bool Equals(RealTimeUntil other) => _target.Equals(other._target);
    public override bool Equals(object? obj) => obj is RealTimeUntil other && Equals(other);
    public override int GetHashCode() => _target.GetHashCode();
    public override string ToString() => Relative.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public static bool operator ==(RealTimeUntil left, RealTimeUntil right) => left.Equals(right);
    public static bool operator !=(RealTimeUntil left, RealTimeUntil right) => !left.Equals(right);
}
