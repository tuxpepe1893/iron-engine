using System.Numerics;
using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Wire format of the quantized, varint and flagged encodings, RPC delivery defaults, and the host-facing size and sender checks.</summary>
internal static partial class SessionTests
{
    public static void RunWire()
    {
        DefaultUpdateRateIs60();
        NetworkCollectionSlicesAndTypedReads();
        PositionsQuantizeToMillimetres();
        RotationsUseSmallestThree();
        HalfVectorsKeepThreeDigits();
        QuantizedMembersSyncAndInterpolate();
        DeliveryDefaultsToReliable();
        DeltaHeadersAreVarints();
        UserCommandsCarryFlaggedFields();
        UserCommandAimAndMouseReachTheHost();
        MessagesFromUnknownSendersAreDropped();
        ClientUserDataIsBounded();
        HandoffKeepsWhatTheSuccessorMadeAndDestroyed();
    }

    private static byte[] Bytes(Action<NetWriter> write)
    {
        var w = new NetWriter();
        write(w);
        return w.ToArray();
    }

    public static void NetworkCollectionSlicesAndTypedReads()
    {
        var original = new NetList<int> { 10, 20, 30, 40 };
        int events = 0;
        original.OnChanged += () => events++;
        List<int> middle = original[1..^1];
        Check(middle.SequenceEqual(new[] { 20, 30 }), "range syntax selects the requested list entries");
        middle.Clear();
        Check(original.Slice(original.Count, 0).Count == 0, "an empty suffix is valid");
        Check(original.SequenceEqual(new[] { 10, 20, 30, 40 }) && events == 0, "editing a slice leaves the synchronized list untouched");
        try
        {
            original.Slice(3, 2);
            throw new Exception("a slice past the end should fail");
        }
        catch (ArgumentException) { }

        var nested = new NetList<NetList<int>> { original };
        Check(ReferenceEquals(nested.Slice(0, 1)[0], original), "a slice preserves element references");
        var id = Guid.NewGuid();
        var dictionary = new NetDictionary<Guid, NetList<int>> { [id] = original };
        var reader = new NetReader(Bytes(dictionary.WriteTo));
        var copy = NetDictionary<Guid, NetList<int>>.ReadFrom(reader);
        Check(reader.Remaining == 0 && copy.Count == 1 && copy[id].SequenceEqual(original), "typed dictionary keys and nested list elements round-trip");
        Pass("network lists slice without change events and nested collections round-trip with their declared types");
    }

    public static void PositionsQuantizeToMillimetres()
    {
        var random = new Random(7);
        for (int i = 0; i < 2000; i++)
        {
            var value = new Vector3(random.NextSingle() * 2000 - 1000, random.NextSingle() * 2000 - 1000, random.NextSingle() * 2000 - 1000);
            var bytes = Bytes(w => NetQuantize.WritePosition(w, value));
            Check(bytes.Length is >= 3 and <= 9, $"{value} takes {bytes.Length} bytes");
            var back = NetQuantize.ReadPosition(new NetReader(bytes));
            float step = 0.5f / NetQuantize.PositionScale + 1e-4f;
            Check(MathF.Abs(back.X - value.X) <= step && MathF.Abs(back.Y - value.Y) <= step && MathF.Abs(back.Z - value.Z) <= step, $"{value} came back as {back}");
        }
        var small = Bytes(w => NetQuantize.WritePosition(w, 0.001f, -0.001f, 0f));
        Check(small.Length == 3, "positions near the origin take a byte per axis");
        var origin = NetQuantize.ReadPosition(new NetReader(Bytes(w => NetQuantize.WritePosition(w, 0, 0, 0))));
        Check(origin == Vector3.Zero, "the origin is exact");

        // Out of range and not finite positions go as floats and come back exactly.
        foreach (var value in new[] { new Vector3(5000, 1, 2), new Vector3(1, -2048.5f, 3), new Vector3(float.NaN, 1, 2), new Vector3(float.PositiveInfinity, 0, 0) })
        {
            var bytes = Bytes(w => NetQuantize.WritePosition(w, value));
            Check(bytes.Length == NetQuantize.FloatPositionSize, $"{value} goes as floats");
            var back = NetQuantize.ReadPosition(new NetReader(bytes));
            Check(back.X.Equals(value.X) && back.Y.Equals(value.Y) && back.Z.Equals(value.Z), $"{value} came back as {back}");
        }
        Pass("positions quantize to 1/1024 unit in varints, large and non-finite ones go as floats");
    }

