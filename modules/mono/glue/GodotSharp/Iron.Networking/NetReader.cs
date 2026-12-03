using System.Buffers.Binary;
using System.Text;

namespace Iron.Networking;

/// <summary>
/// Little-endian reader over a received message, the counterpart of <see cref="NetWriter"/>. Reading past the end
/// throws <see cref="NetReadException"/> so malformed packets never corrupt state.
/// </summary>
public sealed class NetReader
{
    private readonly byte[] _data;
    private readonly int _end;
    private int _position;

    /// <summary>Read <paramref name="count"/> bytes of <paramref name="data"/> starting at <paramref name="offset"/>.</summary>
    public NetReader(byte[] data, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (offset < 0 || count < 0 || offset + count > data.Length)
            throw new ArgumentOutOfRangeException(nameof(count));
        _data = data;
        _position = offset;
        _end = offset + count;
    }

    /// <summary>Read all of <paramref name="data"/>.</summary>
    public NetReader(byte[] data) : this(data, 0, data?.Length ?? 0) { }

    /// <summary>Bytes left to read.</summary>
    public int Remaining => _end - _position;

    /// <summary>Current read offset into the underlying array.</summary>
    public int Position => _position;

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _position + count > _end)
            throw new NetReadException("read past the end of a network message");
        var span = _data.AsSpan(_position, count);
        _position += count;
        return span;
    }

    /// <summary>Read a value with the serializer registered for <typeparamref name="T"/>.</summary>
    public T Read<T>() => NetSerializer<T>.Read(this);

    /// <summary>Read one byte.</summary>
    public byte ReadByte() => Take(1)[0];

    /// <summary>Read a boolean.</summary>
    public bool ReadBool() => Take(1)[0] != 0;

    /// <summary>Read a 16-bit signed integer.</summary>
    public short ReadInt16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));

    /// <summary>Read a 16-bit unsigned integer.</summary>
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    /// <summary>Read a 32-bit signed integer.</summary>
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

    /// <summary>Read a 32-bit unsigned integer.</summary>
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    /// <summary>Read a 64-bit signed integer.</summary>
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

    /// <summary>Read a 64-bit unsigned integer.</summary>
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    /// <summary>Read a 32-bit float.</summary>
    public float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));

    /// <summary>Read a 64-bit float.</summary>
    public double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));

    /// <summary>Read an unsigned LEB128 variable-length integer.</summary>
    public uint ReadVarUInt()
    {
        uint result = 0;
        for (int shift = 0; shift < 35; shift += 7)
        {
            byte b = ReadByte();
            result |= (uint)(b & 0x7f) << shift;
            if ((b & 0x80) == 0)
                return result;
        }
        throw new NetReadException("malformed varint");
    }

    /// <summary>Read a zig-zag encoded variable-length signed integer.</summary>
    public int ReadVarInt()
    {
        uint value = ReadVarUInt();
        return (int)(value >> 1) ^ -(int)(value & 1);
    }

    /// <summary>Read a <see cref="Guid"/>.</summary>
    public Guid ReadGuid() => new(Take(16));

    /// <summary>Read a length-prefixed UTF-8 string.</summary>
    public string? ReadString()
    {
        uint prefix = ReadVarUInt();
        if (prefix == 0)
            return null;
        int count = CheckedLength(prefix, "string");
        return Encoding.UTF8.GetString(Take(count));
    }

    /// <summary>Read a length-prefixed byte block.</summary>
    public byte[]? ReadBytes()
    {
        uint prefix = ReadVarUInt();
        if (prefix == 0)
            return null;
        int count = CheckedLength(prefix, "byte block");
        return Take(count).ToArray();
    }

    /// <summary>Read a length-prefixed byte block without copying.</summary>
    public ReadOnlySpan<byte> ReadBytesSpan()
    {
        uint prefix = ReadVarUInt();
        if (prefix == 0)
            return default;
        int count = CheckedLength(prefix, "byte block");
        return Take(count);
    }

    // A length prefix is attacker-controlled: compare it unsigned so a huge value is malformed input, not an overflow.
    private int CheckedLength(uint prefix, string what)
    {
        uint count = prefix - 1; // callers return on prefix == 0
        if (count > (uint)Remaining)
            throw new NetReadException(what + " longer than the message");
        return (int)count;
    }

    /// <summary>The bytes between <paramref name="start"/> (a previous <see cref="Position"/>) and the current position.</summary>
    internal ReadOnlySpan<byte> ConsumedSince(int start) => _data.AsSpan(start, _position - start);

    /// <summary>Read <paramref name="count"/> raw bytes.</summary>
    public ReadOnlySpan<byte> ReadRaw(int count) => Take(count);
}

/// <summary>
/// Thrown when a network message is truncated or malformed.
/// </summary>
public sealed class NetReadException : Exception
{
    /// <summary>Create the exception.</summary>
    public NetReadException(string message) : base(message) { }
}
