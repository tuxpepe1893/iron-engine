// Adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Scene/Components/Render/SkinnedModelRenderer{,.Bones,.Sequence,.Morphs}.cs
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json;

namespace Iron.Gameplay;

/// <summary>Controls a converted Godot rig. Bone poses, meshes and animations belong to this instance.</summary>
public sealed partial class SkinnedModelRenderer : Component
{
    public Node3D Rig { get; internal set; } = null!;
    public Skeleton3D Skeleton { get; internal set; } = null!;
    public AnimationPlayer? Player { get; internal set; }
    public AnimationTree? Graph { get; internal set; }
    public SkinnedModelRenderer? BoneMergeTarget { get; private set; }
    public bool UseAnimGraph { get; internal set; }
    public bool CreateBoneObjects { get; internal set; }
    internal MeshInstance3D[] Meshes = [];
    private readonly List<(int Local, int Source)> _merge = new();
    private float _rate = 1;
    private SequenceAccessor? _sequence;
    public SequenceAccessor Sequence => _sequence ??= new(this);

    public float PlaybackRate
    {
        get => _rate;
        set
        {
            if (!float.IsFinite(value)) return;
            _rate = Math.Max(0, value);
            if (Player != null) Player.SpeedScale = _rate;
        }
    }

    public sealed class SequenceAccessor
    {
        private readonly SkinnedModelRenderer _owner;
        internal SequenceAccessor(SkinnedModelRenderer owner) => _owner = owner;
        private AnimationPlayer? Player => _owner.Player;
        private string _name = "";
        private bool _looping = true;
        private Godot.Animation? Clip => _name.Length > 0 && Player?.HasAnimation(_name) == true ? Player.GetAnimation(_name) : null;
        public string[] SequenceNames => Player?.GetAnimationList() ?? [];
        public float Duration => (float)(Clip?.Length ?? 0);
        public float PlaybackRate { get => _owner.PlaybackRate; set => _owner.PlaybackRate = value; }
        public bool Blending { get; set; }
        public bool Looping
        {
            get => _looping;
            set
            {
                _looping = value;
                if (Clip is { } clip) clip.LoopMode = value ? Godot.Animation.LoopModeEnum.Linear : Godot.Animation.LoopModeEnum.None;
            }
        }
        public string Name
        {
            get => _name;
            set
            {
                if (!string.IsNullOrEmpty(value) && Player?.HasAnimation(value) != true) return;
                _name = value ?? "";
                Looping = _looping;
                if (_owner.Active) Play();
            }
        }
        public float Time
        {
            get => Player?.AssignedAnimation == _name && _name.Length > 0 ? (float)Player.CurrentAnimationPosition : 0;
            set
            {
                if (float.IsFinite(value) && _owner.Active && !_owner.UseAnimGraph && Clip != null)
                    Player!.Seek(Math.Clamp(value, 0, Duration), true);
            }
        }
        public float TimeNormalized
        {
            get => Duration > 0 ? Time / Duration : 0;
            set => Time = value * Duration;
        }
        public bool IsFinished => !Looping && Duration > 0 && Time >= Duration;

        internal void Play()
        {
            if (Player == null || _owner.UseAnimGraph) return;
            if (_name.Length == 0) Player.Stop();
            else Player.Play(_name, Blending ? 0.15 : 0);
        }
    }

    public BoneAttachment3D? GetBoneObject(string name) =>
        Skeleton.GetChildren().OfType<BoneAttachment3D>().FirstOrDefault(child => child.BoneName == name);

    public BoneAttachment3D? GetBoneObject(int index) =>
        index >= 0 && index < Skeleton.GetBoneCount() ? GetBoneObject(Skeleton.GetBoneName(index)) : null;

    public bool TryGetBoneTransform(string name, out Transform3D transform)
    {
        int index = Skeleton.FindBone(name);
        transform = Transform3D.Identity;
        if (index < 0 || !Skeleton.IsInsideTree()) return false;
        transform = Skeleton.GlobalTransform * Skeleton.GetBoneGlobalPose(index);
        return true;
    }

    public bool TryGetBoneTransformLocal(string name, out Transform3D transform)
    {
        int index = Skeleton.FindBone(name);
        transform = index < 0 ? Transform3D.Identity : Skeleton.GetBonePose(index);
        return index >= 0;
    }

