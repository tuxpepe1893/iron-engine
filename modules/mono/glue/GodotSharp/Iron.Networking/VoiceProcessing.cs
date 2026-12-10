// Ported in part from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Utility/VoiceManager.cs (20 ms frames, the noise gate's hold time and pre-roll frames)
//   engine/Sandbox.Engine/Systems/Chat/VoiceChat.Speaker.cs (per-speaker playback that fills gaps with silence and
//   goes idle after a second without packets)
// Adapted to Iron Engine: capture and playback are engine-free sample buffers (the Godot side feeds them from
// AudioEffectCapture and AudioStreamGenerator), the codec is pluggable (see VoiceCodec.cs) and packets carry frame
// sequence numbers so receivers can order, de-duplicate and conceal lost frames.

using System.Buffers.Binary;

namespace Iron.Networking;

/// <summary>
/// Streaming sample-rate converter for mono audio: linear interpolation, with a two-pole low-pass in front when
/// downsampling so the voice band does not alias. Keeps its state between calls, so audio can be fed in any chunk size.
/// </summary>
public sealed class VoiceResampler
{
    private double _position; // Fractional read position relative to _previous.
    private float _previous;
    private bool _primed;
    private float _lp1, _lp2;

    /// <summary>Input sample rate, in Hz.</summary>
    public int InputRate { get; private set; }

    /// <summary>Output sample rate, in Hz.</summary>
    public int OutputRate { get; private set; }

    /// <summary>Create a converter from <paramref name="inputRate"/> to <paramref name="outputRate"/>.</summary>
    public VoiceResampler(int inputRate, int outputRate) => SetRates(inputRate, outputRate);

    /// <summary>Change the rates (for example when the audio device changes); resets the state.</summary>
    public void SetRates(int inputRate, int outputRate)
    {
        if (inputRate <= 0 || outputRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(inputRate), "Sample rates must be positive");
        InputRate = inputRate;
        OutputRate = outputRate;
        Reset();
    }

    /// <summary>Forget buffered state.</summary>
    public void Reset()
    {
        _position = 0;
        _previous = 0;
        _primed = false;
        _lp1 = _lp2 = 0;
    }

    /// <summary>Convert <paramref name="input"/> and append the output samples to <paramref name="output"/>.</summary>
    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        if (InputRate == OutputRate)
        {
            foreach (float s in input)
                output.Add(s);
            return;
        }
        bool down = OutputRate < InputRate;
        // One-pole coefficient for a cutoff at ~45% of the output rate, applied twice.
        float alpha = down ? 1f - MathF.Exp(-2f * MathF.PI * 0.45f * OutputRate / InputRate) : 1f;
        double step = (double)InputRate / OutputRate;
        foreach (float raw in input)
        {
            float sample = raw;
            if (down)
            {
                _lp1 += alpha * (sample - _lp1);
                _lp2 += alpha * (_lp1 - _lp2);
                sample = _lp2;
            }
            if (!_primed)
            {
                _previous = sample;
                _primed = true;
                continue;
            }
            // Emit every output sample that falls between _previous (t = 0) and sample (t = 1).
            while (_position < 1.0)
            {
                output.Add((float)(_previous + (sample - _previous) * _position));
                _position += step;
            }
            _position -= 1.0;
            _previous = sample;
        }
    }
}

/// <summary>
/// Noise gate for outgoing voice: a frame is sent while its peak is over <see cref="Threshold"/>, for
/// <see cref="HoldTime"/> after it drops below, and the <see cref="PreRollFrames"/> frames before it opens are sent
/// with it so the start of words is not clipped.
/// </summary>
public sealed class VoiceGate
{
    /// <summary>Peak amplitude (0-1) that opens the gate. 0 keeps it open.</summary>
    public float Threshold { get; set; } = 0.02f;

    /// <summary>Seconds the gate stays open after the level drops below the threshold.</summary>
    public float HoldTime { get; set; } = 0.3f;

    /// <summary>Frames from just before the gate opens that are sent with it.</summary>
    public int PreRollFrames { get; set; } = 3;

    private float _sinceLoud = float.PositiveInfinity;

