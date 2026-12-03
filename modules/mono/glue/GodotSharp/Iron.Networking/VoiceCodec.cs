// Voice codecs for Iron voice chat.
//
// s&box encodes voice with Opus (engine/Sandbox.Engine/Utility/VoiceManager.cs). Iron Engine ships no Opus library
// (thirdparty/ has only libogg and libvorbis, and Vorbis is a file codec with no low-latency packet mode), so the
// built-in codec is IMA ADPCM: 4 bits per sample, every frame self-contained (it carries its own predictor state, so
// a lost packet never corrupts the frames after it), no allocations after warm-up and no native code. At the 16 kHz
// voice rate it costs about 66 kbit/s, which is fine for LAN and typical game servers. Games that need lower
// bandwidth register an Opus codec (for example a managed port such as Concentus) with VoiceCodecs.Register and set
// VoiceCodecs.Default to its id.

using System.Buffers.Binary;

namespace Iron.Networking;

/// <summary>
/// Encodes and decodes fixed-size mono voice frames. An instance holds the state of one stream: a sender uses one to
/// encode, and receivers use one per speaker to decode. Register implementations with <see cref="VoiceCodecs"/>.
/// </summary>
public interface IVoiceCodec
{
    /// <summary>Sample rate of the frames, in Hz.</summary>
    public int SampleRate { get; }

    /// <summary>Samples in one frame (for example 320 for 20 ms at 16 kHz).</summary>
    public int FrameSamples { get; }

    /// <summary>Encode one frame of <see cref="FrameSamples"/> samples in [-1, 1] into <paramref name="output"/>. Returns the bytes written.</summary>
    public int Encode(ReadOnlySpan<float> frame, Span<byte> output);

    /// <summary>Decode one encoded frame into <paramref name="output"/> (at least <see cref="FrameSamples"/> long). Returns the samples written, or 0 if the frame is invalid.</summary>
    public int Decode(ReadOnlySpan<byte> frame, Span<float> output);

    /// <summary>Forget the stream state, for example after a gap in the stream.</summary>
    public void Reset();
}

/// <summary>
/// The voice codecs a session can use, by id. Each packet names its codec, so receivers can decode any registered
/// codec whatever the sender chose.
/// </summary>
public static class VoiceCodecs
{
    /// <summary>Id of <see cref="ImaAdpcmVoiceCodec"/>, the default codec.</summary>
    public const byte ImaAdpcm = 1;

    /// <summary>Id of <see cref="Pcm16VoiceCodec"/>, uncompressed 16-bit audio.</summary>
    public const byte Pcm16 = 2;

    private static readonly Dictionary<byte, Func<IVoiceCodec>> Factories = new()
    {
        [ImaAdpcm] = () => new ImaAdpcmVoiceCodec(),
        [Pcm16] = () => new Pcm16VoiceCodec(),
    };

    private static byte _default = ImaAdpcm;

    /// <summary>The codec new voice streams encode with. Must be registered.</summary>
    public static byte Default
    {
        get => _default;
        set
        {
            if (!Factories.ContainsKey(value))
                throw new ArgumentException($"Voice codec {value} is not registered", nameof(value));
            _default = value;
        }
    }

    /// <summary>Register (or replace) the codec with <paramref name="id"/>. Ids 1-31 are reserved for Iron.</summary>
    public static void Register(byte id, Func<IVoiceCodec> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (id == 0)
            throw new ArgumentException("Voice codec id 0 is invalid", nameof(id));
        Factories[id] = factory;
    }

    /// <summary>Whether a codec with <paramref name="id"/> is registered.</summary>
    public static bool IsRegistered(byte id) => Factories.ContainsKey(id);

    /// <summary>A new instance of the codec with <paramref name="id"/>, or <c>null</c>.</summary>
    public static IVoiceCodec? Create(byte id) => Factories.TryGetValue(id, out var factory) ? factory() : null;
}

