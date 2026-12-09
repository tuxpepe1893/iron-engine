// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Networking/DeltaSnapshots/SnapshotWire.cs (WritePosition/ReadPosition,
//   WriteRotation/ReadRotation, WriteHalfVector3/ReadHalfVector3), at d8a8c6ce
// Adapted to Iron Engine: the codecs take plain floats so they work for Godot and System.Numerics vectors alike. The
// position step is 1/1024 unit instead of 1/32: s&box units are inches (1/32 of one is 0.8 mm), Godot units are metres
// (1/1024 of one is 1 mm), so both keep millimetre precision. A varint axis is still at most 3 bytes, which now covers
// +-1024 units; further out a position goes as three floats.

using System.Numerics;

namespace Iron.Networking;

/// <summary>
/// Compact encodings for values that others only need to roughly know: transform positions and rotations, and
/// velocities. Each encoding is self-describing by size, so a value must be read from a reader that holds exactly
/// the bytes written for it (a synchronized member's value always is).
/// </summary>
public static class NetQuantize
{
    /// <summary>Steps per unit of a quantized position.</summary>
    public const float PositionScale = 1024f;

    /// <summary>The largest number of steps a quantized axis may take; positions beyond go as floats.</summary>
    public const float MaxPositionSteps = (1 << 20) - 1;

    /// <summary>The byte size of a position that went as floats. Quantized positions are 3 to 9 bytes.</summary>
    public const int FloatPositionSize = 12;

    /// <summary>The byte size of a quantized rotation.</summary>
    public const int RotationSize = 6;

    /// <summary>The byte size of a rotation that went as floats.</summary>
    public const int FloatRotationSize = 16;

    /// <summary>The byte size of a vector of half floats.</summary>
    public const int HalfVectorSize = 6;

    private const int RotationBits = 15;
    private const int RotationMask = (1 << RotationBits) - 1;

    // Even, so 0 is a step: identity comes out exact.
    private const int RotationSteps = RotationMask - 1;
    private const float RotationRange = 0.70710678f;

    /// <summary>
    /// Write a position in steps of 1/<see cref="PositionScale"/> unit, each axis a zig-zag varint. A position
    /// further than <see cref="MaxPositionSteps"/> steps out on any axis, or not finite, goes as three floats.
    /// </summary>
    public static void WritePosition(NetWriter writer, float x, float y, float z)
    {
        float sx = x * PositionScale, sy = y * PositionScale, sz = z * PositionScale;
        // The negated form is also true for NaN.
        if (!(MathF.Abs(sx) <= MaxPositionSteps && MathF.Abs(sy) <= MaxPositionSteps && MathF.Abs(sz) <= MaxPositionSteps))
        {
            writer.WriteSingle(x);
            writer.WriteSingle(y);
            writer.WriteSingle(z);
            return;
        }
        writer.WriteVarInt((int)MathF.Round(sx));
        writer.WriteVarInt((int)MathF.Round(sy));
        writer.WriteVarInt((int)MathF.Round(sz));
    }

    /// <summary>Write a position (see <see cref="WritePosition(NetWriter, float, float, float)"/>).</summary>
    public static void WritePosition(NetWriter writer, Vector3 value) => WritePosition(writer, value.X, value.Y, value.Z);

    /// <summary>Read a position written by <see cref="WritePosition(NetWriter, float, float, float)"/>.</summary>
    public static void ReadPosition(NetReader reader, out float x, out float y, out float z)
    {
        if (reader.Remaining == FloatPositionSize)
        {
            x = reader.ReadSingle();
            y = reader.ReadSingle();
            z = reader.ReadSingle();
            return;
        }
        x = reader.ReadVarInt() / PositionScale;
        y = reader.ReadVarInt() / PositionScale;
        z = reader.ReadVarInt() / PositionScale;
    }

    /// <summary>Read a position written by <see cref="WritePosition(NetWriter, Vector3)"/>.</summary>
    public static Vector3 ReadPosition(NetReader reader)
    {
        ReadPosition(reader, out float x, out float y, out float z);
        return new Vector3(x, y, z);
    }

