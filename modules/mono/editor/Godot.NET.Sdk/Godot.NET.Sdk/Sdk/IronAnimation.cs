// Adapted from Facepunch Studios' s&box 41ce7bed (MIT), Copyright (c) 2025 Facepunch Studios Ltd.
// Resources/Animation/Runtime/{AnimationAccessor,GraphParameters,GraphParameters.Serialization}.cs
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Iron.Gameplay;

/// <summary>Authored control parameters from a text KV3 .vanmgrph. Pose evaluation uses a converted AnimationTree.</summary>
public sealed class SboxAnimationGraph
{
    internal record Definition(object Initial, bool AutoReset, string[]? Options);
    internal readonly Dictionary<string, Definition> Controls = new(StringComparer.OrdinalIgnoreCase);
    public IEnumerable<string> Names => Controls.Keys;
    private SboxAnimationGraph() { }
    private JsonArray? nodes;
    private readonly Dictionary<uint, string> controlIds = new();

    // Compile only supported paths reaching the output. Never silently strip an unrecognized pose modifier.
    internal AnimationTree? Compile(AnimationPlayer player, Node3D rig, out string reason)
    {
        reason = "";
        if (nodes == null) { reason = "no pose nodes"; return null; }
        try
        {
            var table = new Dictionary<uint, JsonObject>();
            JsonObject? root = null;
            foreach (var entry in nodes)
            {
                if (entry?["value"] is not JsonObject node || entry["key"]?["m_id"] is not JsonNode id ||
                    !table.TryAdd(id.GetValue<uint>(), node)) throw new FormatException("invalid node ID");
                if (Type(node) != "CRootAnimNode") continue;
                if (root != null) throw new FormatException("multiple graph outputs");
                root = node;
            }
            if (root == null) throw new FormatException("missing output node");
            JsonObject input = Input(root);
            string? speed = null;
            if (Type(input) == "CSpeedScaleAnimNode")
            {
                speed = Control(input);
                input = Input(input);
            }

            var blend = new AnimationNodeBlendTree();
            string output = "Clip";
            if (Type(input) == "CBlendAnimNode")
            {
                if (input["m_blendValueSource"]?.GetValue<string>() != "Parameter" ||
                    input["m_children"] is not JsonArray children || children.Count is < 2 or > 64)
                    throw new FormatException("expected 2 to 64 parameter blend points");
                output = Control(input);
                var points = new SortedDictionary<float, AnimationNodeAnimation>();
                foreach (var child in children)
                {
                    if (child?["m_blendValue"] is not JsonNode position || !float.IsFinite(position.GetValue<float>()) ||
                        !points.TryAdd(position.GetValue<float>(), Sequence(Input(child)))) throw new FormatException("invalid blend point");
                }
                var space = new AnimationNodeBlendSpace1D();
                space.MinSpace = Math.Min(-1, points.Keys.First());
                space.MaxSpace = points.Keys.Last();
                space.MinSpace = points.Keys.First();
                foreach (var (pos, clip) in points) space.AddBlendPoint(clip, pos, name: $"Point{space.GetBlendPointCount()}");
                blend.AddNode(output, space);
            }
            else blend.AddNode(output, Sequence(input));
            if (speed != null)
            {
                if (string.Equals(speed, output, StringComparison.OrdinalIgnoreCase)) throw new FormatException("duplicate control");
                blend.AddNode(speed, new AnimationNodeTimeScale());
                blend.ConnectNode(speed, 0, output);
                output = speed;
            }
            blend.ConnectNode("output", 0, output);
            var tree = new AnimationTree { Name = "ImportedAnimation", TreeRoot = blend, Active = false };
            rig.AddChild(tree, true);
            tree.AnimPlayer = tree.GetPathTo(player);
            tree.Owner = rig;
            player.Autoplay = "";
            return tree;

            static string Type(JsonObject node) => node["_class"]?.GetValue<string>() ?? "";
            JsonObject Input(JsonNode node)
            {
                if (node["m_inputConnection"]?["m_nodeID"]?["m_id"] is not JsonNode id ||
                    !table.TryGetValue(id.GetValue<uint>(), out var source)) throw new FormatException("unresolved pose input");
                return source;
            }
            string Control(JsonObject node)
            {
                if (node["m_param"]?["m_id"] is not JsonNode id ||
                    !controlIds.TryGetValue(id.GetValue<uint>(), out string? name) ||
                    Controls[name].Initial is not float || name == "output" || name.Length > 128 ||
                    !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) throw new FormatException("invalid pose control");
                return name;
            }
            AnimationNodeAnimation Sequence(JsonObject node)
            {
                if (Type(node) != "CSequenceAnimNode") throw new FormatException($"unsupported pose node {Type(node)}");
                string name = node["m_sequenceName"]?.GetValue<string>() ?? "";
                if (name.Length == 0 || !player.HasAnimation(name)) throw new FormatException($"missing sequence '{name}'");
                float rate = node["m_playbackSpeed"]?.GetValue<float>() ?? 1;
                double length = player.GetAnimation(name).Length / (double)rate;
                if (!double.IsFinite(length) || length < .001 || length > 86400) throw new FormatException("invalid sequence speed");
                return new AnimationNodeAnimation
                {
                    Animation = name, UseCustomTimeline = true, TimelineLength = length, StretchTimeScale = true,
                    LoopMode = node["m_bLoop"]?.GetValue<bool>() == true ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None
                };
            }
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or OverflowException)
        {
            reason = e.Message;
            return null;
        }
    }



