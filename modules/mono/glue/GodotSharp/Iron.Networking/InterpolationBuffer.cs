// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.System/Math/Interpolation/InterpolationBuffer.cs, IInterpolator.cs
//   engine/Sandbox.Engine/Scene/Networking/InterpolatedSyncVar.cs (Update timing rules)
// Adapted to Iron Engine: public so engine code can reuse it; interpolators are registered per type in
// NetInterpolators instead of being implemented by the value types themselves.

namespace Iron.Networking;

/// <summary>
/// Interpolates between two values.
/// </summary>
/// <typeparam name="T">Value type.</typeparam>
public interface IInterpolator<T>
{
    /// <summary>Blend from <paramref name="a"/> to <paramref name="b"/> by <paramref name="delta"/> in [0, 1].</summary>
    public T Interpolate(T a, T b, float delta);
}

/// <summary>
/// <see cref="IInterpolator{T}"/> backed by a delegate.
/// </summary>
/// <typeparam name="T">Value type.</typeparam>
public sealed class DelegateInterpolator<T> : IInterpolator<T>
{
    private readonly Func<T, T, float, T> _func;

    /// <summary>Wrap <paramref name="func"/>.</summary>
    public DelegateInterpolator(Func<T, T, float, T> func) => _func = func;

    /// <inheritdoc />
    public T Interpolate(T a, T b, float delta) => _func(a, b, delta);
}

/// <summary>
/// Interpolators used for <see cref="SyncFlags.Interpolate"/> members and network transforms.
/// </summary>
public static class NetInterpolators
{
    private static readonly Dictionary<Type, object> Registered = new()
    {
        [typeof(float)] = new DelegateInterpolator<float>((a, b, t) => a + (b - a) * t),
        [typeof(double)] = new DelegateInterpolator<double>((a, b, t) => a + (b - a) * t),
    };

    static NetInterpolators()
    {
        NetworkBackend.EnsureEngineHooks();
    }

    /// <summary>Register the interpolator for <typeparamref name="T"/>.</summary>
    public static void Register<T>(Func<T, T, float, T> interpolate)
    {
        lock (Registered)
            Registered[typeof(T)] = new DelegateInterpolator<T>(interpolate);
    }

    /// <summary>The interpolator for <typeparamref name="T"/>, or <c>null</c>.</summary>
    public static IInterpolator<T>? Get<T>()
    {
        lock (Registered)
            return Registered.TryGetValue(typeof(T), out var found) ? (IInterpolator<T>)found : null;
    }
}

/// <summary>
/// A time-ordered buffer of states that can be queried at any time between them.
/// </summary>
/// <typeparam name="T">State type.</typeparam>
public sealed class InterpolationBuffer<T>
{
    /// <summary>A state and the time it applies at.</summary>
    public readonly struct Entry
    {
        /// <summary>Time of the state.</summary>
        public double Time { get; }

        /// <summary>The state.</summary>
        public T State { get; }

        /// <summary>Create an entry.</summary>
        public Entry(T state, double time)
        {
            State = state;
            Time = time;
        }
    }

    private readonly List<Entry> _buffer = new();
    private readonly IInterpolator<T> _interpolator;

    /// <summary>Create a buffer that blends with <paramref name="interpolator"/>.</summary>
    public InterpolationBuffer(IInterpolator<T> interpolator) => _interpolator = interpolator;

    /// <summary>Is the buffer empty?</summary>
    public bool IsEmpty => _buffer.Count == 0;

    /// <summary>Number of entries.</summary>
    public int Count => _buffer.Count;

    /// <summary>Oldest entry.</summary>
    public Entry First => _buffer[0];

    /// <summary>Newest entry.</summary>
    public Entry Last => _buffer[^1];

    /// <summary>Query the buffer at <paramref name="now"/>, clamping to the first and last entries.</summary>
    /// <exception cref="InvalidOperationException">The buffer is empty.</exception>
    public T Query(double now) => QueryAndCull(now, double.NegativeInfinity);