/// <summary>
/// IMA ADPCM at 16 kHz with 20 ms frames: a 4-byte header (first sample and step index) and 4 bits per remaining
/// sample, 164 bytes per frame. Each frame decodes on its own, so losing packets does not affect later ones.
/// </summary>
public sealed class ImaAdpcmVoiceCodec : IVoiceCodec
{
    private static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };

    private static readonly int[] StepTable =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107,
        118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963,
        1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894,
        6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794,
        32767,
    };

    private const int HeaderBytes = 4;

    // The encoder carries its step index from frame to frame so it adapts smoothly; the header records it.
    private int _encoderIndex;

    /// <inheritdoc/>
    public int SampleRate => 16000;

    /// <inheritdoc/>
    public int FrameSamples => 320;

    /// <summary>Encoded size of one frame, in bytes.</summary>
    public int FrameBytes => HeaderBytes + FrameSamples / 2;

    private static short ToPcm(float sample) => (short)Math.Clamp((int)MathF.Round(sample * 32767f), -32768, 32767);

    /// <inheritdoc/>
    public int Encode(ReadOnlySpan<float> frame, Span<byte> output)
    {
        if (frame.Length < FrameSamples || output.Length < FrameBytes)
            throw new ArgumentException("Frame or output buffer too small");
        int predictor = ToPcm(frame[0]);
        int index = _encoderIndex;
        BinaryPrimitives.WriteInt16LittleEndian(output, (short)predictor);
        output[2] = (byte)index;
        output[3] = 0;
        int outPos = HeaderBytes;
        for (int i = 1; i < FrameSamples; i += 2)
        {
            int low = EncodeSample(ToPcm(frame[i]), ref predictor, ref index);
            int high = i + 1 < FrameSamples ? EncodeSample(ToPcm(frame[i + 1]), ref predictor, ref index) : 0;
            output[outPos++] = (byte)(low | (high << 4));
        }
        _encoderIndex = index;
        return outPos;
    }

    private static int EncodeSample(int sample, ref int predictor, ref int index)
    {
        int step = StepTable[index];
        int diff = sample - predictor;
        int nibble = 0;
        if (diff < 0)
        {
            nibble = 8;
            diff = -diff;
        }
        int delta = step >> 3;
        if (diff >= step)
        {
            nibble |= 4;
            diff -= step;
            delta += step;
        }
        step >>= 1;
        if (diff >= step)
        {
            nibble |= 2;
            diff -= step;
            delta += step;
        }
        step >>= 1;
        if (diff >= step)
        {
            nibble |= 1;
            delta += step;
        }
        predictor = Math.Clamp((nibble & 8) != 0 ? predictor - delta : predictor + delta, -32768, 32767);
        index = Math.Clamp(index + IndexTable[nibble], 0, StepTable.Length - 1);
        return nibble;
    }

    private static int DecodeSample(int nibble, ref int predictor, ref int index)
    {
        int step = StepTable[index];
        int delta = step >> 3;
        if ((nibble & 4) != 0) delta += step;
        if ((nibble & 2) != 0) delta += step >> 1;
        if ((nibble & 1) != 0) delta += step >> 2;
        predictor = Math.Clamp((nibble & 8) != 0 ? predictor - delta : predictor + delta, -32768, 32767);
        index = Math.Clamp(index + IndexTable[nibble], 0, StepTable.Length - 1);
        return predictor;
    }

    /// <inheritdoc/>
    public int Decode(ReadOnlySpan<byte> frame, Span<float> output)
    {
        if (frame.Length != FrameBytes || output.Length < FrameSamples || frame[2] >= StepTable.Length)
            return 0;
        int predictor = BinaryPrimitives.ReadInt16LittleEndian(frame);
        int index = frame[2];
        output[0] = predictor / 32768f;
        int pos = 1;
        for (int i = HeaderBytes; i < frame.Length; i++)
        {
            output[pos++] = DecodeSample(frame[i] & 0xF, ref predictor, ref index) / 32768f;
            if (pos < FrameSamples)
                output[pos++] = DecodeSample(frame[i] >> 4, ref predictor, ref index) / 32768f;
        }
        return FrameSamples;
    }

    /// <inheritdoc/>
    public void Reset() => _encoderIndex = 0;
}

/// <summary>Uncompressed 16-bit voice at 16 kHz with 20 ms frames (640 bytes per frame). Lossless; for LAN or debugging.</summary>
public sealed class Pcm16VoiceCodec : IVoiceCodec
{
    /// <inheritdoc/>
    public int SampleRate => 16000;

    /// <inheritdoc/>
    public int FrameSamples => 320;

    /// <inheritdoc/>
    public int Encode(ReadOnlySpan<float> frame, Span<byte> output)
    {
        if (frame.Length < FrameSamples || output.Length < FrameSamples * 2)
            throw new ArgumentException("Frame or output buffer too small");
        for (int i = 0; i < FrameSamples; i++)
            BinaryPrimitives.WriteInt16LittleEndian(output[(i * 2)..], (short)Math.Clamp((int)MathF.Round(frame[i] * 32767f), -32768, 32767));
        return FrameSamples * 2;
    }

    /// <inheritdoc/>
    public int Decode(ReadOnlySpan<byte> frame, Span<float> output)
    {
        if (frame.Length != FrameSamples * 2 || output.Length < FrameSamples)
            return 0;
        for (int i = 0; i < FrameSamples; i++)
            output[i] = BinaryPrimitives.ReadInt16LittleEndian(frame[(i * 2)..]) / 32768f;
        return FrameSamples;
    }

    /// <inheritdoc/>
    public void Reset()
    {
    }
}