    /// <summary>Whether the gate is open after the last frame.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>
    /// Feed the peak of the next frame of <paramref name="frameSeconds"/> seconds. Returns whether to send it, and
    /// <paramref name="opened"/> is true when the gate just opened (send the pre-roll frames first).
    /// </summary>
    public bool Process(float peak, float frameSeconds, out bool opened)
    {
        bool wasOpen = IsOpen;
        if (Threshold <= 0 || peak >= Threshold)
            _sinceLoud = 0;
        else
            _sinceLoud += frameSeconds;
        IsOpen = _sinceLoud <= HoldTime;
        opened = IsOpen && !wasOpen;
        return IsOpen;
    }

    /// <summary>Close the gate.</summary>
    public void Reset()
    {
        _sinceLoud = float.PositiveInfinity;
        IsOpen = false;
    }
}

/// <summary>
/// The voice of one sender: converts captured samples to the codec's rate, cuts them into frames, gates and encodes
/// them, and packs the frames into packets for <see cref="NetworkVoice.Send"/>.
/// </summary>
/// <remarks>
/// A packet is: codec id (byte), sequence number of its first frame (ushort), frame count (byte), then each frame as a
/// var-uint length and its bytes. Sequence numbers count frames that were sent (not gated ones), so a jump means
/// frames were lost on the way.
/// </remarks>
public sealed class VoiceEncoder
{
    /// <summary>Most frames in one packet (100 ms at 20 ms frames).</summary>
    public const int MaxFramesPerPacket = 5;

    private readonly IVoiceCodec _codec;
    private readonly VoiceResampler _resampler;
    private readonly List<float> _resampled = new();
    private readonly float[] _frame;
    private readonly Queue<float[]> _preRoll = new();
    private readonly Queue<byte[]> _encoded = new();
    private readonly byte[] _scratch = new byte[4096];
    private ushort _sequence;
    private ushort _firstQueuedSequence;

    /// <summary>The codec id written into packets.</summary>
    public byte CodecId { get; }

    /// <summary>The noise gate.</summary>
    public VoiceGate Gate { get; } = new();

    /// <summary>Gain applied before the gate and encoder.</summary>
    public float Gain { get; set; } = 1f;

    /// <summary>Peak amplitude (0-1) of the last frame, after gain.</summary>
    public float Amplitude { get; private set; }

    /// <summary>Whether the last frame was sent (the gate was open).</summary>
    public bool IsSpeaking => Gate.IsOpen;

    /// <summary>Frames sent since creation.</summary>
    public int FramesSent { get; private set; }

    /// <summary>Create an encoder for <paramref name="codecId"/> (default <see cref="VoiceCodecs.Default"/>), fed at <paramref name="inputRate"/>.</summary>
    public VoiceEncoder(int inputRate, byte codecId = 0)
    {
        CodecId = codecId == 0 ? VoiceCodecs.Default : codecId;
        _codec = VoiceCodecs.Create(CodecId) ?? throw new ArgumentException($"Voice codec {CodecId} is not registered", nameof(codecId));
        _resampler = new VoiceResampler(inputRate, _codec.SampleRate);
        _frame = new float[_codec.FrameSamples];
    }

    /// <summary>The rate <see cref="Push"/> expects.</summary>
    public int InputRate
    {
        get => _resampler.InputRate;
        set
        {
            if (value != _resampler.InputRate)
                _resampler.SetRates(value, _codec.SampleRate);
        }
    }

    /// <summary>Feed captured mono samples at <see cref="InputRate"/>.</summary>
    public void Push(ReadOnlySpan<float> samples)
    {
        _resampler.Process(samples, _resampled);
        int frameSamples = _codec.FrameSamples;
        float frameSeconds = (float)frameSamples / _codec.SampleRate;
        int consumed = 0;
        while (_resampled.Count - consumed >= frameSamples)
        {
            float peak = 0;
            for (int i = 0; i < frameSamples; i++)
            {
                float s = Math.Clamp(_resampled[consumed + i] * Gain, -1f, 1f);
                _frame[i] = s;
                peak = MathF.Max(peak, MathF.Abs(s));
            }
            consumed += frameSamples;
            Amplitude = peak;
            if (Gate.Process(peak, frameSeconds, out bool opened))
            {
                if (opened)
                    while (_preRoll.Count > 0)
                        Encode(_preRoll.Dequeue());
                Encode(_frame);
            }
            else
            {
                _preRoll.Enqueue((float[])_frame.Clone());
                while (_preRoll.Count > Gate.PreRollFrames)
                    _preRoll.Dequeue();
            }
        }
        _resampled.RemoveRange(0, consumed);
    }