    public static SboxAnimationGraph Parse(string kv3)
    {
        var root = ModelReader.Read(kv3);
        if (root["_class"]?.GetValue<string>() != "CAnimationGraph" ||
            root["m_pParameterList"]?["m_Parameters"] is not JsonArray list || list.Count > 4096)
            throw new FormatException("Invalid animation parameter list");
        var graph = new SboxAnimationGraph { nodes = root["m_nodeManager"]?["m_nodes"] as JsonArray };
        foreach (var p in list)
        {
            if (p is not JsonObject item || item["m_name"]?.GetValue<string>() is not { Length: > 0 } name)
                throw new FormatException("Missing animation parameter name");
            var value = item["m_defaultValue"];
            string[]? options = null;
            object initial;
            switch (item["_class"]?.GetValue<string>())
            {
                case "CBoolAnimParameter": initial = item["m_bDefaultValue"]?.GetValue<bool>() ?? false; break;
                case "CFloatAnimParameter": initial = Finite(item["m_fDefaultValue"]); break;
                case "CIntAnimParameter": initial = value?.GetValue<int>() ?? 0; break;
                case "CEnumAnimParameter":
                    options = item["m_enumOptions"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").ToArray();
                    int index = value?.GetValue<int>() ?? 0;
                    if (options == null || index < 0 || index >= options.Length)
                        throw new FormatException($"Invalid enum default for {name}");
                    initial = options[index];
                    break;
                case "CVectorAnimParameter":
                case "CQuaternionAnimParameter":
                    if (value is not JsonArray array) throw new FormatException($"Invalid vector for {name}");
                    initial = Direction(array.Select(Finite).ToArray(), item["_class"]!.GetValue<string>() == "CQuaternionAnimParameter");
                    break;
                default: throw new FormatException($"Unsupported animation parameter {name}");
            }
            if (item["m_id"]?["m_id"] is JsonNode id && !graph.controlIds.TryAdd(id.GetValue<uint>(), name))
                throw new FormatException($"Duplicate control ID for {name}");
            if (!graph.Controls.TryAdd(name, new(initial, item["m_bAutoReset"]?.GetValue<bool>() ?? false, options)))
                throw new FormatException($"Duplicate animation parameter {name}");
        }
        return graph;

        static float Finite(JsonNode? node)
        {
            float n = node?.GetValue<float>() ?? 0;
            return float.IsFinite(n) ? n : throw new FormatException("Invalid animation scalar");
        }
    }

    internal static object Direction(float[] v, bool rotation)
    {
        if (!rotation && v.Length == 3) return new Vector3(-v[1], v[2], -v[0]);
        if (rotation && v.Length == 4)
        {
            var q = new Quaternion(-v[1], v[2], -v[0], v[3]);
            if (q.LengthSquared() > 1e-12f && float.IsFinite(q.LengthSquared())) return q.Normalized();
        }
        throw new FormatException("Invalid animation vector or rotation");
    }
}

public sealed partial class SboxModels
{
    private readonly Dictionary<string, SboxAnimationGraph?> animationGraphs = new();
    public SboxAnimationGraph? ResolveAnimationGraph(string path)
    {
        path = path.Replace('\\', '/');
        if (animationGraphs.TryGetValue(path, out var cached)) return cached;
        animationGraphs[path] = null;
        if (!path.EndsWith(".vanmgrph", StringComparison.OrdinalIgnoreCase) || AssetFile(path) is not { } resolved) return null;
        using var file = Godot.FileAccess.Open(resolved, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() is 0 or > 16 * 1024 * 1024) return null;
        try { return animationGraphs[path] = SboxAnimationGraph.Parse(file.GetAsText()); }
        catch (Exception e) when (e is FormatException or InvalidOperationException or JsonException)
        {
            Warnings.Add($"{path}: {e.Message}");
            return null;
        }
    }
}

public sealed partial class SkinnedModelRenderer
{
    private AnimationAccessor? animationAccessor;
    public AnimationAccessor Animation => animationAccessor ??= new(this);