    public bool SetMorph(string name, float weight)
    {
        if (!float.IsFinite(weight)) return false;
        bool changed = false;
        foreach (var mesh in Meshes)
        {
            int index = mesh.FindBlendShapeByName(name);
            if (index < 0) continue;
            mesh.SetBlendShapeValue(index, weight);
            changed = true;
        }
        return changed;
    }

    internal bool BindMerge(SkinnedModelRenderer target)
    {
        for (var next = target; next != null; next = next.BoneMergeTarget)
            if (next == this) return false;
        // Parent-first order preserves the global poses of children when a parent changes.
        var pending = new Queue<int>(Skeleton.GetParentlessBones());
        while (pending.TryDequeue(out int bone))
        {
            int source = target.Skeleton.FindBone(Skeleton.GetBoneName(bone));
            if (source >= 0) _merge.Add((bone, source));
            foreach (int child in Skeleton.GetBoneChildren(bone)) pending.Enqueue(child);
        }
        if (_merge.Count == 0) return false;
        BoneMergeTarget = target;
        return true;
    }

    protected override void OnUpdate()
    {
        if (BoneMergeTarget is not { Active: true } target || !IsInstanceValid(target.Skeleton) ||
            !target.Skeleton.IsInsideTree() || !Skeleton.IsInsideTree()) return;
        var relative = Skeleton.GlobalTransform.AffineInverse() * target.Skeleton.GlobalTransform;
        foreach (var (local, source) in _merge)
            Skeleton.SetBoneGlobalPose(local, relative * target.Skeleton.GetBoneGlobalPose(source));
    }

    protected override void OnEnabled()
    {
        if (!IsInstanceValid(Rig)) return;
        Rig.Visible = true;
        if (Graph != null) Graph.Active = UseAnimGraph;
        if (Sequence.Name.Length > 0) Sequence.Play();
    }

    protected override void OnDisabled()
    {
        if (IsInstanceValid(Graph)) Graph!.Active = false;
        if (IsInstanceValid(Player)) Player!.Pause();
        if (IsInstanceValid(Rig)) Rig.Visible = false;
    }
}

public sealed partial class SboxScene
{
    private Func<string, PackedScene?>? _resolveRig;
    private readonly List<(SkinnedModelRenderer Renderer, JsonElement Reference)> _boneMerges = new();

    private void BindBoneMerges()
    {
        foreach (var (renderer, reference) in _boneMerges)
            if (ResolveReference(reference) is not SkinnedModelRenderer target || !renderer.BindMerge(target))
                Warnings.Add($"Missing, cyclic or incompatible BoneMergeTarget on {renderer.GameObject.Name}");
        foreach (var (renderer, _) in _boneMerges)
        {
            int priority = 100;
            for (var next = renderer.BoneMergeTarget; next != null; next = next.BoneMergeTarget) priority++;
            renderer.ProcessPriority = priority;
        }
        _boneMerges.Clear();
    }

    private static bool ScriptFree(PackedScene scene, HashSet<ulong> seen)
    {
        if (!seen.Add(scene.GetInstanceId())) return true;
        var state = scene.GetState();
        for (int i = 0; i < state.GetNodeCount(); ++i)
        {
            if (state.GetNodeInstancePlaceholder(i).Length != 0) return false;
            if (state.GetNodeInstance(i) is { } child && !ScriptFree(child, seen)) return false;
            for (int p = 0; p < state.GetNodePropertyCount(i); p++)
                if (state.GetNodePropertyName(i, p) == "script" &&
                    state.GetNodePropertyValue(i, p).VariantType != Variant.Type.Nil) return false;
        }
        return true;
    }

    internal static bool Weighted(MeshInstance3D mesh)
    {
        if (mesh.Mesh is not ArrayMesh array) return false;
        const Mesh.ArrayFormat flags = Mesh.ArrayFormat.FormatBones | Mesh.ArrayFormat.FormatWeights;
        for (int i = 0; i < array.GetSurfaceCount(); i++)
            if ((array.SurfaceGetFormat(i) & flags) == flags) return true;
        return false;
    }