    private void Encode(float[] frame)
    {
        int length = _codec.Encode(frame, _scratch);
        if (_encoded.Count == 0)
            _firstQueuedSequence = _sequence;
        _encoded.Enqueue(_scratch.AsSpan(0, length).ToArray());
        _sequence++;
        FramesSent++;
    }

    /// <summary>Whether encoded frames are waiting for <see cref="TakePacket"/>.</summary>
    public bool HasPacket => _encoded.Count > 0;

    /// <summary>Pack up to <see cref="MaxFramesPerPacket"/> waiting frames into a packet. Returns <c>null</c> when none are waiting.</summary>
    public byte[]? TakePacket()
    {
        if (_encoded.Count == 0)
            return null;
        int count = Math.Min(_encoded.Count, MaxFramesPerPacket);
        var w = new NetWriter(16 + count * 200);
        w.WriteByte(CodecId);
        w.WriteUInt16(_firstQueuedSequence);
        w.WriteByte((byte)count);
        for (int i = 0; i < count; i++)
            w.WriteBytes(_encoded.Dequeue());
        _firstQueuedSequence = (ushort)(_firstQueuedSequence + count);
        return w.ToArray();
    }

    /// <summary>Drop queued audio and close the gate (for example when the player stops talking).</summary>
    public void Reset()
    {
        _resampled.Clear();
        _resampler.Reset();
        _preRoll.Clear();
        _encoded.Clear();
        _codec.Reset();
        Gate.Reset();
        Amplitude = 0;
    }

    /// <summary>Read the header of <paramref name="packet"/>. Returns false if it is malformed.</summary>
    public static bool TryReadHeader(ReadOnlySpan<byte> packet, out byte codecId, out ushort sequence, out int frames)
    {
        codecId = 0;
        sequence = 0;
        frames = 0;
        if (packet.Length < 4)
            return false;
        codecId = packet[0];
        sequence = BinaryPrimitives.ReadUInt16LittleEndian(packet[1..]);
        frames = packet[3];
        return frames is > 0 and <= MaxFramesPerPacket;
    }
}

/// <summary>
/// The voice of one speaker as heard here: decodes packets in sequence order, drops late and duplicate frames,
/// fills short gaps with silence, and buffers <see cref="TargetLatency"/> of audio so network jitter does not cause
/// dropouts. <see cref="Read"/> returns the audio at the playback rate.
/// </summary>
public sealed class VoiceDecoder
{
    private IVoiceCodec? _codec;
    private byte _codecId;
    private readonly Queue<float> _samples = new();
    private readonly List<float> _resampled = new();
    private readonly VoiceResampler _resampler = new(16000, 16000);
    private float[] _frame = Array.Empty<float>();
    private ushort _nextSequence;
    private bool _hasSequence;
    private bool _buffering = true;
    private double _lastPacketTime = double.NegativeInfinity;

    /// <summary>Seconds of audio buffered before playback starts (and again after the buffer runs dry).</summary>
    public float TargetLatency { get; set; } = 0.06f;

    /// <summary>Most seconds of audio kept; older audio is dropped so latency cannot grow without bound.</summary>
    public float MaxLatency { get; set; } = 0.4f;

    /// <summary>Longest gap, in frames, that is filled with silence. Longer gaps restart the stream.</summary>
    public int MaxConcealedFrames { get; set; } = 5;

    /// <summary>Peak amplitude (0-1) of the last decoded frame.</summary>
    public float Amplitude { get; private set; }

    /// <summary>Mouth movement of what <see cref="Read"/> played; when nothing is read, advance it with <see cref="VoiceLipSync.Advance(double)"/>.</summary>
    public VoiceLipSync LipSync { get; } = new();

    /// <summary>Frames decoded.</summary>
    public int FramesDecoded { get; private set; }

    /// <summary>Frames that were missing and replaced by silence.</summary>
    public int FramesConcealed { get; private set; }

    /// <summary>Frames that arrived late or twice and were dropped.</summary>
    public int FramesDropped { get; private set; }

    /// <summary>Sample rate of the decoded audio before <see cref="Read"/> converts it, or 0 before the first packet.</summary>
    public int SampleRate => _codec?.SampleRate ?? 0;

    /// <summary>Samples waiting, at <see cref="SampleRate"/>.</summary>
    public int BufferedSamples => _samples.Count;

