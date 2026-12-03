using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

namespace Iron.Networking;

/// <summary>
/// Growable little-endian byte writer used for every network message, synchronized value and RPC argument
/// (the Iron counterpart of s&amp;box's <c>ByteStream</c>).
/// </summary>
public sealed class NetWriter
{
    private byte[] _buffer;
    private int _length;

    [ThreadStatic] private static Stack<NetWriter>? _pool;

    /// <summary>Create a writer with the given initial capacity.</summary>
    public NetWriter(int capacity = 64)
    {
        _buffer = new byte[Math.Max(16, capacity)];
    }

    /// <summary>Number of bytes written so far.</summary>
    public int Length => _length;

    /// <summary>The written bytes.</summary>
    public ReadOnlySpan<byte> Span => _buffer.AsSpan(0, _length);

    /// <summary>The written bytes as a new array.</summary>
    public byte[] ToArray() => Span.ToArray();

    /// <summary>Discard everything written so far.</summary>
    public void Reset() => _length = 0;

    /// <summary>Rent a cleared writer from a per-thread pool. Return it with <see cref="Return"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static NetWriter Rent()
    {
        _pool ??= new Stack<NetWriter>();
        if (_pool.TryPop(out var writer))
        {
            writer.Reset();
            return writer;
        }
        return new NetWriter(256);
    }

    /// <summary>Return a writer obtained from <see cref="Rent"/>.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Return(NetWriter writer)
    {
        _pool ??= new Stack<NetWriter>();
        if (_pool.Count < 32 && writer._buffer.Length <= 1 << 20)
            _pool.Push(writer);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Span<byte> Grow(int count)
    {
        if (_length + count > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
        var span = _buffer.AsSpan(_length, count);
        _length += count;
        return span;
    }

    /// <summary>Write a value with the serializer registered for <typeparamref name="T"/>.</summary>
    public void Write<T>(T value) => NetSerializer<T>.Write(this, value);

    /// <summary>Write one byte.</summary>
    public void WriteByte(byte value) => Grow(1)[0] = value;

    /// <summary>Write a boolean as one byte.</summary>
    public void WriteBool(bool value) => Grow(1)[0] = value ? (byte)1 : (byte)0;

    /// <summary>Write a 16-bit signed integer.</summary>
    public void WriteInt16(short value) => BinaryPrimitives.WriteInt16LittleEndian(Grow(2), value);

    /// <summary>Write a 16-bit unsigned integer.</summary>
    public void WriteUInt16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Grow(2), value);

    /// <summary>Write a 32-bit signed integer.</summary>
    public void WriteInt32(int value) => BinaryPrimitives.WriteInt32LittleEndian(Grow(4), value);

    /// <summary>Write a 32-bit unsigned integer.</summary>
    public void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Grow(4), value);

    /// <summary>Write a 64-bit signed integer.</summary>
    public void WriteInt64(long value) => BinaryPrimitives.WriteInt64LittleEndian(Grow(8), value);

    /// <summary>Write a 64-bit unsigned integer.</summary>
    public void WriteUInt64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Grow(8), value);

    /// <summary>Write a 32-bit float.</summary>
    public void WriteSingle(float value) => BinaryPrimitives.WriteSingleLittleEndian(Grow(4), value);

    /// <summary>Write a 64-bit float.</summary>
    public void WriteDouble(double value) => BinaryPrimitives.WriteDoubleLittleEndian(Grow(8), value);

    /// <summary>Write an unsigned LEB128 variable-length integer.</summary>
    public void WriteVarUInt(uint value)
    {
        while (value >= 0x80)
        {
            WriteByte((byte)(value | 0x80));
            value >>= 7;
        }
        WriteByte((byte)value);
    }

    /// <summary>Write a zig-zag encoded variable-length signed integer.</summary>
    public void WriteVarInt(int value) => WriteVarUInt((uint)((value << 1) ^ (value >> 31)));

    /// <summary>Write a <see cref="Guid"/> as 16 bytes.</summary>
    public void WriteGuid(Guid value)
    {
        if (!value.TryWriteBytes(Grow(16)))
            throw new InvalidOperationException("Guid did not fit");
    }

    /// <summary>Write a UTF-8 string with a length prefix. <c>null</c> is distinct from empty.</summary>
    public void WriteString(string? value)
    {
        if (value == null)
        {
            WriteVarUInt(0);
            return;
        }
        int count = Encoding.UTF8.GetByteCount(value);
        WriteVarUInt((uint)count + 1);
        Encoding.UTF8.GetBytes(value, Grow(count));
    }

    /// <summary>Write a length-prefixed byte block. <c>null</c> is distinct from empty.</summary>
    public void WriteBytes(ReadOnlySpan<byte> value)
    {
        WriteVarUInt((uint)value.Length + 1);
        value.CopyTo(Grow(value.Length));
    }

    /// <summary>Write a null length-prefixed byte block.</summary>
    public void WriteNullBytes() => WriteVarUInt(0);

    /// <summary>Write raw bytes with no length prefix.</summary>
    public void WriteRaw(ReadOnlySpan<byte> value) => value.CopyTo(Grow(value.Length));
}