    internal static bool ValidSkin(Skin skin, Skeleton3D skeleton)
    {
        if (skin.GetBindCount() == 0) return false;
        for (int i = 0; i < skin.GetBindCount(); ++i)
        {
            var name = skin.GetBindName(i).ToString();
            int index = name.Length == 0 ? skin.GetBindBone(i) : skeleton.FindBone(name);
            if (index < 0 || index >= skeleton.GetBoneCount()) return false;
        }
        return true;
    }

    private void ImportRig(Node3D owner, JsonElement data)
    {
        string asset = Text(data, "Model");
        string label = $"skinned model '{asset}' on {owner.Name}";
        // Resolve local glTF geometry or use a trusted caller. Never load a scene path from source JSON.
        var packed = asset.Length > 0 ? _resolveRig?.Invoke(asset) : null;
        if (packed == null || !packed.CanInstantiate())
        {
            Warnings.Add($"Unresolved {label}");
            return;
        }
        if (!ScriptFree(packed, new()))
        {
            Warnings.Add($"Skipped scripted or placeholder {label}");
            return;
        }
        var instance = packed.Instantiate();
        try
        {
            if (instance is not Node3D rig) { Warnings.Add($"Expected a 3D root for {label}"); return; }
            var nodes = GameplayExtensions.Descendants(rig, true).Prepend(rig).ToArray();
            var meshes = nodes.OfType<MeshInstance3D>().Where(m => m.Mesh != null).ToArray();
            var weighted = meshes.Where(Weighted).ToArray();
            var skeletons = nodes.OfType<Skeleton3D>().Where(s => s.GetBoneCount() > 0).ToArray();
            if (skeletons.Length != 1 || weighted.Length == 0)
            {
                Warnings.Add($"Expected one populated Skeleton3D and weighted geometry for {label}");
                return;
            }
            var skeleton = skeletons[0];
            foreach (var mesh in weighted)
            {
                if (mesh.Skeleton.IsEmpty) mesh.Skeleton = mesh.GetPathTo(skeleton);
                if (mesh.GetNodeOrNull<Skeleton3D>(mesh.Skeleton) != skeleton ||
                    (mesh.Skin != null && !ValidSkin(mesh.Skin, skeleton)))
                {
                    Warnings.Add($"Invalid skeleton or skin bindings for {label}");
                    return;
                }
                mesh.Skin ??= skeleton.CreateSkinFromRestTransforms();
            }

            var player = nodes.OfType<AnimationPlayer>().FirstOrDefault();
            var graph = nodes.OfType<AnimationTree>().FirstOrDefault();
            var sequence = data.TryGetProperty("Sequence", out var seq) && seq.ValueKind == JsonValueKind.Object;
            var clip = sequence ? Text(seq, "Name") : "";
            bool useGraph = Flag(data, "UseAnimGraph", true);
            if (graph != null) graph.Active = useGraph;
            if (player != null)
            {
                // Packed instances share animation resources. Keep loop settings local to this renderer.
                foreach (var library in player.GetAnimationLibraryList())
                {
                    var copy = (AnimationLibrary)player.GetAnimationLibrary(library).Duplicate(true);
                    player.RemoveAnimationLibrary(library);
                    player.AddAnimationLibrary(library, copy);
                }
                if (clip.Length > 0) player.Autoplay = "";
            }

            owner.AddChild(rig, true);
            rig.Owner = Root;
            var renderer = new SkinnedModelRenderer
            {
                Name = "SkinnedModelRenderer", Rig = rig, Skeleton = skeleton, Meshes = meshes,
                Player = player, Graph = graph, UseAnimGraph = graph != null && useGraph,
                CreateBoneObjects = Flag(data, "CreateBoneObjects"), PlaybackRate = Number(data, "PlaybackRate", 1)
            };
            Attach(owner, renderer, data);
            ImportAnimation(renderer, data, label);
            if (clip.Length > 0 && player?.HasAnimation(clip) != true)
                Warnings.Add($"Missing sequence '{clip}' for {label}");
            if (sequence)
            {
                renderer.Sequence.Looping = Flag(seq, "Looping", true);
                renderer.Sequence.Blending = Flag(seq, "Blending");
                renderer.Sequence.Name = clip;
            }
            if (renderer.CreateBoneObjects)
            {
                for (int i = 0; i < skeleton.GetBoneCount(); i++)
                {
                    string bone = skeleton.GetBoneName(i);
                    if (renderer.GetBoneObject(bone) != null) continue;
                    var attachment = new BoneAttachment3D { Name = bone.ValidateNodeName(), BoneName = bone };
                    skeleton.AddChild(attachment, true);
                    attachment.Owner = Root;
                }
            }
            if (data.TryGetProperty("BoneMergeTarget", out var reference) && reference.ValueKind != JsonValueKind.Null)
                _boneMerges.Add((renderer, reference));
            if (data.TryGetProperty("Morphs", out var morphs) && morphs.ValueKind == JsonValueKind.Object)
                foreach (var morph in morphs.EnumerateObject())
                    if (morph.Value.ValueKind != JsonValueKind.Number || !renderer.SetMorph(morph.Name, morph.Value.GetSingle()))
                        Warnings.Add($"Missing or invalid morph '{morph.Name}' for {label}");
            foreach (var mesh in meshes) StyleModel(mesh, data, label);
        }
        finally
        {
            if (instance.GetParent() == null) instance.Free();
        }
    }

