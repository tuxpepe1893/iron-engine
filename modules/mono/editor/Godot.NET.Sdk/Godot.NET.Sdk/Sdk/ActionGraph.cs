// Interpreter for a bounded subset of the s&box version 9 lifecycle graph format.
// Only explicitly mapped operations and properties are supported. No dynamic method invocation.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AsyncTask = System.Threading.Tasks.Task;

namespace Iron.Gameplay;

/// <summary>One compiled event. Paths are relative to the source game object for scene duplication.</summary>
public sealed partial class ActionGraph : Component
{
    [Export] public string EventName { get; set; } = "";
    [Export] public string[] Targets { get; set; } = [];
    [Export] public string[] Properties { get; set; } = [];
    [Export] public string[] Operations { get; set; } = [];
    [Export] public Vector4[] Arguments { get; set; } = [];
    [Export] public int[] Sources { get; set; } = [];
    [Export] public int[] Operands { get; set; } = [];
    public int ExecutionCount { get; private set; }

    // Reuse registers for synchronous events. Suspended events each retain their
    // own locals, lazy expression results and the bindings from dispatch time.
    private sealed class Invocation(Node?[] targets)
    {
        public readonly Node?[] Targets = targets;
        public readonly bool[] Evaluated = new bool[targets.Length];
        public readonly bool[] Valid = new bool[targets.Length];
        public readonly Vector4[] Values = new Vector4[targets.Length];
        public double Delta;
    }

    private Invocation _frame = new([]);
    private SceneTree? _tree;
    private int _pending;
    public int DroppedExecutionCount { get; private set; }
    private readonly Dictionary<MeshInstance3D, List<BaseMaterial3D>> _materials = new();

    protected override void OnEnabled()
    {
        _frame = new(new Node?[Targets.Length]);
        _tree = Operations.Any(op => op is "time.delay" or "time.delayobj") ? GetTree() : null;
        for (int i = 0; i < Targets.Length; ++i)
            if (Targets[i].Length != 0) _frame.Targets[i] = GameObject.GetNodeOrNull<Node>(Targets[i]);
        Dispatch(nameof(OnComponentEnabled));
    }

    protected override void OnStart() => Dispatch(nameof(OnComponentStart));
    protected override void OnUpdate() => Dispatch(nameof(OnComponentUpdate));
    protected override void OnFixedUpdate() => Dispatch(nameof(OnComponentFixedUpdate));
    protected override void OnDisabled() => Dispatch(nameof(OnComponentDisabled));
    protected override void OnDestroy() => Dispatch(nameof(OnComponentDestroy));

    private static Vector4 Evaluate(string op, Vector4 args)
    {
        if (op == "random.color")
        {
            Color c = Color.FromHsv(GD.Randf(), args.X, args.Y);
            return new(c.R, c.G, c.B, 1);
        }
        if (op == "random.float") return new(Mathf.Lerp(args.X, args.Y, GD.Randf()), 0, 0, 0);
        if (op != "rotation.random") return args;

        // Uniform unit quaternion. No preferred axis or Euler pole.
        float u = GD.Randf(), a = GD.Randf() * Mathf.Tau, b = GD.Randf() * Mathf.Tau;
        float r = Mathf.Sqrt(1 - u), s = Mathf.Sqrt(u);
        return new(r * Mathf.Sin(a), r * Mathf.Cos(a), s * Mathf.Sin(b), s * Mathf.Cos(b));
    }

    private void Tint(MeshInstance3D mesh, Color color)
    {
        if (!_materials.TryGetValue(mesh, out var copies))
        {
            copies = new();
            if (mesh.Mesh == null) return;
            for (int i = 0; i < mesh.Mesh.GetSurfaceCount(); i++)
            {
                var active = mesh.GetActiveMaterial(i);
                if (active != null && active is not BaseMaterial3D) continue;
                var copy = active == null ? new StandardMaterial3D() : (BaseMaterial3D)active.Duplicate();
                if (mesh.MaterialOverride != null) mesh.MaterialOverride = copy;
                else mesh.SetSurfaceOverrideMaterial(i, copy);
                copies.Add(copy);
                if (mesh.MaterialOverride != null) break;
            }
            _materials[mesh] = copies;
        }
        foreach (var mat in copies) mat.AlbedoColor = color;
    }

    // Expression slots are evaluated at most once per event, on demand. Keep source-space
    // units until a property boundary so one vector can drive both a scale and a position.
    private static Vector3 XYZ(Vector4 v) => new(v.X, v.Y, v.Z);
    private static Vector4 Pack(Vector3 v) => new(v.X, v.Y, v.Z, 0);
    private static Vector4 Pack(Quaternion q) => new(q.X, q.Y, q.Z, q.W);
    private static Vector4 Pack(Color c) => new(c.R, c.G, c.B, c.A);
    private static Quaternion Rotation(Vector4 v) => new(v.X, v.Y, v.Z, v.W);
    private static Vector4 Scalar(float value) => new(value, 0, 0, 0);
    // A Vector4 slot contains single-precision lanes. Split integers rather than
    // rounding counters beyond 2^24 or packing non-finite float bit patterns.
    internal static Vector4 Integer(int value) => new(value & 65535, value >> 16, 0, 0);
    private static int IntValue(Vector4 value) => ((int)value.Y << 16) | (int)value.X;
    private static Vector4 Boolean(bool value) => Scalar(value ? 1 : 0);
    private static Vector4 Direction(Vector3 v) => new(-v.Z, -v.X, v.Y, 0);
    private static Vector4 Orientation(Quaternion q) => new(-q.Z, -q.X, q.Y, q.W);
    private static Vector4 Scale(Vector3 v) => new(v.Z, v.X, v.Y, 0);

    private static Vector4? Read(Node target, string key)
    {
        const float unit = SboxScene.MetresPerInch;
        return (target, key) switch
        {
            (Node3D n, "LocalPosition") => Direction(n.Position) / unit,
            (Node3D n, "LocalScale") => Scale(n.Scale),
            (Node3D n, "LocalRotation") => Orientation(n.Quaternion),
            (Node3D n, "WorldPosition") when n.IsInsideTree() => Direction(n.GlobalPosition) / unit,
            (Node3D n, "WorldRotation") when n.IsInsideTree() => Orientation(n.GlobalBasis.GetRotationQuaternion()),
            (Node3D n, "WorldScale") when n.IsInsideTree() => Scale(n.GlobalBasis.Scale),
            (MeshInstance3D m, "Tint") when m.Mesh != null && m.Mesh.GetSurfaceCount() > 0 =>
                Pack((m.GetActiveMaterial(0) as BaseMaterial3D)?.AlbedoColor ?? Colors.White),
            (Light3D light, "LightColor") => Pack(light.LightColor),
            (Light3D light, "Shadows") => Boolean(light.ShadowEnabled),
            (Light3D light, "Intensity") => Scalar(light.LightEnergy),
            (OmniLight3D light, "Radius") => Scalar(light.OmniRange / unit),
            (SpotLight3D light, "Radius") => Scalar(light.SpotRange / unit),
            (Camera3D camera, "FieldOfView") => Scalar(camera.Fov),
            (RigidBody3D body, "Velocity") => Direction(body.LinearVelocity) / unit,
            (RigidBody3D body, "AngularVelocity") => Direction(body.AngularVelocity),
            (RigidBody3D body, "GravityScale") => Scalar(body.GravityScale),
            (SpriteRenderer sprite, "PlaybackSpeed") => Scalar(sprite.PlaybackSpeed),
            (SpriteRenderer sprite, "Color") when IsInstanceValid(sprite.Visual) => Pack(sprite.Material.AlbedoColor),
            _ => null
        };
    }