    /// <summary>
    /// Interpolate the buffer at <paramref name="now"/> and drop entries older than <paramref name="cullBefore"/> in one
    /// pass. <paramref name="cullBefore"/> must not be later than <paramref name="now"/>.
    /// </summary>
    public T QueryAndCull(double now, double cullBefore)
    {
        if (IsEmpty)
            throw new InvalidOperationException("No snapshots in interpolation buffer!");
        int count = _buffer.Count;
        int removeCount = 0;
        T result;
        if (_buffer[0].Time > now)
        {
            result = _buffer[0].State;
        }
        else if (_buffer[count - 1].Time < now)
        {
            result = _buffer[count - 1].State;
            while (removeCount < count - 1 && _buffer[removeCount].Time < cullBefore)
                removeCount++;
        }
        else
        {
            result = _buffer[count - 1].State;
            for (int i = 0; i < count; i++)
            {
                if (_buffer[i].Time < cullBefore)
                    removeCount++;
                if (i < count - 1 && _buffer[i].Time <= now && now <= _buffer[i + 1].Time)
                {
                    double span = _buffer[i + 1].Time - _buffer[i].Time;
                    float delta = span <= 0 ? 1f : (float)((now - _buffer[i].Time) / span);
                    result = _interpolator.Interpolate(_buffer[i].State, _buffer[i + 1].State, delta);
                    break;
                }
            }
        }
        if (removeCount > 0)
            _buffer.RemoveRange(0, removeCount);
        return result;
    }

    /// <summary>Add a state at <paramref name="time"/>. Out-of-order states are ignored; same-or-later times replace newer entries.</summary>
    public void Add(T state, double time)
    {
        if (!IsEmpty && time < Last.Time)
            return;
        while (_buffer.Count > 0 && _buffer[^1].Time >= time)
            _buffer.RemoveAt(_buffer.Count - 1);
        _buffer.Add(new Entry(state, time));
    }

    /// <summary>Remove every entry.</summary>
    public void Clear() => _buffer.Clear();

    /// <summary>Remove entries older than <paramref name="oldTime"/>.</summary>
    public void CullOlderThan(double oldTime)
    {
        int removeCount = 0;
        while (removeCount < _buffer.Count && _buffer[removeCount].Time < oldTime)
            removeCount++;
        if (removeCount > 0)
            _buffer.RemoveRange(0, removeCount);
    }
}

internal interface ISyncInterpolation
{
    public void Push(NetReader reader, double time, double sendInterval, double now, double interpolationTime);
    public void Apply(object component, double renderTime, double cullBefore);
    public void Clear();
}

/// <summary>
/// Receive-side state of one interpolated member: timing rules from s&amp;box <c>InterpolatedSyncVar.Update</c>.
/// </summary>
internal sealed class SyncInterpolationState<TOwner, TValue> : ISyncInterpolation where TOwner : class
{
    private readonly InterpolationBuffer<TValue> _buffer;
    private readonly Action<TOwner, TValue> _set;
    private readonly Func<NetReader, TValue>? _read;

    public SyncInterpolationState(IInterpolator<TValue> interpolator, Action<TOwner, TValue> set, Func<NetReader, TValue>? read = null)
    {
        _buffer = new InterpolationBuffer<TValue>(interpolator);
        _set = set;
        _read = read;
    }

    public void Push(NetReader reader, double time, double sendInterval, double now, double interpolationTime)
    {
        var value = _read != null ? _read(reader) : NetSerializer<TValue>.Read(reader);
        // After a pause, hold the old value until one update before this one instead of jumping to it.
        if (!_buffer.IsEmpty && time - _buffer.Last.Time > sendInterval * 2 + 0.1)
            _buffer.Add(_buffer.Last.State, time - sendInterval);
        _buffer.Add(value, time);
        _buffer.CullOlderThan(now - interpolationTime * 3);
    }

    public void Apply(object component, double renderTime, double cullBefore)
    {
        if (_buffer.IsEmpty)
            return;
        _set((TOwner)component, _buffer.QueryAndCull(renderTime, cullBefore));
    }

    public void Clear() => _buffer.Clear();
}