    private void StyleModel(MeshInstance3D mesh, JsonElement data, string label)
    {
        var tint = Values(Text(data, "Tint", "1,1,1,1"), 4);
        var color = new Color(tint[0], tint[1], tint[2], tint[3]);
        mesh.CastShadow = Text(data, "RenderType") switch
        {
            "Off" => GeometryInstance3D.ShadowCastingSetting.Off,
            "ShadowsOnly" => GeometryInstance3D.ShadowCastingSetting.ShadowsOnly,
            "TwoSided" => GeometryInstance3D.ShadowCastingSetting.DoubleSided,
            _ => GeometryInstance3D.ShadowCastingSetting.On
        };
        if (color == Colors.White) return;
        if (mesh.MaterialOverride != null)
        {
            mesh.MaterialOverride = Tint(mesh.MaterialOverride);
            return;
        }
        for (int index = 0; index < mesh.Mesh.GetSurfaceCount(); ++index)
            mesh.SetSurfaceOverrideMaterial(index, Tint(mesh.GetActiveMaterial(index)));
        Material Tint(Material? material)
        {
            if (material != null && material is not BaseMaterial3D)
            {
                Warnings.Add($"Cannot tint custom material for {label}");
                return material;
            }
            var copy = material == null ? new StandardMaterial3D() : (BaseMaterial3D)material.Duplicate();
            copy.AlbedoColor *= color;
            if (color.A < 1 && copy.Transparency == BaseMaterial3D.TransparencyEnum.Disabled)
                copy.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            return copy;
        }
    }
}

public sealed partial class SboxModels
{
    readonly Dictionary<string, PackedScene?> _rigs = new();