    /// <summary>
    /// Write a rotation as the three smallest components of its quaternion, 15 bits each, and which one was left out:
    /// 6 bytes, off by at most about 0.01 degrees. A rotation that is not finite or has no length goes as four floats.
    /// </summary>
    public static void WriteRotation(NetWriter writer, float x, float y, float z, float w)
    {
        Span<float> c = stackalloc float[4] { x, y, z, w };
        float length = MathF.Sqrt(x * x + y * y + z * z + w * w);
        if (!float.IsFinite(length) || length < 1e-6f)
        {
            for (int i = 0; i < 4; i++)
                writer.WriteSingle(c[i]);
            return;
        }
        for (int i = 0; i < 4; i++)
            c[i] /= length;

        int largest = 0;
        for (int i = 1; i < 4; i++)
            if (MathF.Abs(c[i]) > MathF.Abs(c[largest]))
                largest = i;

        // q and -q are the same rotation, the one left out is always positive.
        float sign = c[largest] < 0 ? -1f : 1f;
        ulong bits = (ulong)largest;
        int shift = 2;
        for (int i = 0; i < 4; i++)
        {
            if (i == largest)
                continue;
            float normalized = Math.Clamp(c[i] * sign / RotationRange, -1f, 1f);
            bits |= (ulong)MathF.Round((normalized * 0.5f + 0.5f) * RotationSteps) << shift;
            shift += RotationBits;
        }
        for (int i = 0; i < RotationSize; i++)
            writer.WriteByte((byte)(bits >> (i * 8)));
    }

    /// <summary>Write a rotation (see <see cref="WriteRotation(NetWriter, float, float, float, float)"/>).</summary>
    public static void WriteRotation(NetWriter writer, Quaternion value) => WriteRotation(writer, value.X, value.Y, value.Z, value.W);

    /// <summary>Read a rotation written by <see cref="WriteRotation(NetWriter, float, float, float, float)"/>.</summary>
    public static void ReadRotation(NetReader reader, out float x, out float y, out float z, out float w)
    {
        if (reader.Remaining == FloatRotationSize)
        {
            x = reader.ReadSingle();
            y = reader.ReadSingle();
            z = reader.ReadSingle();
            w = reader.ReadSingle();
            return;
        }
        ulong bits = 0;
        for (int i = 0; i < RotationSize; i++)
            bits |= (ulong)reader.ReadByte() << (i * 8);

        int largest = (int)(bits & 3);
        int shift = 2;
        float sum = 0f;
        Span<float> c = stackalloc float[4];
        for (int i = 0; i < 4; i++)
        {
            if (i == largest)
                continue;
            int step = Math.Min((int)(bits >> shift) & RotationMask, RotationSteps);
            c[i] = (step / (float)RotationSteps * 2f - 1f) * RotationRange;
            sum += c[i] * c[i];
            shift += RotationBits;
        }
        c[largest] = MathF.Sqrt(MathF.Max(0f, 1f - sum));
        x = c[0];
        y = c[1];
        z = c[2];
        w = c[3];
    }

    /// <summary>Read a rotation written by <see cref="WriteRotation(NetWriter, Quaternion)"/>.</summary>
    public static Quaternion ReadRotation(NetReader reader)
    {
        ReadRotation(reader, out float x, out float y, out float z, out float w);
        return new Quaternion(x, y, z, w);
    }

    /// <summary>
    /// Write three half floats, for vectors others only look at or start from when they take over (velocities): three
    /// significant digits. Too big for a half float (beyond 65504), or not finite, goes as three floats.
    /// </summary>
    public static void WriteHalfVector(NetWriter writer, float x, float y, float z)
    {
        const float max = 65504f;
        if (!(MathF.Abs(x) <= max && MathF.Abs(y) <= max && MathF.Abs(z) <= max))
        {
            writer.WriteSingle(x);
            writer.WriteSingle(y);
            writer.WriteSingle(z);
            return;
        }
        writer.WriteUInt16(BitConverter.HalfToUInt16Bits((Half)x));
        writer.WriteUInt16(BitConverter.HalfToUInt16Bits((Half)y));
        writer.WriteUInt16(BitConverter.HalfToUInt16Bits((Half)z));
    }

    /// <summary>Write a half-float vector (see <see cref="WriteHalfVector(NetWriter, float, float, float)"/>).</summary>
    public static void WriteHalfVector(NetWriter writer, Vector3 value) => WriteHalfVector(writer, value.X, value.Y, value.Z);

    /// <summary>Read a vector written by <see cref="WriteHalfVector(NetWriter, float, float, float)"/>.</summary>
    public static void ReadHalfVector(NetReader reader, out float x, out float y, out float z)
    {
        if (reader.Remaining >= 12)
        {
            x = reader.ReadSingle();
            y = reader.ReadSingle();
            z = reader.ReadSingle();
            return;
        }
        x = (float)BitConverter.UInt16BitsToHalf(reader.ReadUInt16());
        y = (float)BitConverter.UInt16BitsToHalf(reader.ReadUInt16());
        z = (float)BitConverter.UInt16BitsToHalf(reader.ReadUInt16());
    }

    /// <summary>Read a vector written by <see cref="WriteHalfVector(NetWriter, Vector3)"/>.</summary>
    public static Vector3 ReadHalfVector(NetReader reader)
    {
        ReadHalfVector(reader, out float x, out float y, out float z);
        return new Vector3(x, y, z);
    }
}
