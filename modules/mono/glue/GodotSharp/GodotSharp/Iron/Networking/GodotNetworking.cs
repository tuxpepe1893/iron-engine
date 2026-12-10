#nullable enable

using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;

namespace Iron.Networking;

/// <summary>
/// Installs the Godot integration of Iron networking: the scene-tree world, <see cref="MultiplayerPeer"/> transports,
/// encoders and interpolators for Godot types, LAN lobby discovery, and per-frame ticking. Runs automatically the first
/// time the networking API is used; call <see cref="Install"/> to do it explicitly.
/// </summary>
public static class GodotNetworking
{
    private static SceneTree? _ticking;

    static GodotNetworking()
    {
        RegisterSerializers();
        RegisterInterpolators();
        NetworkBackend.World ??= new GodotNetworkWorld();
        NetworkBackend.TransportFactory ??= new GodotTransportFactory();
        NetworkBackend.SystemCreated = EnsureTicking;
        NetworkBackend.Advertise = LanDiscovery.Advertise;
        NetworkBackend.QueryLobbies = LanDiscovery.Query;
        NetworkBackend.Input ??= new GodotNetworkInput();
        NetworkBackend.DefaultInputActions ??= DefaultInputActions;
        NetworkBackend.IsFixedUpdate ??= Engine.IsInPhysicsFrame;
        NetworkBackend.ReloadSuccessor ??= static old => old is GodotObject wrapper ? GodotObject.LatestReloadSuccessor(wrapper) : null;
    }