    private void Write(Node target, string key, Vector4 v)
    {
        const float unit = SboxScene.MetresPerInch;
        var vector = new Vector3(-v.Y, v.Z, -v.X);
        var scale = new Vector3(v.Y, v.Z, v.X);
        switch (target, key)
        {
            case (Node3D n, "LocalPosition"): n.Position = vector * unit; break;
            case (Node3D n, "LocalScale"): n.Scale = scale; break;
            case (Node3D n, "LocalRotation"): n.Quaternion = new Quaternion(vector.X, vector.Y, vector.Z, v.W); break;
            case (Node3D n, "WorldPosition") when n.IsInsideTree(): n.GlobalPosition = vector * unit; break;
            case (Node3D n, "WorldRotation") when n.IsInsideTree():
                n.GlobalBasis = new Basis(new Quaternion(vector.X, vector.Y, vector.Z, v.W)) * Basis.FromScale(n.GlobalBasis.Scale);
                break;
            case (Node3D n, "WorldScale") when n.IsInsideTree():
                n.GlobalBasis = n.GlobalBasis.Orthonormalized() * Basis.FromScale(scale);
                break;
            case (MeshInstance3D m, "Tint"): Tint(m, new Color(v.X, v.Y, v.Z, v.W)); break;
            case (Light3D light, "LightColor"): light.LightColor = new Color(v.X, v.Y, v.Z, v.W); break;
            case (Light3D light, "Shadows"): light.ShadowEnabled = v.X != 0; break;
            case (Light3D light, "Intensity"): light.LightEnergy = Math.Max(0, v.X); break;
            case (OmniLight3D light, "Radius"): light.OmniRange = Math.Max(0.001f, v.X * unit); break;
            case (SpotLight3D light, "Radius"): light.SpotRange = Math.Max(0.001f, v.X * unit); break;
            case (Camera3D camera, "FieldOfView"): camera.Fov = Math.Clamp(v.X, 1, 179); break;
            case (RigidBody3D body, "Velocity"): body.LinearVelocity = vector * unit; break;
            case (RigidBody3D body, "AngularVelocity"): body.AngularVelocity = vector; break;
            case (RigidBody3D body, "GravityScale"): body.GravityScale = v.X; break;
            case (SpriteRenderer sprite, "PlaybackSpeed"): sprite.PlaybackSpeed = v.X; break;
            case (SpriteRenderer sprite, "Color") when IsInstanceValid(sprite.Visual):
                sprite.Material.AlbedoColor = new Color(v.X, v.Y, v.Z, v.W);
                break;
        }
    }

    private Vector4? Expression(Invocation frame, int i, Vector4 a, Vector4 b, Vector4 c, Vector4 d)
    {
        switch (Operations[i])
        {
            case "read":
                return frame.Targets[i] is { } n && IsInstanceValid(n) && !n.IsQueuedForDeletion() ? Read(n, Properties[i]) : null;
            case "write":
                if (frame.Targets[i] is { } target && IsInstanceValid(target) && !target.IsQueuedForDeletion())
                    Write(target, Properties[i], a);
                return a;
            case "constant":
            case "rotation.random":
            case "random.color": return Evaluate(Operations[i], Arguments[i]);
            case "random.float": return Scalar(Mathf.Lerp(a.X, b.X, GD.Randf()));
            case "random.chance": return Boolean(GD.Randf() < a.X);
            case "input.down": return Boolean(GameInput.Down(Properties[i], false));
            case "input.pressed": return Boolean(GameInput.Pressed(Properties[i]));
            case "input.released": return Boolean(GameInput.Released(Properties[i]));
            case "input.analog.move": return Direction(GameInput.AnalogMove);
            case "time.delta": return Scalar((float)frame.Delta);
            case "int.float": return Scalar(IntValue(a));
            case "int.add": return Integer(unchecked(IntValue(a) + IntValue(b)));
            case "int.subtract": return Integer(unchecked(IntValue(a) - IntValue(b)));
            case "int.multiply": return Integer(unchecked(IntValue(a) * IntValue(b)));
            case "int.divide":
                int divisor = IntValue(b), dividend = IntValue(a);
                return divisor == 0 || (dividend == int.MinValue && divisor == -1) ? null : Integer(dividend / divisor);
            case "int.greaterthan": return Boolean(IntValue(a) > IntValue(b));
            case "int.greaterthanorequal": return Boolean(IntValue(a) >= IntValue(b));
            case "int.lessthan": return Boolean(IntValue(a) < IntValue(b));
            case "int.lessthanorequal": return Boolean(IntValue(a) <= IntValue(b));
            case "vector.add": return a + b;
            case "vector.subtract": return a - b;
            case "op.not": return Boolean(a.X == 0);
            case "op.and": return Boolean(a.X != 0 && b.X != 0);
            case "op.or": return Boolean(a.X != 0 || b.X != 0);
            case "op.exclusiveor": return Boolean((a.X != 0) != (b.X != 0));
            case "op.equal": return Boolean(a == b);
            case "op.notequal": return Boolean(a != b);
            case "op.greaterthan": return Boolean(a.X > b.X);
            case "op.greaterthanorequal": return Boolean(a.X >= b.X);
            case "op.lessthan": return Boolean(a.X < b.X);
            case "op.lessthanorequal": return Boolean(a.X <= b.X);
            case "op.unaryplus": return a;
            case "op.negate": return -a;
            case "op.add": return Scalar(a.X + b.X);
            case "op.subtract": return Scalar(a.X - b.X);
            case "op.multiply": return Scalar(a.X * b.X);
            case "op.divide": return b.X == 0 ? null : Scalar(a.X / b.X);
            case "op.modulo": return b.X == 0 ? null : Scalar(a.X % b.X);
            case "math.abs": return Scalar(MathF.Abs(a.X));
            case "math.sign": return Scalar(MathF.Sign(a.X));
            case "math.sqrt": return Scalar(MathF.Sqrt(a.X));
            case "math.sin": return Scalar(MathF.Sin(a.X));
            case "math.cos": return Scalar(MathF.Cos(a.X));
            case "math.tan": return Scalar(MathF.Tan(a.X));
            case "math.atan": return Scalar(MathF.Atan(a.X));
            case "math.atan2": return Scalar(MathF.Atan2(a.X, b.X));
            case "math.min": return Scalar(Math.Min(a.X, b.X));
            case "math.max": return Scalar(Math.Max(a.X, b.X));
            case "math.clamp": return b.X > c.X ? null : Scalar(Math.Clamp(a.X, b.X, c.X));
            case "vec3.new": return new Vector4(a.X, b.X, c.X, 0);
            case "color.new": return new Vector4(a.X, b.X, c.X, d.X);
            case "vec3.random":
                float z = GD.Randf() * 2 - 1, phi = GD.Randf() * Mathf.Tau, r = Mathf.Sqrt(1 - z * z);
                return Pack(new Vector3(r * Mathf.Cos(phi), r * Mathf.Sin(phi), z) * MathF.Cbrt(GD.Randf()));
            case "geom.dist": return Scalar(a.DistanceTo(b));
            case "geom.dot": return Scalar(a.Dot(b));
            case "geom.cross": return Pack(XYZ(a).Cross(XYZ(b)));
            case "geom.movetowards": return Pack(XYZ(a).MoveToward(XYZ(b), c.X));
            case "geom.lerp": return a.Lerp(b, d.X == 0 ? c.X : Math.Clamp(c.X, 0, 1));
            case "rotation.lerp":
                if (a.Dot(b) < 0) b = -b;
                return a.Lerp(b, d.X == 0 ? c.X : Math.Clamp(c.X, 0, 1)).Normalized();
            case "geom.slerp": return Pack(Rotation(a).Slerp(Rotation(b), d.X == 0 ? c.X : Math.Clamp(c.X, 0, 1)).Normalized());
            case "rotation.diff": return Pack((Rotation(b) * Rotation(a).Inverse()).Normalized());
            case "rotation.from":
                return Pack(new Quaternion(Vector3.Back, Mathf.DegToRad(b.X)) *
                    new Quaternion(Vector3.Up, Mathf.DegToRad(a.X)) * new Quaternion(Vector3.Right, Mathf.DegToRad(c.X)));
            case "rotation.fromaxis":
                var axis = XYZ(a).Normalized();
                return axis.IsZeroApprox() ? null : Pack(new Quaternion(axis, Mathf.DegToRad(b.X)));
            case "rotation.lookat":
                var forward = XYZ(a).Normalized();
                var left = XYZ(b).Cross(forward).Normalized();
                if (forward.IsZeroApprox() || left.IsZeroApprox()) return null;
                return Pack(new Basis(forward, left, forward.Cross(left)).GetRotationQuaternion());
            default: return null;
        }
    }