    /// <summary>Read a local skinned GLB/glTF, or a ModelDoc referencing one converted rig.
    /// The cached scene holds imported data only. Instantiate separately for each renderer.</summary>
    public PackedScene? ResolveRig(string path)
    {
        path = path.Replace('\\', '/');
        if (!Relative(path) || path.GetExtension().ToLowerInvariant() is not ("glb" or "gltf" or "vmdl")) return null;
        if (_rigs.TryGetValue(path, out var known)) return known;
        _rigs[path] = null;
        try
        {
            JsonObject? part = null, group = null;
            string logicalPath = path;
            string? source = AssetFile(path);
            if (path.EndsWith(".vmdl", StringComparison.OrdinalIgnoreCase))
            {
                if (source != null)
                {
                    using var model = Godot.FileAccess.Open(source, Godot.FileAccess.ModeFlags.Read);
                    if (model == null || model.GetLength() is 0 or > 8 * 1024 * 1024)
                        throw new FormatException("Missing or oversized ModelDoc");
                    var root = ModelReader.Read(model.GetAsText())["rootNode"] as JsonObject ??
                        throw new FormatException("Missing ModelDoc root");
                    var entries = Descendants(root).ToArray();
                    group = entries.FirstOrDefault(item => item["_class"]?.ToString() == "DefaultMaterialGroup");
                    var lod = entries.FirstOrDefault(item => item["_class"]?.ToString() == "LODGroup")?["meshes"] as JsonArray;
                    var parts = entries.Where(item => item["_class"]?.ToString() == "RenderMeshFile" &&
                        item["disabled"]?.ToString() != "true" && (lod == null || lod.Count == 0 ||
                        lod.Any(name => name?.ToString() == item["name"]?.ToString()))).ToArray();
                    if (parts.Length > 1) throw new FormatException("A converted rig requires one render mesh file in the first LOD");
                    part = parts.FirstOrDefault();
                }
                string file = part?["filename"]?.ToString().Replace('\\', '/') ?? path;
                if (!Relative(file)) throw new FormatException("Invalid rig path");
                // A conversion can sit next to the original FBX without modifying its ModelDoc.
                logicalPath = file;
                source = file.GetExtension().ToLowerInvariant() is "glb" or "gltf" ? AssetFile(file) :
                    AssetFile(file.GetBaseName() + ".glb") ?? AssetFile(file.GetBaseName() + ".gltf");
            }
            if (source == null) return null;
            using var stream = Godot.FileAccess.Open(source, Godot.FileAccess.ModeFlags.Read);
            if (stream == null || stream.GetLength() is 0 or > 64 * 1024 * 1024)
                throw new FormatException("Missing or oversized rig");
            var bytes = InlineGltf(logicalPath.GetBaseName() + "." + source.GetExtension(), stream.GetBuffer((long)stream.GetLength()), root => PrepareRig(root, part));
            using var doc = new GltfDocument();
            using var state = new GltfState
            {
                CreateAnimations = true, HandleBinaryImageMode = GltfState.HandleBinaryImageModeEnum.EmbedAsUncompressed
            };
            var error = doc.AppendFromBuffer(bytes, "", state, (uint)GltfDocument.ImportFlags.UseNamedSkinBinds);
            if (error != Error.Ok || state.Skins.Count == 0) throw new FormatException($"Cannot import glTF skin ({error})");
            var scene = doc.GenerateScene(state);
            try
            {
                if (scene is not Node3D rig) throw new FormatException("Expected a 3D rig root");
                ValidateRig(rig);
                if (part != null)
                {
                    float scale = Positive(Number(part["import_scale"], 1));
                    var p = Triple(part["import_translation"]);
                    var a = Triple(part["import_rotation"]) * (Mathf.Pi / 180);
                    var basis = new Basis(Vector3.Up, a.Y) * new Basis(Vector3.Left, a.X) * new Basis(Vector3.Forward, a.Z);
                    rig.Transform = new Transform3D(basis.Scaled(Vector3.One * scale), new Vector3(-p.Y, p.Z, -p.X) * Unit) * rig.Transform;
                }
                if (group != null) RemapRigMaterials(rig, group);
                var packed = new PackedScene();
                if (packed.Pack(rig) != Error.Ok) throw new FormatException("Cannot pack imported rig");
                return _rigs[path] = packed;
            }
            finally { scene?.Free(); }
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or JsonException or ArgumentException)
        {
            Warnings.Add($"{path}: {e.Message}");
            return null;
        }
    }

