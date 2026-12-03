using System.Text;

namespace Iron.Networking;

/// <summary>
/// Deterministic little-endian delta codec for replicated members. Layout: varint member count, then per
/// member: varint name length, UTF-8 name, one type tag byte, payload (varint/LE scalars, varint length +
/// UTF-8 for strings; null strings encode as length -1). Decoding an unknown member name or type tag throws:
/// peers must agree on the schema fingerprint first.
/// </summary>
public static class SyncCodec
{
    private const byte TagBool = 1;
    private const byte TagByte = 2;
    private const byte TagShort = 3;
    private const byte TagInt = 4;
    private const byte TagLong = 5;
    private const byte TagFloat = 6;
    private const byte TagDouble = 7;
    private const byte TagString = 8;

    /// <summary>Encode members to the wire layout.</summary>
    public static byte[] Encode(IReadOnlyList<(string Name, Type MemberType, object? Value)> members)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        WriteVarInt(writer, members.Count);
        foreach (var (name, type, value) in members)
        {
            var bytes = Encoding.UTF8.GetBytes(name);
            WriteVarInt(writer, bytes.Length);
            writer.Write(bytes);
            writer.Write(TagFor(type));
            WriteValue(writer, type, value);
        }
        return stream.ToArray();
    }

    /// <summary>Decode members using the receiver's schema (member name to type).</summary>
    public static List<(string Name, object? Value)> Decode(byte[] payload, IReadOnlyDictionary<string, Type> schema)
    {
        using var stream = new MemoryStream(payload, writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
        int count = ReadVarInt(reader);
        if (count < 0 || count > 4096) throw new InvalidOperationException("replicated delta member count out of range");
        var result = new List<(string, object?)>(count);
        for (int i = 0; i < count; i++)
        {
            int nameLength = ReadVarInt(reader);
            if (nameLength < 0 || nameLength > 256) throw new InvalidOperationException("replicated member name length out of range");
            string name = Encoding.UTF8.GetString(reader.ReadBytes(nameLength));
            if (!schema.TryGetValue(name, out var type)) throw new InvalidOperationException($"replicated member '{name}' is not in the schema");
            byte tag = reader.ReadByte();
            if (tag != TagFor(type)) throw new InvalidOperationException($"replicated member '{name}' type tag mismatch");
            result.Add((name, ReadValue(reader, type)));
        }
        if (stream.Position != stream.Length) throw new InvalidOperationException("trailing bytes in replicated delta");
        return result;
    }

    private static byte TagFor(Type type)
    {
        if (type == typeof(bool)) return TagBool;
        if (type == typeof(byte)) return TagByte;
        if (type == typeof(short)) return TagShort;
        if (type == typeof(int)) return TagInt;
        if (type == typeof(long)) return TagLong;
        if (type == typeof(float)) return TagFloat;
        if (type == typeof(double)) return TagDouble;
        if (type == typeof(string)) return TagString;
        throw new InvalidOperationException($"unsupported replicated type {type}");
    }

    private static void WriteValue(BinaryWriter writer, Type type, object? value)
    {
        if (type == typeof(bool)) { writer.Write((bool)(value ?? false)); return; }
        if (type == typeof(byte)) { writer.Write((byte)(value ?? (byte)0)); return; }
        if (type == typeof(short)) { writer.Write((short)(value ?? (short)0)); return; }
        if (type == typeof(int)) { writer.Write((int)(value ?? 0)); return; }
        if (type == typeof(long)) { writer.Write((long)(value ?? 0L)); return; }
        if (type == typeof(float)) { writer.Write((float)(value ?? 0f)); return; }
        if (type == typeof(double)) { writer.Write((double)(value ?? 0d)); return; }
        if (type == typeof(string))
        {
            if (value == null) { WriteVarInt(writer, -1); return; }
            var bytes = Encoding.UTF8.GetBytes((string)value);
            WriteVarInt(writer, bytes.Length);
            writer.Write(bytes);
            return;
        }
        throw new InvalidOperationException($"unsupported replicated type {type}");
    }

    private static object? ReadValue(BinaryReader reader, Type type)
    {
        if (type == typeof(bool)) return reader.ReadBoolean();
        if (type == typeof(byte)) return reader.ReadByte();
        if (type == typeof(short)) return reader.ReadInt16();
        if (type == typeof(long)) return reader.ReadInt64();
        if (type == typeof(int)) return reader.ReadInt32();
        if (type == typeof(float)) return reader.ReadSingle();
        if (type == typeof(double)) return reader.ReadDouble();
        if (type == typeof(string))
        {
            int length = ReadVarInt(reader);
            if (length == -1) return null;
            if (length < 0 || length > 65536) throw new InvalidOperationException("replicated string length out of range");
            return Encoding.UTF8.GetString(reader.ReadBytes(length));
        }
        throw new InvalidOperationException($"unsupported replicated type {type}");
    }

    private static void WriteVarInt(BinaryWriter writer, int value)
    {
        uint zigzag = (uint)((value << 1) ^ (value >> 31));
        while (zigzag >= 0x80) { writer.Write((byte)(zigzag | 0x80)); zigzag >>= 7; }
        writer.Write((byte)zigzag);
    }

    private static int ReadVarInt(BinaryReader reader)
    {
        uint result = 0;
        int shift = 0;
        while (true)
        {
            byte b = reader.ReadByte();
            result |= (uint)(b & 0x7f) << shift;
            if ((b & 0x80) == 0) break;
            shift += 7;
            if (shift > 35) throw new InvalidOperationException("malformed varint in replicated delta");
        }
        return (int)(result >> 1) ^ -(int)(result & 1);
    }
}