    /// <summary>Raised with each decoded frame (at <see cref="SampleRate"/>), for meters and tests.</summary>
    public event Action<float[]>? FrameDecoded;

    /// <summary>Whether this speaker has been silent for over a second at <paramref name="now"/> (seconds).</summary>
    public bool IsIdle(double now) => now - _lastPacketTime > 1.0;

    /// <summary>Whether a packet arrived in the last 0.25 s before <paramref name="now"/>.</summary>
    public bool IsSpeaking(double now) => now - _lastPacketTime < 0.25;

    /// <summary>Decode <paramref name="packet"/>, received at <paramref name="now"/> (seconds). Returns false if it was malformed or used an unknown codec.</summary>
    public bool Receive(ReadOnlySpan<byte> packet, double now)
    {
        if (!VoiceEncoder.TryReadHeader(packet, out byte codecId, out ushort sequence, out int frames))
            return false;
        if (_codec == null || codecId != _codecId)
        {
            var codec = VoiceCodecs.Create(codecId);
            if (codec == null)
                return false;
            _codec = codec;
            _codecId = codecId;
            _frame = new float[codec.FrameSamples];
            _samples.Clear();
            _hasSequence = false;
        }
        var r = new NetReader(packet.ToArray(), 4, packet.Length - 4);
        try
        {
            for (int i = 0; i < frames; i++)
            {
                var data = r.ReadBytesSpan();
                ushort frameSequence = (ushort)(sequence + i);
                if (_hasSequence)
                {
                    short ahead = (short)(frameSequence - _nextSequence);
                    if (ahead < 0)
                    {
                        FramesDropped++;
                        continue;
                    }
                    if (ahead > 0 && ahead <= MaxConcealedFrames)
                    {
                        for (int k = 0; k < ahead * _codec.FrameSamples; k++)
                            _samples.Enqueue(0f);
                        FramesConcealed += ahead;
                    }
                }
                int decoded = _codec.Decode(data, _frame);
                _nextSequence = (ushort)(frameSequence + 1);
                _hasSequence = true;
                if (decoded == 0)
                    continue;
                float peak = 0;
                for (int k = 0; k < decoded; k++)
                {
                    _samples.Enqueue(_frame[k]);
                    peak = MathF.Max(peak, MathF.Abs(_frame[k]));
                }
                Amplitude = peak;
                FramesDecoded++;
                FrameDecoded?.Invoke(decoded == _frame.Length ? (float[])_frame.Clone() : _frame[..decoded]);
            }
        }
        catch (NetReadException)
        {
            return false;
        }
        int max = (int)(MaxLatency * _codec.SampleRate);
        while (_samples.Count > max)
            _samples.Dequeue();
        _lastPacketTime = now;
        return true;
    }

    /// <summary>
    /// Fill <paramref name="output"/> with audio at <paramref name="outputRate"/>. Returns the samples written; the
    /// rest of <paramref name="output"/> is left untouched (silence while buffering or when nothing was received).
    /// </summary>
    public int Read(Span<float> output, int outputRate)
    {
        if (_codec == null)
            return 0;
        if (_resampler.InputRate != _codec.SampleRate || _resampler.OutputRate != outputRate)
            _resampler.SetRates(_codec.SampleRate, outputRate);
        if (_buffering)
        {
            if (_samples.Count < TargetLatency * _codec.SampleRate)
                return 0;
            _buffering = false;
        }
        int written = 0;
        Span<float> chunk = stackalloc float[64];
        while (written < output.Length)
        {
            if (_resampled.Count == 0)
            {
                if (_samples.Count == 0)
                {
                    _buffering = true;
                    break;
                }
                int n = Math.Min(chunk.Length, _samples.Count);
                for (int i = 0; i < n; i++)
                    chunk[i] = _samples.Dequeue();
                _resampler.Process(chunk[..n], _resampled);
                continue;
            }
            int take = Math.Min(_resampled.Count, output.Length - written);
            for (int i = 0; i < take; i++)
                output[written + i] = _resampled[i];
            _resampled.RemoveRange(0, take);
            written += take;
        }
        LipSync.Advance(output[..written], outputRate);
        return written;
    }

    /// <summary>Drop everything buffered and restart the stream.</summary>
    public void Reset()
    {
        _samples.Clear();
        _resampled.Clear();
        _resampler.Reset();
        _hasSequence = false;
        _buffering = true;
        Amplitude = 0;
    }
}