    private Vector4? ResolveSlot(Invocation frame, int i, int depth)
    {
        if (frame.Evaluated[i]) return frame.Valid[i] ? frame.Values[i] : null;
        if (depth > 192) return null;
        frame.Evaluated[i] = true;
        frame.Valid[i] = false;
        Vector4? Child(int port)
        {
            int slot = Operands[i * 4 + port];
            if (slot == -1) return Vector4.Zero;
            return slot >= 0 && slot < i ? ResolveSlot(frame, slot, depth + 1) : null;
        }

        // A disabled parent must suppress both arms of a nested branch, including its
        // negated guard. Do not read a property or sample randomness on an inactive arm.
        string op = Operations[i];
        if (op is "write" or "branch" or "assign" && Operands[i * 4 + 1] != -1 &&
            (Child(1) is not Vector4 enabled || enabled.X == 0)) return null;
        if (Child(0) is not Vector4 a) return null;
        Vector4? result = op switch
        {
            "branch" or "assign" => a,
            // A skipped assignment leaves the preceding version of the local intact.
            "merge" => Child(1) ?? a,
            "op.conditional" => Child(a.X != 0 ? 1 : 2),
            "op.andalso" => a.X == 0 ? Boolean(false) : Child(1),
            "op.orelse" => a.X != 0 ? Boolean(true) : Child(1),
            _ => Child(1) is Vector4 b && Child(2) is Vector4 c && Child(3) is Vector4 d
                ? Expression(frame, i, a, b, c, d) : null
        };
        if (result is not Vector4 value || !value.IsFinite()) return null;
        frame.Valid[i] = true;
        return frame.Values[i] = value;
    }

    private static bool Live(Node? target)
    {
        if (target == null || !IsInstanceValid(target) || !target.IsInsideTree()) return false;
        for (Node? node = target; node != null; node = node.GetParent())
            if (node.IsQueuedForDeletion()) return false;
        return true;
    }

    // Subscribe to the scene clock rather than the graph component. A scene delay
    // can outlive its source, while an object delay belongs to the explicit target.
    private static async AsyncTask Wait(SceneTree tree, Node? scene, Node? target, float seconds)
    {
        double remaining = Math.Truncate(seconds * 1000.0) / 1000.0;
        if (remaining <= 0) return;
        var completion = new System.Threading.Tasks.TaskCompletionSource();
        void Tick()
        {
            if (tree.CurrentScene != scene || (target != null && !Live(target)))
                completion.TrySetCanceled();
            else if (!tree.Paused && (remaining -= tree.Root.GetProcessDeltaTime()) <= 0)
                completion.TrySetResult();
        }
        tree.ProcessFrame += Tick;
        try { await completion.Task; }
        finally { if (IsInstanceValid(tree)) tree.ProcessFrame -= Tick; }
    }

    private async AsyncTask RunChain(Invocation frame, SceneTree tree, Node? scene, int start, int end, int depth)
    {
        if (depth > 64) throw new FormatException("invalid graph nesting");
        for (int i = start; i < end; ++i)
        {
            string op = Operations[i];
            if (op == "fork")
            {
                int join = (int)Arguments[i].X;
                if (join <= i || join > end) throw new FormatException("invalid graph join");
                var tasks = new List<AsyncTask>();
                for (int arm = i + 1; arm < join;)
                {
                    int next = (int)Arguments[arm].X;
                    if (Operations[arm] != "arm" || next <= arm || next > join)
                        throw new FormatException("invalid graph arm");
                    tasks.Add(RunChain(frame, tree, scene, arm + 1, next, depth + 1));
                    arm = next;
                }
                await AsyncTask.WhenAll(tasks);
                i = join - 1;
            }
            else if (op is "time.delay" or "time.delayobj")
            {
                int guard = Operands[i * 4 + 1];
                if (guard != -1 && (guard < 0 || guard >= i || ResolveSlot(frame, guard, 0) is not Vector4 active || active.X == 0))
                    continue;
                int duration = Operands[i * 4];
                if (duration < 0 || duration >= i || ResolveSlot(frame, duration, 0) is not Vector4 seconds)
                    throw new OperationCanceledException();
                Node? target = frame.Targets[i];
                if (op == "time.delayobj" && !Live(target)) throw new OperationCanceledException();
                await Wait(tree, scene, target, seconds.X);
            }
            else if (op is "write" or "branch" or "assign" or "merge")
                ResolveSlot(frame, i, 0);
        }
    }