    /// <summary>The project's input map actions except Godot's built-in <c>ui_*</c> ones, sorted by name.</summary>
    private static List<string> DefaultInputActions()
    {
        var names = new List<string>();
        foreach (var action in InputMap.GetActions())
        {
            string name = action.ToString();
            if (!name.StartsWith("ui_", StringComparison.Ordinal))
                names.Add(name);
        }
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary>Make sure the integration is installed. Safe to call any number of times.</summary>
    public static void Install() => NetworkBackend.EnsureEngineHooks();

    private static void EnsureTicking()
    {
        if (Engine.GetMainLoop() is not SceneTree tree || tree == _ticking)
            return;
        _ticking = tree;
        tree.ProcessFrame += OnProcessFrame;
        tree.PhysicsFrame += OnPhysicsFrame;
    }

    private static void OnProcessFrame()
    {
        Networking.Tick();
        Networking.BeginInputFrame(fixedStep: false);
        LanDiscovery.Poll();
        GodotNetworkProfiler.Pump();
    }

    private static void OnPhysicsFrame() => Networking.BeginInputFrame(fixedStep: true);

    private static void RegisterSerializers()
    {
        NetSerializers.Register<Vector2>((w, v) => { w.WriteSingle(v.X); w.WriteSingle(v.Y); }, r => new Vector2(r.ReadSingle(), r.ReadSingle()));
        NetSerializers.Register<Vector2I>((w, v) => { w.WriteVarInt(v.X); w.WriteVarInt(v.Y); }, r => new Vector2I(r.ReadVarInt(), r.ReadVarInt()));
        NetSerializers.Register<Vector3>(WriteVector3, ReadVector3);
        NetSerializers.Register<Vector3I>((w, v) => { w.WriteVarInt(v.X); w.WriteVarInt(v.Y); w.WriteVarInt(v.Z); }, r => new Vector3I(r.ReadVarInt(), r.ReadVarInt(), r.ReadVarInt()));
        NetSerializers.Register<Vector4>((w, v) => { w.WriteSingle(v.X); w.WriteSingle(v.Y); w.WriteSingle(v.Z); w.WriteSingle(v.W); },
            r => new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        NetSerializers.Register<Vector4I>((w, v) => { w.WriteVarInt(v.X); w.WriteVarInt(v.Y); w.WriteVarInt(v.Z); w.WriteVarInt(v.W); },
            r => new Vector4I(r.ReadVarInt(), r.ReadVarInt(), r.ReadVarInt(), r.ReadVarInt()));
        NetSerializers.Register<Quaternion>((w, q) => { w.WriteSingle(q.X); w.WriteSingle(q.Y); w.WriteSingle(q.Z); w.WriteSingle(q.W); },
            r => new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        NetSerializers.Register<Color>((w, c) => { w.WriteSingle(c.R); w.WriteSingle(c.G); w.WriteSingle(c.B); w.WriteSingle(c.A); },
            r => new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        NetSerializers.Register<Basis>((w, b) => { WriteVector3(w, b.Column0); WriteVector3(w, b.Column1); WriteVector3(w, b.Column2); },
            r => new Basis(ReadVector3(r), ReadVector3(r), ReadVector3(r)));
        NetSerializers.Register<Transform3D>((w, t) => { WriteVector3(w, t.Basis.Column0); WriteVector3(w, t.Basis.Column1); WriteVector3(w, t.Basis.Column2); WriteVector3(w, t.Origin); },
            r => new Transform3D(new Basis(ReadVector3(r), ReadVector3(r), ReadVector3(r)), ReadVector3(r)));
        NetSerializers.Register<Transform2D>((w, t) => { w.WriteSingle(t.X.X); w.WriteSingle(t.X.Y); w.WriteSingle(t.Y.X); w.WriteSingle(t.Y.Y); w.WriteSingle(t.Origin.X); w.WriteSingle(t.Origin.Y); },
            r => new Transform2D(new Vector2(r.ReadSingle(), r.ReadSingle()), new Vector2(r.ReadSingle(), r.ReadSingle()), new Vector2(r.ReadSingle(), r.ReadSingle())));
        NetSerializers.Register<Rect2>((w, v) => { w.WriteSingle(v.Position.X); w.WriteSingle(v.Position.Y); w.WriteSingle(v.Size.X); w.WriteSingle(v.Size.Y); },
            r => new Rect2(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
        NetSerializers.Register<Aabb>((w, v) => { WriteVector3(w, v.Position); WriteVector3(w, v.Size); }, r => new Aabb(ReadVector3(r), ReadVector3(r)));
        NetSerializers.Register<Plane>((w, p) => { WriteVector3(w, p.Normal); w.WriteSingle(p.D); }, r => new Plane(ReadVector3(r), r.ReadSingle()));
        NetSerializers.Register<StringName?>((w, s) => w.WriteString(s?.ToString()), r => r.ReadString() is { } s ? new StringName(s) : null);
        NetSerializers.Register<NodePath?>((w, p) => w.WriteString(p?.ToString()), r => r.ReadString() is { } s ? new NodePath(s) : null);
        NetSerializers.AddResolver(ResolveGodotObject);
    }

    private static void WriteVector3(NetWriter w, Vector3 v)
    {
        w.WriteSingle(v.X);
        w.WriteSingle(v.Y);
        w.WriteSingle(v.Z);
    }

    private static Vector3 ReadVector3(NetReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    private static (Delegate Write, Delegate Read)? ResolveGodotObject(Type type)
    {
        string? method = typeof(Node).IsAssignableFrom(type) ? nameof(NodePair)
            : typeof(Resource).IsAssignableFrom(type) ? nameof(ResourcePair)
            : null;
        if (method == null)
            return null;
        var pair = typeof(GodotNetworking).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        return ((Delegate, Delegate))pair.Invoke(null, null)!;
    }

    /// <summary>
    /// Nodes are sent as (network object id, path below its root) when networked, or as their absolute scene path, so
    /// every machine resolves them to its own copy.
    /// </summary>
    private static (Delegate, Delegate) NodePair<T>() where T : Node =>
        ((Action<NetWriter, T?>)((w, node) =>
        {
            if (node == null || !GodotObject.IsInstanceValid(node))
            {
                w.WriteByte(0);
                return;
            }
            if (Networking.FindObjectOf(node) is { Root: Node root } networkObject)
            {
                w.WriteByte(1);
                w.WriteGuid(networkObject.Id);
                w.WriteString(root == node ? "." : root.GetPathTo(node).ToString());
            }
            else
            {
                w.WriteByte(2);
                w.WriteString(node.IsInsideTree() ? node.GetPath().ToString() : null);
            }
        }), (Func<NetReader, T?>)(r =>
        {
            switch (r.ReadByte())
            {
                case 1:
                    var id = r.ReadGuid();
                    var path = r.ReadString() ?? ".";
                    return Networking.FindObject(id)?.Root is Node root ? root.GetNodeOrNull<T>(path) : null;
                case 2:
                    var absolute = r.ReadString();
                    return absolute != null && Engine.GetMainLoop() is SceneTree tree ? tree.Root.GetNodeOrNull<T>(absolute) : null;
                default:
                    return null;
            }
        }));

    /// <summary>Resources are sent by resource path and loaded on the receiving machine.</summary>
    private static (Delegate, Delegate) ResourcePair<T>() where T : Resource =>
        ((Action<NetWriter, T?>)((w, resource) => w.WriteString(string.IsNullOrEmpty(resource?.ResourcePath) ? null : resource.ResourcePath)),
         (Func<NetReader, T?>)(r => r.ReadString() is { } path ? ResourceLoader.Load<T>(path) : null));

    private static void RegisterInterpolators()
    {
        NetInterpolators.Register<Vector2>((a, b, t) => a.Lerp(b, t));
        NetInterpolators.Register<Vector3>((a, b, t) => a.Lerp(b, t));
        NetInterpolators.Register<Vector4>((a, b, t) => a.Lerp(b, t));
        NetInterpolators.Register<Quaternion>((a, b, t) => a.Normalized().Slerp(b.Normalized(), t));
        NetInterpolators.Register<Color>((a, b, t) => a.Lerp(b, t));
        NetInterpolators.Register<Basis>((a, b, t) => a.Slerp(b, t));
        NetInterpolators.Register<Transform3D>((a, b, t) => a.InterpolateWith(b, t));
        NetInterpolators.Register<Transform2D>((a, b, t) => a.InterpolateWith(b, t));
    }
}