    static void PrepareRig(JsonObject root, JsonObject? part)
    {
        if (root["nodes"] is not JsonArray { Count: > 0 and <= 65536 } nodes ||
            root["meshes"] is not JsonArray { Count: > 0 and <= 1024 } meshes ||
            root["skins"] is not JsonArray { Count: > 0 and <= 256 })
            throw new FormatException("Missing or unsupported glTF rig");
        // Only geometry, skeletons and ordinary transform/morph animation are imported.
        // Discard scene-level extensions such as lights, physics bodies and single-root overrides.
        root.Remove("extensions");
        root.Remove("cameras");
        foreach (string key in new[] { "extensionsUsed", "extensionsRequired" })
            if (root[key] is JsonArray list)
                for (int i = list.Count - 1; i >= 0; --i)
                    if (list[i]?.ToString() is "GODOT_single_root" or "KHR_lights_punctual" or
                        "OMI_physics_body" or "OMI_physics_shape") list.RemoveAt(i);
        var filter = part?["import_filter"] as JsonObject;
        bool exclude = filter?["exclude_by_default"]?.ToString() == "true";
        var exceptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (filter?["exception_list"] is JsonArray names)
            foreach (var name in names) exceptions.Add(name?.ToString() ?? "");
        bool weighted = false;
        foreach (var obj in nodes)
        {
            if (obj is not JsonObject node) throw new FormatException("Invalid glTF rig node");
            node.Remove("extensions");
            node.Remove("camera");
            if (node["mesh"] == null) continue;
            int index = node["mesh"]!.GetValue<int>();
            if ((uint)index >= meshes.Count) throw new FormatException("Invalid glTF mesh reference");
            if (filter != null && (exceptions.Contains(node["name"]?.ToString() ?? "") ||
                exceptions.Contains(meshes[index]?["name"]?.ToString() ?? "")) != exclude)
            {
                node.Remove("mesh");
                node.Remove("skin");
                node.Remove("weights");
            }
            else weighted |= node["skin"] != null;
        }
        if (!weighted) throw new FormatException("No selected skinned mesh");
        if (root["animations"] is not JsonArray animations) return;
        foreach (var animation in animations)
        {
            if (animation?["channels"] is not JsonArray channels) throw new FormatException("Missing animation channels");
            for (int i = channels.Count - 1; i >= 0; --i)
            {
                var target = channels[i]?["target"];
                if (target?["node"] == null || target["extensions"] != null ||
                    target["path"]?.ToString() is not ("translation" or "rotation" or "scale" or "weights"))
                    throw new FormatException("Unsupported glTF animation target");
                int index = target["node"]!.GetValue<int>();
                if ((uint)index >= nodes.Count) throw new FormatException("Invalid animation node");
                if (target["path"]!.ToString() == "weights" && nodes[index]?["mesh"] == null) channels.RemoveAt(i);
            }
        }
    }

    static void ValidateRig(Node3D rig)
    {
        var nodes = GameplayExtensions.Descendants(rig, true).Prepend(rig).ToArray();
        var skeletons = nodes.OfType<Skeleton3D>().Where(s => s.GetBoneCount() > 0).ToArray();
        var meshes = nodes.OfType<MeshInstance3D>().Where(SboxScene.Weighted).ToArray();
        if (skeletons.Length != 1 || meshes.Length == 0)
            throw new FormatException("Expected one skeleton and weighted geometry");
        foreach (var mesh in meshes)
            if (mesh.Skin == null || !SboxScene.ValidSkin(mesh.Skin, skeletons[0]) ||
                mesh.GetNodeOrNull<Skeleton3D>(mesh.Skeleton) != skeletons[0])
                throw new FormatException("Invalid imported skin bindings");
        foreach (var node in nodes)
        {
            if (node.GetScript().VariantType != Variant.Type.Nil || node.GetClass() is not
                ("Node3D" or "Skeleton3D" or "MeshInstance3D" or "BoneAttachment3D" or "AnimationPlayer"))
                throw new FormatException($"Unsupported rig node {node.GetClass()}");
            if (node is not AnimationPlayer player) continue;
            foreach (var name in player.GetAnimationList())
            {
                var clip = player.GetAnimation(name);
                for (int i = 0; i < clip.GetTrackCount(); ++i)
                    if (clip.TrackGetType(i) is not (Godot.Animation.TrackType.Position3D or Godot.Animation.TrackType.Rotation3D
                        or Godot.Animation.TrackType.Scale3D or Godot.Animation.TrackType.BlendShape))
                        throw new FormatException("Unsupported animation track");
            }
        }
    }

    void RemapRigMaterials(Node3D rig, JsonObject group)
    {
        var fallback = group["use_global_default"]?.ToString() == "true" ? group["global_default_material"]?.ToString() : null;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (group["remaps"] is JsonArray entries)
            foreach (var entry in entries)
                if (entry?["from"] is { } from && entry["to"] is { } to) map[from.ToString()] = to.ToString();
        foreach (var mesh in GameplayExtensions.Descendants(rig, true).OfType<MeshInstance3D>())
            for (int i = 0; i < mesh.Mesh.GetSurfaceCount(); ++i)
            {
                string key = mesh.GetActiveMaterial(i)?.ResourceName ?? "";
                var name = map.GetValueOrDefault(key) ?? map.GetValueOrDefault(key + ".vmat") ?? fallback;
                if (string.IsNullOrEmpty(name)) continue;
                if (ResolveMaterial(name) is { } material) mesh.SetSurfaceOverrideMaterial(i, material);
                else Warnings.Add($"Unresolved rig material {name}");
            }
    }
}