    private async AsyncTask RunDelayed(SceneTree tree)
    {
        ++_pending;
        try
        {
            var frame = new Invocation(_frame.Targets) { Delta = Delta };
            await RunChain(frame, tree, tree.CurrentScene, 0, frame.Targets.Length, 0);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { GD.PushError(error.ToString()); }
        finally { --_pending; }
    }

    /// <summary>Dispatches stopped by the synchronous loop budget. Earlier writes are retained.</summary>
    public int LoopLimitCount { get; private set; }

    private bool RunBlock(Invocation frame, int first, int end, int depth, ref int remaining)
    {
        if (depth > 64) return false;
        for (int i = first; i < end; ++i)
        {
            string op = Operations[i];
            if (op is "write" or "branch" or "assign" or "merge")
                ResolveSlot(frame, i, 0);
            if (op is not ("while" or "forrange" or "foreach")) continue;

            // A header precedes two iteration registers and a register per local.
            // Only the expression slots after these are reset on each iteration.
            int stop = (int)Arguments[i].X, body = (int)Arguments[i].Y, condition = (int)Arguments[i].Z;
            int carry = i + 3;
            if (body < carry || body > stop || stop > end) return false;
            for (int slot = carry; slot < body; ++slot)
            {
                int initial = Operands[slot * 4];
                if (initial < 0 || initial >= i || ResolveSlot(frame, initial, 0) is not Vector4 value) return false;
                Set(slot, value);
            }
            int guard = Operands[i * 4];
            if (guard != -1 && (guard < 0 || guard >= i || ResolveSlot(frame, guard, 0) is not Vector4 active || active.X == 0))
            {
                i = stop - 1;
                continue;
            }

            int count = int.MaxValue, start = 0, increment = 1;
            if (op == "forrange")
            {
                if (Parameter(1) is not int length || Parameter(2) is not int from || Parameter(3) is not int step)
                    return false;
                count = length;
                start = from;
                increment = step;
            }
            else if (op == "foreach")
            {
                count = Operands[i * 4 + 1];
                start = Operands[i * 4 + 2];
                if (count < 0 || start < 0 || count > i - start) return false;
            }
            else if (condition < 0 || condition >= stop) return false;

            for (int index = 0; index < count; ++index)
            {
                Array.Clear(frame.Evaluated, body, stop - body);
                if (op == "while" && (ResolveSlot(frame, condition, 0) is not Vector4 test || test.X == 0)) break;
                if (remaining-- <= 0)
                {
                    ++LoopLimitCount;
                    return false;
                }
                Set(i + 1, op == "foreach" ? Arguments[start + index] : Integer(unchecked(start + index * increment)));
                Set(i + 2, Integer(index));
                if (!RunBlock(frame, body, stop, depth + 1, ref remaining)) return false;
                // Every assignment's merge has already been evaluated, so updating
                // one carried value cannot change another's result retroactively.
                for (int slot = carry; slot < body; ++slot)
                {
                    int result = Operands[slot * 4 + 1];
                    if (result < carry || result >= stop || !frame.Evaluated[result] || !frame.Valid[result]) return false;
                    Set(slot, frame.Values[result]);
                }
            }
            i = stop - 1;

            int? Parameter(int port)
            {
                int source = Operands[i * 4 + port];
                return source >= 0 && source < i && ResolveSlot(frame, source, 0) is Vector4 number ? IntValue(number) : null;
            }
        }
        return true;

        void Set(int slot, Vector4 value)
        {
            frame.Evaluated[slot] = frame.Valid[slot] = true;
            frame.Values[slot] = value;
        }
    }

    private void RunExpressions()
    {
        if (Operands.Length != _frame.Targets.Length * 4) return;
        if (_tree != null)
        {
            // Bound the suspended state of per-frame events with long waits.
            if (_pending >= 256) { ++DroppedExecutionCount; return; }
            _ = RunDelayed(_tree);
        }
        else
        {
            Array.Clear(_frame.Evaluated);
            _frame.Delta = Delta;
            int remaining = 1024;
            RunBlock(_frame, 0, _frame.Targets.Length, 0, ref remaining);
        }
        ExecutionCount++;
    }

    private void Dispatch(string name)
    {
        if (EventName != name || _frame.Targets.Length == 0) return;
        int count = _frame.Targets.Length;
        if (Operations.Length != count || Properties.Length != count || Arguments.Length != count) return;
        if (Operands.Length != 0) { RunExpressions(); return; }
        // Previously packed scenes store one direct write per target.
        if (Sources.Length != count) return;
        for (int i = 0; i < count; ++i)
        {
            int source = Sources[i];
            if (source < 0 || source > i) return;
            Vector4 v = _frame.Values[i] = source == i ? Evaluate(Operations[i], Arguments[i]) : _frame.Values[source];
            if (_frame.Targets[i] is not Node3D target || !IsInstanceValid(target) || target.IsQueuedForDeletion()) continue;
            switch (Properties[i])
            {
                case "LocalRotation": target.Quaternion = new Quaternion(v.X, v.Y, v.Z, v.W); break;
                case "LocalPosition": target.Position = new Vector3(v.X, v.Y, v.Z); break;
                case "LocalScale": target.Scale = new Vector3(v.X, v.Y, v.Z); break;
                case "Tint" when target is MeshInstance3D mesh: Tint(mesh, new Color(v.X, v.Y, v.Z, v.W)); break;
                case "LightColor" when target is Light3D light: light.LightColor = new Color(v.X, v.Y, v.Z, v.W); break;
                case "FieldOfView" when target is Camera3D camera: camera.Fov = Math.Clamp(v.X, 1, 179); break;
            }
        }
        ExecutionCount++;
    }
}

public sealed partial class SboxScene
{
    static readonly string[] GraphEvents = ["OnComponentEnabled", "OnComponentStart", "OnComponentUpdate",
        "OnComponentFixedUpdate", "OnComponentDisabled", "OnComponentDestroy"];
    readonly List<(Node3D Owner, string Event, JsonElement Graph)> _graphs = new();

    void CollectGraphs(Node3D owner, JsonElement component)
    {
        foreach (string key in GraphEvents)
            if (component.TryGetProperty(key, out var graph) && graph.ValueKind == JsonValueKind.Object)
                _graphs.Add((owner, key, graph));
    }