    public static void RotationsUseSmallestThree()
    {
        var random = new Random(11);
        for (int i = 0; i < 5000; i++)
        {
            var q = Quaternion.Normalize(new Quaternion(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            var bytes = Bytes(w => NetQuantize.WriteRotation(w, q));
            Check(bytes.Length == NetQuantize.RotationSize, "a rotation takes 6 bytes");
            var back = NetQuantize.ReadRotation(new NetReader(bytes));
            // q and -q are one rotation: the angle between them is what counts.
            // The distance between the two quaternions (sign-aligned) is half the rotation angle between them, more
            // robust than acos of a dot product that float rounding leaves a hair off 1.
            double sign = (double)q.X * back.X + (double)q.Y * back.Y + (double)q.Z * back.Z + (double)q.W * back.W < 0 ? -1 : 1;
            double dx = q.X - sign * back.X, dy = q.Y - sign * back.Y, dz = q.Z - sign * back.Z, dw = q.W - sign * back.W;
            double degrees = 2.0 * Math.Sqrt(dx * dx + dy * dy + dz * dz + dw * dw) * 180.0 / Math.PI;
            Check(degrees < 0.02, $"{q} came back {degrees} degrees off as {back}");
            Check(MathF.Abs(back.Length() - 1f) < 1e-3f, "decoded rotations are unit length");
        }
        var identity = NetQuantize.ReadRotation(new NetReader(Bytes(w => NetQuantize.WriteRotation(w, Quaternion.Identity))));
        Check(identity.X == 0 && identity.Y == 0 && identity.Z == 0 && identity.W == 1, "the identity rotation is exact");
        var negated = NetQuantize.ReadRotation(new NetReader(Bytes(w => NetQuantize.WriteRotation(w, new Quaternion(0, 0, 0, -1)))));
        Check(negated.W == 1, "-q is sent as q");
        // Unnormalized input is normalized; non-finite and zero rotations go as floats.
        var scaled = NetQuantize.ReadRotation(new NetReader(Bytes(w => NetQuantize.WriteRotation(w, 0, 0, 0, 5f))));
        Check(scaled.W == 1, "an unnormalized rotation is normalized");
        foreach (var bad in new[] { new Quaternion(float.NaN, 0, 0, 1), new Quaternion(0, 0, 0, 0) })
        {
            var bytes = Bytes(w => NetQuantize.WriteRotation(w, bad));
            Check(bytes.Length == NetQuantize.FloatRotationSize, $"{bad} goes as floats");
            var back = NetQuantize.ReadRotation(new NetReader(bytes));
            Check(back.X.Equals(bad.X) && back.W.Equals(bad.W), "and comes back as it was");
        }
        Pass("rotations send their three smallest components in 6 bytes within 0.02 degrees; degenerate ones go as floats");
    }

    public static void HalfVectorsKeepThreeDigits()
    {
        var random = new Random(3);
        for (int i = 0; i < 1000; i++)
        {
            var value = new Vector3(random.NextSingle() * 10000 - 5000, random.NextSingle() * 10000 - 5000, random.NextSingle() * 10000 - 5000);
            var bytes = Bytes(w => NetQuantize.WriteHalfVector(w, value));
            Check(bytes.Length == NetQuantize.HalfVectorSize, "three half floats take 6 bytes");
            var back = NetQuantize.ReadHalfVector(new NetReader(bytes));
            float tolerance = MathF.Max(MathF.Max(MathF.Abs(value.X), MathF.Max(MathF.Abs(value.Y), MathF.Abs(value.Z))), 1f) / 1024f;
            Check(MathF.Abs(back.X - value.X) <= tolerance && MathF.Abs(back.Y - value.Y) <= tolerance && MathF.Abs(back.Z - value.Z) <= tolerance, $"{value} came back as {back}");
        }
        foreach (var value in new[] { new Vector3(70000, 1, 2), new Vector3(float.NaN, 1, 2) })
        {
            var bytes = Bytes(w => NetQuantize.WriteHalfVector(w, value));
            Check(bytes.Length == 12, $"{value} goes as floats");
            var back = NetQuantize.ReadHalfVector(new NetReader(bytes));
            Check(back.X.Equals(value.X) && back.Y == 1 && back.Z == 2, $"{value} came back as {back}");
        }
        Pass("half-float vectors keep three significant digits in 6 bytes; out of range ones go as floats");
    }

    public static void QuantizedMembersSyncAndInterpolate()
    {
        var node = new TestNode();
        float shown = 0;
        // A member with its own codec writes and reads through it, including its interpolation state.
        var member = new SyncMember<TestNode, Vector3>("pos", 1234, SyncFlags.Interpolate, n => new Vector3(n.X, 0, 0), (n, v) => n.X = v.X,
            (w, v) => NetQuantize.WritePosition(w, v), r => NetQuantize.ReadPosition(r));
        node.X = 12.3456789f;
        var w = new NetWriter();
        member.Write(node, w);
        Check(w.Length == 3 + 1 + 1, $"the member's own encoding is used: {w.Length} bytes");
        var other = new TestNode();
        member.Read(other, new NetReader(w.ToArray()));
        Check(MathF.Abs(other.X - node.X) < 0.001f, "and read back through it");
        NetInterpolators.Register<Vector3>((a, b, t) => Vector3.Lerp(a, b, t));
        var state = member.CreateInterpolation();
        Check(state != null, "interpolated members with a codec get interpolation state");
        state!.Push(new NetReader(w.ToArray()), 1.0, 1.0 / 60, 1.0, 0.1);
        state.Apply(other, 2.0, 0);
        shown = other.X;
        Check(MathF.Abs(shown - node.X) < 0.001f, "interpolation reads through the member's codec");
        Pass("sync members can carry their own value codec, including through interpolation");
    }

    public static void DeliveryDefaultsToReliable()
    {
        Check(NetworkSystem.DeliveryFlags(NetFlags.None) == NetFlags.Reliable, "no flags is reliable");
        Check(NetworkSystem.DeliveryFlags(NetFlags.HostOnly) == NetFlags.Reliable, "HostOnly alone is reliable");
        Check(NetworkSystem.DeliveryFlags(NetFlags.OwnerOnly | NetFlags.SendImmediate) == NetFlags.Reliable, "permission flags and SendImmediate alone are reliable");
        Check(NetworkSystem.DeliveryFlags(NetFlags.Reliable | NetFlags.HostOnly) == NetFlags.Reliable, "explicit Reliable");
        Check(NetworkSystem.DeliveryFlags(NetFlags.Reliable | NetFlags.Unreliable) == NetFlags.Reliable, "Reliable wins over Unreliable");
        Check((NetworkSystem.DeliveryFlags(NetFlags.Unreliable | NetFlags.HostOnly) & NetFlags.Unreliable) != 0, "explicit Unreliable stays unreliable");
        var discard = NetworkSystem.DeliveryFlags(NetFlags.DiscardOnDelay | NetFlags.HostOnly);
        Check((discard & NetFlags.Unreliable) != 0 && (discard & NetFlags.DiscardOnDelay) != 0 && (discard & NetFlags.Reliable) == 0, "DiscardOnDelay alone is unreliable and keeps DiscardOnDelay");
        var noDelay = NetworkSystem.DeliveryFlags(NetFlags.UnreliableNoDelay);
        Check(noDelay == NetFlags.UnreliableNoDelay, "UnreliableNoDelay is unchanged");
        Check(NetworkSystem.DeliveryFlags(NetFlags.DiscardOnDelay | NetFlags.Reliable) == NetFlags.Reliable, "Reliable beats DiscardOnDelay");

        // End to end: a HostOnly RPC (no delivery flag) reaches a client even when every unreliable packet is lost.
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var hostP = SpawnPlayer(host, "D");
        lan.Pump(0.3);
        var aliceP = Find(a, "D")!;
        lan.Network.UnreliableLoss = 1;
        host.Run(() => hostP.HostOnly());
        lan.Pump(0.3);
        Check(aliceP.Calls.Any(c => c.StartsWith("hostonly")), "an RPC without a delivery flag is reliable");
        lan.Network.UnreliableLoss = 0;
        Pass("RPC flags without a delivery mode are reliable (unreliable only with Unreliable or DiscardOnDelay)");
    }

    public static void DeltaHeadersAreVarints()
    {
        var lan = new Lan();
        var host = lan.Host();
        var raw = JoinRaw(lan, "raw");
        var player = SpawnPlayer(host, "V");
        var id = host.ObjectOf(player)!.Id;
        player.X = 3f;
        lan.Pump(0.3);
        var deltas = raw.Of(MsgType.Delta).ToList();
        Check(deltas.Count > 0, "the raw peer got deltas");
        foreach (var delta in deltas)
        {
            var r = new NetReader(delta, 1, delta.Length - 1);
            uint sequence = r.ReadVarUInt();
            Check(sequence is > 0 and < 128, "small sequence numbers take one byte");
            r.ReadDouble();
            uint objects = r.ReadVarUInt();
            for (uint i = 0; i < objects; i++)
            {
                r.ReadGuid();
                uint version = r.ReadVarUInt();
                Check(version < 128, "small ownership versions take one byte");
                uint entries = r.ReadVarUInt();
                for (uint e = 0; e < entries; e++)
                {
                    r.ReadInt32();
                    r.ReadBytesSpan();
                }
            }
            Check(r.Remaining == 0, "the delta parses exactly with varint headers");
        }
        Check(deltas.Any(d => new NetReader(d, 1, d.Length - 1).ReadVarUInt() > 0), "sequence numbers are sent");
        _ = id;
        Pass("delta packets carry sequence numbers and ownership versions as varints");
    }

    public static void UserCommandsCarryFlaggedFields()
    {
        var empty = Bytes(w => new UserCommand(5, 0).Write(w));
        Check(empty.Length == 5, $"an idle command is a number and a flags byte: {empty.Length}");
        var full = new UserCommand(9, 0b101) { AimAngles = new Vector3(10, 370, -190), MouseDelta = new Vector2(1.5f, -2), MouseWheel = new Vector2(0, 1) };
        var back = UserCommand.Read(new NetReader(Bytes(w => full.Write(w))));
        Check(back.CommandNumber == 9 && back.Actions == 0b101 && back.MouseDelta == new Vector2(1.5f, -2) && back.MouseWheel == new Vector2(0, 1), "fields round-trip");
        Check(back.AimAngles is { } aim && MathF.Abs(aim.X - 10) < 1e-3f && MathF.Abs(aim.Y - 10) < 1e-3f && MathF.Abs(aim.Z - 170) < 1e-3f, $"aim angles are wrapped into -180..180: {back.AimAngles}");
        var hostile = UserCommand.Read(new NetReader(Bytes(w => new UserCommand(1, 1) { AimAngles = new Vector3(float.NaN, 0, 0), MouseDelta = new Vector2(float.PositiveInfinity, 0) }.Write(w))));
        Check(hostile.AimAngles == null && hostile.MouseDelta == Vector2.Zero && hostile.Actions == 1, "non-finite aim and mouse values are dropped");
        bool threw = false;
        try { UserCommand.Read(new NetReader(new byte[] { 1, 0, 0, 0, 0xF0 })); }
        catch (NetReadException) { threw = true; }
        Check(threw, "unknown field flags are malformed");
        Pass("user commands write only the fields they have; aim angles are normalized and hostile values dropped");
    }

    public static void UserCommandAimAndMouseReachTheHost()
    {
        var input = new FakeInput();
        NetworkBackend.Input = input;
        Networking.InputActions = new[] { "jump" };
        try
        {
            var lan = new Lan();
            var host = lan.Host();
            var a = lan.Join("alice");
            var alice = host.Run(() => Connection.All.First(c => c.Name == "alice"));
            Check(host.Run(() => alice.AimAngles) == null, "no aim before the client sent one");
            input.Aim["alice"] = new Vector3(15, 90, 0);
            input.Mouse["alice"] = new Vector2(4, -3);
            bool sawMouse = lan.PumpUntil(() => host.Run(() => alice.MouseDelta) == new Vector2(4, -3), 1);
            Check(sawMouse, "the host sees the client's mouse movement");
            lan.Pump(0.2);
            Check(host.Run(() => alice.MouseDelta) == new Vector2(4, -3), "reading mouse movement does not consume it");
            Check(host.Run(() => alice.TakeMouseDelta()) == new Vector2(4, -3), "taking returns the accumulated movement");
            input.Mouse.Remove("alice");
            lan.Pump(0.2);
            Check(host.Run(() => alice.MouseDelta) == Vector2.Zero, "taking clears it, so later commands without movement add none");
            var aim = host.Run(() => alice.AimAngles);
            Check(aim is { } v && MathF.Abs(v.X - 15) < 1e-3f && MathF.Abs(v.Y - 90) < 1e-3f, $"the host sees the client's aim: {aim}");
            Check(a.Run(() => Connection.Local.AimAngles) is { } local && MathF.Abs(local.Y - 90) < 1e-3f, "the local connection reads the local view direction");
        }
        finally
        {
            NetworkBackend.Input = null;
            Networking.InputActions = null;
        }
        Pass("aim angles and mouse movement travel from client input to Connection on the host");
    }

    public static void MessagesFromUnknownSendersAreDropped()
    {
        var log = new List<string>();
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        using var beep = Networking.AddMessageHandler<Beep>((m, from) => log.Add($"beep:{m.Value}@{Connection.Local.Name} from {from.Name}"));
        var alice = host.Run(() => Connection.All.First(c => c.Name == "alice"));
        var bob = host.Run(() => Connection.All.First(c => c.Name == "bob"));

        // What the host passes on, written by hand with a chosen sender.
        void Relay(Guid from, Guid to, int value)
        {
            var payload = new NetWriter();
            NetworkMessages.Get(typeof(Beep)).Write(payload, new Beep(value, 1f));
            host.Run(() =>
            {
                var w = host.System.Begin(MsgType.Message);
                w.WriteGuid(from);
                w.WriteGuid(to);
                w.WriteByte((byte)NetworkSystem.MessageKind.Message);
                w.WriteInt32(NetworkMessages.IdOf(typeof(Beep)));
                w.WriteBool(true);
                w.WriteBytes(payload.Span);
                host.System.SendTo(host.System.FindConnection(to)!, w, NetFlags.Reliable);
            });
            lan.Pump(0.2);
        }

        Relay(bob.Id, alice.Id, 1);
        Check(log.Contains("beep:1@alice from bob"), $"a relayed message from a known sender is handled as that sender: {string.Join(";", log)}");
        Relay(host.Run(() => Connection.Host!.Id), alice.Id, 2);
        Check(log.Contains("beep:2@alice from host"), "a message the host sends itself is handled as the host");
        Relay(Guid.NewGuid(), alice.Id, 3);
        Check(!log.Any(l => l.StartsWith("beep:3")), $"a relayed message from an unknown sender is dropped, not handled as the host: {string.Join(";", log)}");
        _ = b;
        Pass("a relayed message from a sender nobody announced is dropped instead of being handled as the host");
    }

    public static void ClientUserDataIsBounded()
    {
        var lan = new Lan();
        var host = lan.Host();

        var data = new Dictionary<string, string> { ["small"] = "ok", ["huge"] = new string('x', Connection.MaxUserDataLength + 1), [new string('k', Connection.MaxNameLength + 1)] = "long key", [""] = "empty key" };
        for (int i = 0; i < Connection.MaxUserDataEntries + 20; i++)
            data["extra" + i] = "v";
        var raw = new RawPeer(lan);
        lan.Pump(0.1);
        raw.Hello(new string('n', 5000), userData: data);
        lan.Pump(0.3);
        Check(raw.WelcomedAs != Guid.Empty, $"the peer is still welcomed: {raw.RejectedWith}");
        var connection = host.Run(() => Connection.All.First(c => c.Id == raw.WelcomedAs));
        Check(connection.Name.Length == Connection.MaxNameLength, $"names are cut to {Connection.MaxNameLength}: {connection.Name.Length}");
        Check(connection.GetUserData("small") == "ok", "small entries are kept");
        Check(connection.GetUserData("huge") == null && connection.GetUserData("") == null, "oversized values and empty or oversized keys are dropped");
        int kept = host.Run(() => Enumerable.Range(0, Connection.MaxUserDataEntries + 20).Count(i => connection.GetUserData("extra" + i) != null));
        Check(kept <= Connection.MaxUserDataEntries - 1, $"at most {Connection.MaxUserDataEntries} entries are kept: {kept} extras");
        Pass("the host bounds a client's name and user data before replicating them");
    }

    public static void DefaultUpdateRateIs60()
    {
        Check(Networking.UpdateRate == 60f, "the default network update rate is 60 Hz");
        Pass("the default network update rate is 60 Hz");
    }

    public static void HandoffKeepsWhatTheSuccessorMadeAndDestroyed()
    {
        var lan = new Lan();
        var host = lan.Host();
        var a = lan.Join("alice");
        var b = lan.Join("bob");
        SpawnPlayer(host, "FromHost", new NetworkSpawnOptions { OrphanedMode = NetworkOrphaned.Host });
        var doomed = SpawnPlayer(a, "Doomed");
        lan.Pump(0.3);
        Check(Find(b, "Doomed") != null && Find(a, "FromHost") != null, "the objects are everywhere before the host leaves");

        host.Run(() => host.System.Disconnect());
        // Between the handoff snapshot reaching the successor and it taking over, it keeps playing.
        Check(lan.PumpUntil(() => a.System.Migration == NetworkSystem.MigrationPhase.BecomingHost, 5), "alice receives the handoff");
        var made = SpawnPlayer(a, "MadeDuringHandoff");
        a.World.Destroy(doomed);
        bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name == "alice") && b.Run(() => Connection.All.Count) == 2, 20);
        Check(done, "alice becomes host and bob reconnects");
        lan.Pump(0.5);
        Check(Find(a, "MadeDuringHandoff") == made && a.ObjectOf(made) != null, "an object the successor made during the handoff survives it");
        Check(Find(b, "MadeDuringHandoff") != null, "and reaches the others");
        Check(Find(a, "Doomed") == null && Find(b, "Doomed") == null, "an object destroyed during the handoff is not brought back by the older snapshot");
        Check(Find(a, "FromHost") != null && Find(b, "FromHost") != null, "the rest of the snapshot is applied");
        Pass("a host handoff keeps what the successor made and destroyed after the snapshot was taken");
    }
}