    public sealed class AnimationAccessor
    {
        private readonly SkinnedModelRenderer owner;
        internal AnimationAccessor(SkinnedModelRenderer renderer) => owner = renderer;
        public AnimationTree? Graph => owner.Graph;
        public bool IsValid => GodotObject.IsInstanceValid(Graph);
        public GraphParameters Parameters { get; } = new();
    }
}

/// <summary>Per-renderer controls. Graph parameters use Iron axes and retain their authored magnitudes.</summary>
public sealed class GraphParameters
{
    private sealed class Slot(object initial, string? path, bool autoReset, string[]? options)
    {
        internal readonly object Initial = initial;
        internal object Value = initial;
        internal readonly string? Path = path;
        internal readonly bool AutoReset = autoReset;
        internal readonly string[]? Options = options;
        internal object? Saved;
    }
    private readonly Dictionary<string, Slot> slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Slot> pending = new();
    private AnimationTree? tree;
    public IEnumerable<string> Names => slots.Keys;
    public bool Contains(string name) => slots.GetValueOrDefault(name)?.Saved != null;
    public bool IsBound(string name) => slots.GetValueOrDefault(name)?.Path != null;

    internal void Configure(AnimationTree? graph, SboxAnimationGraph? schema)
    {
        tree = graph;
        if (schema != null)
            foreach (var (key, def) in schema.Controls) slots[key] = new(def.Initial, null, def.AutoReset, def.Options);
        if (graph == null) return;
        // Only expose typed AnimationTree controls, never arbitrary object properties from scene JSON.
        foreach (var info in graph.GetPropertyList())
        {
            string path = info["name"].AsString();
            if (!path.StartsWith("parameters/", StringComparison.Ordinal)) continue;
            string key = path[11..];
            int split = key.LastIndexOf('/');
            if (split >= 0)
            {
                string leaf = key[(split + 1)..];
                if (leaf is "blend_amount" or "blend_position" or "scale" or "add_amount")
                    key = key[..split];
                else if (key.StartsWith("conditions/", StringComparison.Ordinal)) key = leaf;
                else continue;
            }
            var v = graph.Get(path);
            object? initial = v.VariantType switch
            {
                Variant.Type.Bool => v.AsBool(), Variant.Type.Float => v.AsSingle(),
                Variant.Type.Int => v.AsInt32(), Variant.Type.Vector2 => v.AsVector2(),
                Variant.Type.Vector3 => v.AsVector3(), Variant.Type.Quaternion => v.AsQuaternion(),
                _ => null
            };
            if (initial == null) continue;
            if (slots.TryGetValue(key, out var prior))
            {
                if (prior.Path != null || prior.Initial.GetType() != initial.GetType()) continue;
                initial = prior.Initial;
            }
            var slot = new Slot(initial, path, prior?.AutoReset ?? false, prior?.Options);
            slots[key] = slot;
            Apply(slot, initial);
        }
        graph.MixerApplied += AfterEvaluation;
    }

    private void AfterEvaluation()
    {
        foreach (var slot in pending) Apply(slot, slot.Initial);
        pending.Clear();
    }

    private void Apply(Slot slot, object value)
    {
        slot.Value = value;
        if (slot.Path == null || !GodotObject.IsInstanceValid(tree)) return;
        Variant v = value switch
        {
            float f => f, bool b => b, int i => i, Vector2 v2 => v2,
            Vector3 v3 => v3, Quaternion q => q, _ => default(Variant)
        };
        tree!.Set(slot.Path, v);
    }