    void BindGraphs()
    {
        foreach (var (owner, name, graph) in _graphs)
        {
            try { CompileGraph(owner, name, graph); }
            catch (Exception e) when (e is FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
            {
                Warnings.Add($"Skipped ActionGraph {name} on {owner.Name}: {e.Message}");
            }
        }
        _graphs.Clear();
    }

    static bool GraphType(Node node, string type) => type switch
    {
        "Sandbox.GameObject" or "Sandbox.GameTransform" => node is Node3D,
        "Sandbox.ModelRenderer" => node is MeshInstance3D,
        "Sandbox.SpriteRenderer" => node is SpriteRenderer,
        "Sandbox.Rigidbody" => node is RigidBody3D,
        "Sandbox.Light" => node is Light3D,
        "Sandbox.PointLight" => node is OmniLight3D,
        "Sandbox.SpotLight" => node is SpotLight3D,
        "Sandbox.DirectionalLight" => node is DirectionalLight3D,
        "Sandbox.CameraComponent" => node is Camera3D,
        _ => false
    };

    void CompileGraph(Node3D owner, string name, JsonElement graph)
    {
        if (graph.GetProperty("__version").GetInt32() != 9) throw new FormatException("unsupported graph version");
        var locals = new Dictionary<string, (int Slot, string Kind)>(StringComparer.Ordinal);
        var nodes = new Dictionary<int, JsonElement>();
        var links = new Dictionary<(int, string), (int Id, string Port)>();
        var literals = new Dictionary<(int, string), JsonElement>();
        var iteration = new Dictionary<(int, string), (int Slot, string Kind)>();
        var flow = new Dictionary<(int, string), List<int>>();
        var flowInputs = new HashSet<int>();
        var used = new HashSet<(int, string)>();
        int input = -1;
        foreach (var n in graph.GetProperty("Nodes").EnumerateArray())
        {
            int id = n.GetProperty("Id").GetInt32();
            if (id < 0 || nodes.Count >= 256 || !nodes.TryAdd(id, n)) throw new FormatException("invalid node ID or count");
            string kind = Text(n, "Type");
            if (kind == "input" && input < 0) input = id;
            else if (kind is not ("property" or "scene.get" or "scene.ref" or "rotation.random" or "random.color" or "random.float"
                or "random.chance" or "const.vec3" or "const.bool" or "const.rotation" or "const.color" or "const.float"
                or "geom.cross" or "geom.dot" or "geom.dist" or "geom.movetowards" or "geom.lerp" or "geom.slerp"
                or "vec3.new" or "vec3.random" or "random.vector3" or "color.new" or "rotation.from" or "rotation.lookat"
                or "rotation.fromaxis" or "rotation.diff" or "time.delta" or "time.delay" or "time.delayobj" or "input.down" or "input.pressed"
                or "input.released" or "input.analog.move" or "if" or "all" or "while" or "forrange" or "foreach" or "const" or "comment" or "var" or "const.int32"
                or "op.conditional" or "op.andalso" or "op.orelse" or "op.not" or "op.and" or "op.or" or "op.exclusiveor"
                or "op.equal" or "op.notequal" or "op.greaterthan" or "op.greaterthanorequal" or "op.lessthan" or "op.lessthanorequal"
                or "op.unaryplus" or "op.negate" or "op.add" or "op.subtract" or "op.multiply" or "op.divide" or "op.modulo"
                or "math.abs" or "math.sign" or "math.sqrt" or "math.sin" or "math.cos" or "math.tan" or "math.atan"
                or "math.atan2" or "math.min" or "math.max" or "math.clamp"))
                throw new FormatException($"unsupported node {kind}");
        }
        if (input < 0) throw new FormatException("missing input");
        foreach (var link in graph.GetProperty("Links").EnumerateArray())
        {
            int to = link.GetProperty("DstId").GetInt32();
            string src = Text(link, "SrcName"), dst = Text(link, "DstName");
            if (links.Count >= 1024 || !nodes.ContainsKey(to)) throw new FormatException("invalid link destination");
            if (link.TryGetProperty("Value", out var literal))
            {
                if (link.TryGetProperty("SrcId", out _) || link.TryGetProperty("VarName", out _) ||
                    src.Length != 0 || dst == "_signal" || !links.TryAdd((to, dst), (-2, "")))
                    throw new FormatException("invalid or duplicate literal link");
                literals.Add((to, dst), literal);
                continue;
            }
            if (link.TryGetProperty("VarName", out var variable))
            {
                if (link.TryGetProperty("SrcId", out _) || src.Length != 0 || dst == "_signal" ||
                    !links.TryAdd((to, dst), (-1, variable.GetString() ?? "")))
                    throw new FormatException("invalid or duplicate variable link");
                continue;
            }
            int from = link.GetProperty("SrcId").GetInt32();
            if (!nodes.ContainsKey(from) ||
                !links.TryAdd((to, dst), (from, src))) throw new FormatException("invalid or duplicate link");
            if (dst == "_signal")
            {
                // Follow only consumes outputs declared by this control node. The final
                // reachability check rejects unknown ports, orphan branches and cycles.
                if (!flow.TryGetValue((from, src), out var list)) flow.Add((from, src), list = new());
                list.Add(to);
                flowInputs.Add(to);
            }
            else if (src is not ("_target" or "_result" or "body.value" or "body.index"))
                throw new FormatException($"unsupported ports {src} to {dst}");
        }
        JsonElement Default(int id, string port) => graph.TryGetProperty("Defaults", out var values) &&
            values.TryGetProperty("$" + id + "." + port, out var value) ? value : default;
        Node Target(int id, string port, int depth = 0)
        {
            if (depth > 32 || !links.TryGetValue((id, port), out var endpoint))
                throw new FormatException("missing or cyclic target");
            used.Add((id, port));
            if (endpoint == (input, "_target")) return owner;
            if (endpoint.Port != "_result") throw new FormatException("invalid target output");
            int source = endpoint.Id;
            var n = nodes[source];
            switch (Text(n, "Type"))
            {
                case "scene.ref":
                    return ResolveReference(Default(source, "component")) ?? ResolveReference(Default(source, "go"))
                        ?? throw new FormatException("unresolved scene reference");
                case "scene.get":
                    string type = Text(n.GetProperty("Properties"), "T");
                    var parent = Target(source, "_this", depth + 1);
                    foreach (Node child in parent.GetChildren())
                        if (GraphType(child, type)) return child;
                    throw new FormatException($"missing {type}");
                case "property":
                    var p = n.GetProperty("Properties");
                    if (Text(p, "_type") == "Sandbox.GameObject" && Text(p, "_name") == "Transform")
                        return Target(source, "_target", depth + 1);
                    break;
            }
            throw new FormatException("unsupported target");
        }
        var paths = new List<string>();
        var properties = new List<string>();
        var operations = new List<string>();
        var args = new List<Vector4>();
        var operands = new List<int>();
        var shared = new Dictionary<int, (int Slot, string Kind)>();
        var visiting = new HashSet<int>();
        var visited = new HashSet<int>();

        int Emit(string operation, int a = -1, int b = -1, int c = -1, int d = -1,
            Vector4 literal = default, Node? target = null, string key = "")
        {
            if (paths.Count >= 1280 || !literal.IsFinite()) throw new FormatException("invalid graph size or value");
            paths.Add(target == null ? "" : owner.GetPathTo(target).ToString());
            properties.Add(key);
            operations.Add(operation);
            args.Add(literal);
            operands.AddRange([a, b, c, d]);
            return paths.Count - 1;
        }

        (Node Target, string Key, string Kind) Member(int id)
        {
            var spec = nodes[id].GetProperty("Properties");
            string type = Text(spec, "_type"), key = Text(spec, "_name");
            var target = Target(id, "_target");
            if (!GraphType(target, type)) throw new FormatException($"target does not match {type}");
            if (type == "Sandbox.GameTransform" && key is "Position" or "Rotation" or "Scale") key = "World" + key;
            string kind = (type, key) switch
            {
                ("Sandbox.GameTransform" or "Sandbox.GameObject", "LocalRotation" or "WorldRotation") => "rotation",
                ("Sandbox.GameTransform" or "Sandbox.GameObject", "LocalPosition" or "WorldPosition" or "LocalScale" or "WorldScale") => "vec3",
                ("Sandbox.ModelRenderer", "Tint") or ("Sandbox.SpriteRenderer", "Color") => "color",
                ("Sandbox.SpriteRenderer", "PlaybackSpeed") or ("Sandbox.CameraComponent", "FieldOfView") => "float",
                ("Sandbox.Rigidbody", "Velocity" or "AngularVelocity") => "vec3",
                ("Sandbox.Rigidbody", "GravityScale") => "float",
                ("Sandbox.Light" or "Sandbox.DirectionalLight" or "Sandbox.PointLight" or "Sandbox.SpotLight", "LightColor") => "color",
                ("Sandbox.Light" or "Sandbox.DirectionalLight" or "Sandbox.PointLight" or "Sandbox.SpotLight", "Shadows") => "bool",
                ("Sandbox.Light" or "Sandbox.DirectionalLight" or "Sandbox.PointLight" or "Sandbox.SpotLight", "Intensity") => "float",
                ("Sandbox.PointLight" or "Sandbox.SpotLight", "Radius") => "float",
                _ => throw new FormatException($"unsupported property {type}.{key}")
            };
            return (target, key, kind);
        }

        int Literal(JsonElement element, string kind)
        {
            Vector4 value;
            if (kind == "int") value = ActionGraph.Integer(element.GetInt32());
            else if (kind == "float") value = new Vector4(element.GetSingle(), 0, 0, 0);
            else if (kind == "bool") value = new Vector4(element.GetBoolean() ? 1 : 0, 0, 0, 0);
            else
            {
                var v = Values(element.GetString() ?? "", kind == "vec3" ? 3 : 4);
                value = new Vector4(v[0], v[1], v[2], kind == "vec3" ? 0 : v[3]);
                if (kind == "rotation")
                {
                    if (value.LengthSquared() < 1e-12f || !float.IsFinite(value.LengthSquared())) throw new FormatException("bad rotation");
                    value = value.Normalized();
                }
            }
            return Emit("constant", literal: value);
        }

        // The default library loader prefixes identifiers with "assembly/".
        static string ValueKind(string type) => type[(type.IndexOf('/') + 1)..] switch
        {
            "System.Single" => "float",
            "System.Int32" => "int",
            "System.Boolean" => "bool",
            "Vector3" => "vec3",
            "Color" => "color",
            "Rotation" => "rotation",
            _ => throw new FormatException($"unsupported value type {type}")
        };

        // Variables in v9 are invocation-local. Compile each assignment into a new
        // slot so defaults restart on every dispatch, including in packed copies.
        if (graph.TryGetProperty("Variables", out var declarations))
        {
            foreach (var declaration in declarations.EnumerateArray())
            {
                string variable = Text(declaration, "Name");
                if (string.IsNullOrWhiteSpace(variable) || locals.Count >= 256 || locals.ContainsKey(variable))
                    throw new FormatException("invalid variable name or count");
                string type = Text(declaration, "Type");
                string kind = ValueKind(type);
                int initial = declaration.TryGetProperty("Default", out var value) && value.ValueKind != JsonValueKind.Null
                    ? Literal(value, kind)
                    : Emit("constant", literal: kind == "rotation" ? new Vector4(0, 0, 0, 1) : Vector4.Zero);
                locals.Add(variable, (initial, kind));
            }
        }

        // A VarName link and an explicit getter both read the current version.
        // Only expressions that transitively use a changed variable need recompiling.
        var readers = new Dictionary<string, List<int>>();
        var consumers = new Dictionary<int, List<int>>();
        void RegisterRead(string variable, int id)
        {
            if (!locals.ContainsKey(variable)) throw new FormatException($"undeclared variable {variable}");
            if (!readers.TryGetValue(variable, out var list)) readers[variable] = list = new();
            list.Add(id);
        }
        foreach (var (id, node) in nodes)
        {
            if (Text(node, "Type") != "var") continue;
            var spec = node.GetProperty("Properties");
            string variable = Text(spec, "_var");
            bool assigned = spec.TryGetProperty("_kind", out var mode) && mode.ValueKind != JsonValueKind.Null;
            if (assigned != flowInputs.Contains(id) || !locals.ContainsKey(variable))
                throw new FormatException($"invalid variable accessor {variable}");
            if (!assigned) RegisterRead(variable, id);
        }
        foreach (var ((destination, port), link) in links)
        {
            if (link.Id == -1) RegisterRead(link.Port, destination);
            else if (port != "_signal" && locals.Count != 0)
            {
                if (!consumers.TryGetValue(link.Id, out var list)) consumers[link.Id] = list = new();
                list.Add(destination);
            }
        }
        void RefreshReaders(string variable)
        {
            if (!readers.TryGetValue(variable, out var direct)) return;
            var pending = new Queue<int>(direct);
            while (pending.TryDequeue(out int id))
            {
                // Action results are snapshots, not getters.
                if (flowInputs.Contains(id) || !shared.Remove(id)) continue;
                if (consumers.TryGetValue(id, out var next))
                    foreach (int consumer in next) pending.Enqueue(consumer);
            }
        }
        int Use((int Slot, string Kind) binding, string kind)
        {
            if (binding.Kind == kind) return binding.Slot;
            if (binding.Kind == "int" && kind == "float") return Emit("int.float", binding.Slot);
            throw new FormatException($"expected {kind}, received {binding.Kind}");
        }

        // Version 9 equality has no type parameter. These comparisons accept scalar
        // numbers or booleans, with the second operand checked against the first.
        string ComparisonKind(int id, string port)
        {
            if (!links.TryGetValue((id, port), out var link))
                return Default(id, port).ValueKind is JsonValueKind.True or JsonValueKind.False ? "bool" : "float";
            if (link.Id == -2) return literals[(id, port)].ValueKind is JsonValueKind.True or JsonValueKind.False ? "bool" : "float";
            if (link.Id == -1) return locals[link.Port].Kind;
            if (iteration.TryGetValue(link, out var binding)) return binding.Kind;
            var node = nodes[link.Id];
            return Text(node, "Type") switch
            {
                "var" => locals[Text(node.GetProperty("Properties"), "_var")].Kind,
                "const.int32" => "int",
                "property" => Member(link.Id).Kind,
                "input.down" or "input.pressed" or "input.released" or "const.bool" or "random.chance"
                    or "op.not" or "op.and" or "op.or" or "op.exclusiveor" or "op.andalso" or "op.orelse"
                    or "op.equal" or "op.notequal" or "op.greaterthan" or "op.greaterthanorequal"
                    or "op.lessthan" or "op.lessthanorequal" => "bool",
                "const" when node.GetProperty("Properties").GetProperty("_value").ValueKind
                    is JsonValueKind.True or JsonValueKind.False => "bool",
                _ => "float"
            };
        }

        int Argument(int id, string port, string kind, Vector4? fallback = null)
        {
            if (!links.TryGetValue((id, port), out var link))
            {
                var element = Default(id, port);
                if (element.ValueKind != JsonValueKind.Undefined) return Literal(element, kind);
                if (fallback is Vector4 value) return Emit("constant", literal: value);
                throw new FormatException($"missing {port} at node {id}");
            }
            used.Add((id, port));
            if (link.Id == -2) return Literal(literals[(id, port)], kind);
            if (link.Id == -1) return Use(locals[link.Port], kind);
            if (iteration.TryGetValue(link, out var elementBinding)) return Use(elementBinding, kind);
            if (link.Port != "_result") throw new FormatException("invalid expression output");
            int source = link.Id;
            if (shared.TryGetValue(source, out var prior)) return Use(prior, kind);
            var n = nodes[source];
            string op = Text(n, "Type");
            if (op == "var")
            {
                if (flowInputs.Contains(source)) throw new FormatException("variable assignment result used before assignment");
                var local = locals[Text(n.GetProperty("Properties"), "_var")];
                shared.Add(source, local);
                return Use(local, kind);
            }
            if (op == "const.int32")
            {
                var constant = (Literal(n.GetProperty("Properties").GetProperty("value"), "int"), "int");
                shared.Add(source, constant);
                return Use(constant, kind);
            }
            if (visiting.Count >= 64 || !visiting.Add(source)) throw new FormatException("cyclic or too deep expression");
            int Arg(string key, string type = "float", Vector4? defaultValue = null) =>
                Argument(source, key, type, defaultValue);
            int slot;
            switch (op)
            {
                case "const":
                    slot = Literal(n.GetProperty("Properties").GetProperty("_value"), kind);
                    break;
                case "op.conditional":
                    slot = Emit(op, Arg("x", "bool"), Arg("a", kind), Arg("b", kind));
                    break;
                case "op.not" when kind == "bool":
                    slot = Emit(op, Arg("a", "bool"));
                    break;
                case "op.andalso" or "op.orelse" or "op.and" or "op.or" or "op.exclusiveor" when kind == "bool":
                    slot = Emit(op, Arg("a", "bool"), Arg("b", "bool"));
                    break;
                case "op.equal" or "op.notequal" when kind == "bool":
                    string comparable = ComparisonKind(source, "a");
                    if (comparable is not ("bool" or "float" or "int")) throw new FormatException("expected scalar comparison");
                    slot = Emit(op, Arg("a", comparable), Arg("b", comparable));
                    break;
                case "op.greaterthan" or "op.greaterthanorequal" or "op.lessthan" or "op.lessthanorequal" when kind == "bool":
                    slot = ComparisonKind(source, "a") == "int"
                        ? Emit("int." + op[3..], Arg("a", "int"), Arg("b", "int")) : Emit(op, Arg("a"), Arg("b"));
                    break;
                case "op.add" or "op.subtract" or "op.multiply" or "op.divide" when kind == "int":
                    slot = Emit("int." + op[3..], Arg("a", kind), Arg("b", kind));
                    break;
                case "op.add" or "op.subtract" or "op.multiply" or "op.divide" or "op.modulo" or "math.min" or "math.max"
                    when kind == "float":
                    slot = Emit(op, Arg("a"), Arg("b"));
                    break;
                case "op.unaryplus" or "op.negate" when kind == "float":
                    slot = Emit(op, Arg("a"));
                    break;
                case "math.abs" or "math.sign" or "math.sqrt" or "math.sin" or "math.cos" or "math.tan" or "math.atan"
                    when kind == "float":
                    slot = Emit(op, Arg("x"));
                    break;
                case "math.atan2" when kind == "float":
                    slot = Emit(op, Arg("y"), Arg("x"));
                    break;
                case "math.clamp" when kind == "float":
                    slot = Emit(op, Arg("value"), Arg("min"), Arg("max"));
                    break;
                case "property":
                    var member = Member(source);
                    if (member.Kind != kind || flowInputs.Contains(source)) throw new FormatException("invalid property getter");
                    slot = Emit("read", target: member.Target, key: member.Key);
                    break;
                case "const.float" or "const.bool" or "const.vec3" or "const.color" or "const.rotation" when op == "const." + kind:
                    slot = Literal(n.GetProperty("Properties").GetProperty("value"), kind);
                    break;
                case "random.color" when kind == "color":
                    var color = new Vector4(1, 1, 0, 0);
                    if (n.TryGetProperty("Properties", out var settings))
                        color = new Vector4(Math.Clamp(Number(settings, "saturation", 1), 0, 1),
                            Math.Clamp(Number(settings, "lightness", 1), 0, 1), 0, 0);
                    slot = Emit(op, literal: color);
                    break;
                case "random.float" when kind == "float":
                    slot = Emit(op, Arg("min", "float", Vector4.Zero), Arg("max", "float", Vector4.One));
                    break;
                case "random.chance" when kind == "bool":
                    slot = Emit(op, Arg("probability", "float", Vector4.One * 0.5f));
                    break;
                case "input.pressed" or "input.released" or "input.down" when kind == "bool":
                    var action = Default(source, "action").GetString();
                    if (string.IsNullOrWhiteSpace(action)) throw new FormatException("missing input action");
                    slot = Emit(op, key: action);
                    break;
                case "time.delta" when kind == "float":
                case "rotation.random" when kind == "rotation":
                case "input.analog.move" when kind == "vec3":
                case "vec3.random" or "random.vector3" when kind == "vec3":
                    slot = Emit(op == "random.vector3" ? "vec3.random" : op);
                    break;
                case "vec3.new" when kind == "vec3":
                    slot = Emit(op, Arg("x"), Arg("y"), Arg("z"));
                    break;
                case "color.new" when kind == "color":
                    slot = Emit(op, Arg("r"), Arg("g"), Arg("b"), Arg("a", "float", Vector4.One));
                    break;
                case "geom.cross" when kind == "vec3":
                case "geom.dot" or "geom.dist" when kind == "float":
                    slot = Emit(op, Arg("a", "vec3"), Arg("b", "vec3"));
                    break;
                case "geom.movetowards" when kind == "vec3":
                    slot = Emit(op, Arg("current", kind), Arg("target", kind), Arg("maxDistanceDelta"));
                    break;
                case "geom.lerp" when kind is "rotation" or "vec3" or "color":
                case "geom.slerp" when kind == "rotation":
                    slot = Emit(op == "geom.lerp" && kind == "rotation" ? "rotation.lerp" : op,
                        Arg("a", kind), Arg("b", kind), Arg(op == "geom.lerp" ? "frac" : "amount"),
                        Arg(kind == "color" ? "clamped" : "clamp", "bool", Vector4.One));
                    break;
                case "rotation.from" when kind == "rotation":
                    slot = Emit(op, Arg("pitch"), Arg("yaw"), Arg("roll"));
                    break;
                case "rotation.fromaxis" when kind == "rotation":
                    slot = Emit(op, Arg("axis", "vec3"), Arg("degrees"));
                    break;
                case "rotation.diff" when kind == "rotation":
                    slot = Emit(op, Arg("from", kind), Arg("to", kind));
                    break;
                case "rotation.lookat" when kind == "rotation":
                    slot = Emit(op, Arg("forward", "vec3"), Arg("up", "vec3", new Vector4(0, 0, 1, 0)));
                    break;
                default: throw new FormatException($"unexpected {op} for {kind}");
            }
            visiting.Remove(source);
            shared.Add(source, (slot, kind));
            return slot;
        }

        int Assignment(int id, string kind, int previous, int assignment)
        {
            if (assignment == 0) return Argument(id, "_value", kind);
            string operation = assignment switch
            {
                1 or 5 => "add",
                2 or 6 => "subtract",
                3 => "multiply",
                4 => "divide",
                _ => throw new FormatException("invalid assignment kind")
            };
            string prefix = kind switch
            {
                "float" => "op.",
                "int" => "int.",
                "vec3" or "color" when assignment is 1 or 2 => "vector.",
                _ => throw new FormatException($"unsupported compound assignment for {kind}")
            };
            int operand = assignment is 5 or 6
                ? Emit("constant", literal: ActionGraph.Integer(1))
                : Argument(id, "_value", kind);
            return Emit(prefix + operation, previous, operand);
        }

        bool asynchronous = nodes.Values.Any(node => Text(node, "Type") is "time.delay" or "time.delayobj");
        // Keep computed getters inside their evaluation scope. A setter result from
        // outside a loop remains a snapshot; a body's results cannot escape the loop.
        void ResetExpressions(int limit)
        {
            foreach (int key in shared.Keys.ToArray())
                if (!flowInputs.Contains(key) || shared[key].Slot >= limit) shared.Remove(key);
        }

        void CompileLoop(int id, int guard, int nesting)
        {
            if (asynchronous) throw new FormatException("loops with delays are unsupported");
            string op = Text(nodes[id], "Type");
            int a = -1, b = -1, c = -1;
            string kind = "int";
            if (op == "forrange")
            {
                a = Argument(id, "count", "int");
                b = Argument(id, "start", "int", ActionGraph.Integer(0));
                c = Argument(id, "increment", "int", ActionGraph.Integer(1));
            }
            else if (op == "foreach")
            {
                kind = ValueKind(Text(nodes[id].GetProperty("Properties"), "T"));
                var values = Default(id, "enumerable");
                if (links.TryGetValue((id, "enumerable"), out var link))
                {
                    if (link.Id != -2) throw new FormatException("expected a literal foreach array");
                    used.Add((id, "enumerable"));
                    values = literals[(id, "enumerable")];
                }
                if (values.ValueKind != JsonValueKind.Array) throw new FormatException("invalid foreach array");
                a = values.GetArrayLength();
                b = operations.Count;
                foreach (var item in values.EnumerateArray()) Literal(item, kind);
            }
            int header = Emit(op, guard, a, b, c);
            int value = Emit("loop.value");
            int index = Emit("loop.index");
            var carry = new Dictionary<string, (int Slot, string Kind)>();
            foreach (var (name, local) in locals)
                carry.Add(name, (Emit("loop.local", local.Slot), local.Kind));
            foreach (var (name, local) in carry) locals[name] = local;
            int body = operations.Count;
            ResetExpressions(header);
            int condition = op == "while" ? Argument(id, "condition", "bool") : -1;
            if (op != "while") iteration.Add((id, "body.value"), (value, kind));
            if (op == "foreach") iteration.Add((id, "body.index"), (index, "int"));
            Follow(id, "body", -1, nesting + 1);
            iteration.Remove((id, "body.value"));
            iteration.Remove((id, "body.index"));
            foreach (var (name, local) in carry)
            {
                operands[local.Slot * 4 + 1] = locals[name].Slot;
                locals[name] = local;
            }
            ResetExpressions(header);
            args[header] = new Vector4(operations.Count, body, condition, 0);
        }

        void Follow(int current, string port = "_signal", int guard = -1, int nesting = 0)
        {
            if (flow.TryGetValue((current, port), out var next)) FanOut(next, guard, nesting);
        }

        void FanOut(List<int> next, int guard, int nesting)
        {
            if (nesting > 64) throw new FormatException("too many nested branches");
            int fork = asynchronous && next.Count > 1 ? Emit("fork") : -1;
            if (fork >= 0 && ++nesting > 64) throw new FormatException("too many nested forks");
            foreach (int id in next)
            {
                int arm = fork >= 0 ? Emit("arm") : -1;
                if (!visited.Add(id)) throw new FormatException("cyclic signal path");
                switch (Text(nodes[id], "Type"))
                {
                    case "while":
                    case "forrange":
                    case "foreach":
                        CompileLoop(id, guard, nesting);
                        break;
                    case "time.delay":
                    case "time.delayobj":
                        if (Default(id, "ct").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                            throw new FormatException("custom delay cancellation token");
                        string delay = Text(nodes[id], "Type");
                        Node? target = delay == "time.delayobj" ? Target(id, "target") : null;
                        Emit(delay, Argument(id, "seconds", "float"), guard, target: target);
                        break;
                    case "var":
                        var accessor = nodes[id].GetProperty("Properties");
                        string variable = Text(accessor, "_var");
                        var local = locals[variable];
                        int expression = Assignment(id, local.Kind, local.Slot, accessor.GetProperty("_kind").GetInt32());
                        int assigned = Emit("assign", expression, guard);
                        shared.Add(id, (assigned, local.Kind));
                        locals[variable] = (Emit("merge", local.Slot, assigned), local.Kind);
                        RefreshReaders(variable);
                        break;
                    case "property":
                        var member = Member(id);
                        var spec = nodes[id].GetProperty("Properties");
                        int assignment = spec.TryGetProperty("_kind", out var mode) && mode.ValueKind != JsonValueKind.Null
                            ? mode.GetInt32() : 0;
                        int old = assignment == 0 ? -1 : Emit("read", target: member.Target, key: member.Key);
                        int value = Assignment(id, member.Kind, old, assignment);
                        int written = Emit("write", value, guard, target: member.Target, key: member.Key);
                        shared.Add(id, (written, member.Kind));
                        break;
                    case "if":
                        int condition = Emit("branch", Argument(id, "condition", "bool"), guard);
                        Follow(id, "true", condition, nesting + 1);
                        Follow(id, "false", Emit("op.not", condition), nesting + 1);
                        break;
                    case "all":
                        int count = nodes[id].GetProperty("Properties").GetProperty("count").GetInt32();
                        if (count is < 0 or > 256) throw new FormatException("invalid all output count");
                        var bodies = new List<int>();
                        for (int body = 0; body < count; ++body)
                            if (flow.TryGetValue((id, $"body.{body}"), out var destinations)) bodies.AddRange(destinations);
                        FanOut(bodies, guard, nesting + 1);
                        break;
                    default: throw new FormatException("invalid signal path");
                }
                Follow(id, "_signal", guard, nesting);
                if (arm < 0) continue;
                args[arm] = new Vector4(operations.Count, 0, 0, 0);
                // A lazy dependency on a sibling setter could execute it before its
                // delay elapsed. Only permit data shared between independent arms.
                var seen = new HashSet<int>();
                void CheckDependency(int slot)
                {
                    if (slot <= fork || !seen.Add(slot)) return;
                    if (slot < arm && operations[slot] is "assign" or "write" or "merge")
                        throw new FormatException("cross-arm dependency in asynchronous graph");
                    for (int k = 0; k < 4; ++k) CheckDependency(operands[slot * 4 + k]);
                }
                for (int j = arm + 1; j < operations.Count; ++j) CheckDependency(j);
            }
            if (fork >= 0) args[fork] = new Vector4(operations.Count, 0, 0, 0);
        }
        Follow(input);
        if (visited.Count == 0 || visited.Count != flowInputs.Count || used.Count + visited.Count != links.Count)
            throw new FormatException("missing or disconnected signal or data path");
        var component = new ActionGraph
        {
            Name = name, EventName = name, Targets = paths.ToArray(), Properties = properties.ToArray(),
            Operations = operations.ToArray(), Arguments = args.ToArray(), Operands = operands.ToArray()
        };
        owner.AddChild(component, true);
        component.Owner = Root;
    }
}