    private bool Assign(string name, object value, bool persist, bool trigger = false)
    {
        if (!slots.TryGetValue(name, out var slot)) return false;
        if (value is int number && slot.Initial is float) value = (float)number;
        if (slot.Options is { } options)
        {
            int index = value is int i ? i : Array.FindIndex(options, x => x.Equals(value as string, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index >= options.Length) return false;
            value = options[index];
        }
        if (value.GetType() != slot.Initial.GetType() || value is float f && !float.IsFinite(f) ||
            value is Vector3 v && !v.IsFinite() || value is Vector2 xy && !xy.IsFinite() ||
            value is Quaternion q && !q.IsNormalized()) return false;
        if (persist) slot.Saved = value;
        Apply(slot, value);
        if (trigger || slot.AutoReset) pending.Add(slot);
        return true;
    }

    public bool TrySet(string name, bool value) => Assign(name, value, false);
    public bool TrySet(string name, float value) => Assign(name, value, false);
    public bool TrySet(string name, int value) => Assign(name, value, false);
    public bool TrySet(string name, string value) => value != null && Assign(name, value, false);
    public bool TrySet(string name, Vector2 value) => Assign(name, value, false);
    public bool TrySet(string name, Vector3 value) => Assign(name, value, false);
    public bool TrySet(string name, Quaternion value) => Assign(name, value, false);
    public bool TryTrigger(string name) => Assign(name, true, false, true);
    public void Trigger(string name)
    {
        if (!TryTrigger(name)) throw new ArgumentException($"Unknown boolean parameter {name}");
    }
    public void Set(string name, object value, bool persist = false)
    {
        if (value == null || !Assign(name, value, persist))
            throw new ArgumentException($"Unknown or incompatible animation parameter {name}");
    }
    public bool TryGetBool(string name, out bool value) => Read(name, out value);
    public bool TryGetFloat(string name, out float value) => Read(name, out value);
    public bool TryGetVector(string name, out Vector3 value) => Read(name, out value);
    public bool TryGetString(string name, out string value) => Read(name, out value);
    private bool Read<T>(string name, out T value)
    {
        if (slots.GetValueOrDefault(name)?.Value is T current) { value = current; return true; }
        value = default!;
        return false;
    }
    public bool GetBool(string name) => TryGetBool(name, out var value) && value;
    public float GetFloat(string name) => TryGetFloat(name, out var value) ? value : 0;
    public int GetInt(string name) => Read<int>(name, out var value) ? value : 0;
    public Vector3 GetVector(string name) => TryGetVector(name, out var value) ? value : default;
    public Quaternion GetRotation(string name) => Read<Quaternion>(name, out var value) ? value : Quaternion.Identity;
    public string GetString(string name) => TryGetString(name, out var value) ? value : "";

    public void Reset()
    {
        pending.Clear();
        foreach (var slot in slots.Values) Apply(slot, slot.Saved ?? slot.Initial);
    }
    public void Clear(string name)
    {
        if (!slots.TryGetValue(name, out var slot)) return;
        slot.Saved = null;
        pending.Remove(slot);
        Apply(slot, slot.Initial);
    }
    public void Clear()
    {
        foreach (var name in slots.Keys) Clear(name);
    }

    internal bool Import(string name, object value)
    {
        if (name.Length == 0 || slots.Count >= 4096 && !slots.ContainsKey(name)) return false;
        slots.TryAdd(name, new(value, null, false, null));
        return Assign(name, value, true);
    }
}

public sealed partial class SboxScene
{
    private Func<string, SboxAnimationGraph?>? resolveGraph;

    private void ImportAnimation(SkinnedModelRenderer renderer, JsonElement data, string label)
    {
        bool modern = data.TryGetProperty("Animation", out var animation) && animation.ValueKind == JsonValueKind.Object;
        string path = modern ? Text(animation, "Graph") : "";
        if (path.Length == 0) path = Text(data, "AnimationGraph");
        var schema = path.Length > 0 ? resolveGraph?.Invoke(path) : null;
        if (path.EndsWith(".vanmgrph", StringComparison.OrdinalIgnoreCase) && schema == null)
            Warnings.Add($"Unresolved animation graph parameters '{path}' on {label}");
        if (Flag(data, "UseAnimGraph", true) && renderer.Graph == null && path.Length > 0)
        {
            string reason = "no player or graph definition";
            if (schema != null && renderer.Player != null)
                renderer.Graph = schema.Compile(renderer.Player, renderer.Rig, out reason);
            renderer.UseAnimGraph = renderer.Graph != null;
            if (!renderer.UseAnimGraph) Warnings.Add($"Animation graph requires a converted AnimationTree for {label} ({reason})");
        }
        var parameters = renderer.Animation.Parameters;
        parameters.Configure(renderer.Graph, schema);
        Import(data);
        if (modern) Import(animation);

        void Import(JsonElement owner)
        {
            if (!owner.TryGetProperty("Parameters", out var groups) || groups.ValueKind != JsonValueKind.Object) return;
            foreach (var group in groups.EnumerateObject())
            {
                if (group.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var pair in group.Value.EnumerateObject())
                {
                    try
                    {
                        var item = pair.Value;
                        object? value = group.Name switch
                        {
                            "bools" => item.GetBoolean(), "floats" => Number(group.Value, pair.Name),
                            "ints" => item.GetInt32(), "ids" => item.GetString(),
                            "vectors" or "rotations" => SboxAnimationGraph.Direction(
                                Values(item.GetString() ?? "", group.Name == "vectors" ? 3 : 4), group.Name == "rotations"),
                            _ => null
                        };
                        if (value != null && parameters.Import(pair.Name, value)) continue;
                    }
                    catch (Exception e) when (e is InvalidOperationException or FormatException) { }
                    Warnings.Add($"Unsupported animation parameter '{pair.Name}' on {label}");
                }
            }
        }
    }
}
