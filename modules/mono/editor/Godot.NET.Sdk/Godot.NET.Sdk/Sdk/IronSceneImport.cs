// Reads the public s&box GameObjects / RootObject JSON formats. No source scripts are executed.
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Iron.Gameplay;

// Adapted from Facepunch s&box 41ce7bed, MIT, Copyright (c) 2025 Facepunch Studios Ltd.
// Scene/Components/Audio/{BaseSoundComponent,SoundPointComponent}.cs.
public sealed partial class SoundPointComponent : Component, Component.ITemporaryEffect
{
    [Export] public AudioStream? SoundEvent { get; set; }
    [Export] public bool PlayOnStart { get; set; } = true;
    [Export] public bool StopOnNew { get; set; }
    [Export] public bool SoundOverride { get; set; }
    [Export] public float Volume { get; set; } = 1;
    [Export] public float Pitch { get; set; } = 1;
    [Export] public bool Force2d { get; set; }
    [Export] public bool Repeat { get; set; }
    [Export] public float MinRepeatTime { get; set; } = 1;
    [Export] public float MaxRepeatTime { get; set; } = 1;
    [Export] public bool DistanceAttenuationOverride { get; set; }
    [Export] public bool DistanceAttenuation { get; set; }
    /// <summary>Maximum distance in metres.</summary>
    [Export] public float Distance { get; set; } = 512 * SboxScene.MetresPerInch;
    [Export] public string TargetMixer { get; set; } = "";

    private AudioStreamPlayer3D? _spatial;
    private AudioStreamPlayer? _local;
    private double _repeatIn;
    private bool _pending;
    private float _volume, _pitch;
    public bool IsActive => _pending || _spatial?.Playing == true || _local?.Playing == true;

    protected override void OnEnabled()
    {
        StopSound();
        if (PlayOnStart) StartSound();
    }

    public void StartSound()
    {
        if (!Active || SoundEvent == null || (!StopOnNew && IsActive)) return;
        StopSound();
        _volume = Sample("sbox_volume");
        _pitch = Sample("sbox_pitch");
        bool local = Force2d || (!SoundOverride && SoundEvent.GetMeta("sbox_ui", false).AsBool());
        if (local)
        {
            if (_local == null) AddChild(_local = new AudioStreamPlayer());
            _local.Stream = SoundEvent;
        }
        else
        {
            if (_spatial == null) AddChild(_spatial = new AudioStreamPlayer3D());
            _spatial.Stream = SoundEvent;
        }
        _repeatIn = GD.RandRange(Math.Max(0, MinRepeatTime), Math.Max(0, Math.Max(MinRepeatTime, MaxRepeatTime)));
        _pending = true;
        Apply();

        float Sample(string key)
        {
            var range = SoundEvent.GetMeta(key, Vector2.One).AsVector2();
            return (float)GD.RandRange(range.X, range.Y);
        }
    }

    private void Apply()
    {
        if (SoundEvent == null) { StopSound(); return; }
        float volume = Math.Clamp(SoundOverride ? Volume : _volume, 0, 1);
        float pitch = Math.Clamp(SoundOverride ? Pitch : _pitch, 0.01f, 2);
        string bus = string.IsNullOrEmpty(TargetMixer) ? SoundEvent.GetMeta("sbox_mixer", "").AsString() : TargetMixer;
        if (string.IsNullOrEmpty(bus) || AudioServer.GetBusIndex(bus) < 0) bus = "Master";
        // During re-entry a pre-existing child player enters the tree after its parent.
        if (_local?.Stream != null && _local.IsInsideTree())
        {
            _local.VolumeLinear = volume;
            _local.PitchScale = pitch;
            _local.Bus = bus;
            if (_pending) _local.Play();
        }
        else if (_spatial?.Stream != null && _spatial.IsInsideTree())
        {
            if (GameObject is Node3D owner) _spatial.GlobalPosition = owner.GlobalPosition;
            _spatial.VolumeLinear = volume;
            _spatial.PitchScale = pitch;
            _spatial.Bus = bus;
            bool attenuate = DistanceAttenuationOverride ? DistanceAttenuation :
                SoundEvent.GetMeta("sbox_attenuation", true).AsBool();
            float distance = DistanceAttenuationOverride ? Distance :
                SoundEvent.GetMeta("sbox_distance", 15000 * SboxScene.MetresPerInch).AsSingle();
            _spatial.MaxDistance = attenuate ? Math.Max(0, distance) : 0;
            _spatial.AttenuationModel = attenuate ? AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance :
                AudioStreamPlayer3D.AttenuationModelEnum.Disabled;
            if (_pending) _spatial.Play();
        }
        else return;
        _pending = false;
    }

    public void StopSound()
    {
        _pending = false;
        _repeatIn = 0;
        if (_local != null) { _local.Stop(); _local.Stream = null; }
        if (_spatial != null) { _spatial.Stop(); _spatial.Stream = null; }
    }

    public void DisableLooping() => Repeat = false;
    protected override void OnDisabled() => StopSound();

    protected override void OnUpdate()
    {
        if (IsActive) Apply();
        _repeatIn -= Delta;
        if (Repeat && _repeatIn <= 0) StartSound();
    }
}

/// <summary>Builds a detached Iron scene. The caller owns Root and must attach or free it.</summary>
public sealed partial class SboxScene
{
    private static string Mixer(JsonElement data, string field) =>
        data.TryGetProperty(field, out var mixer) && mixer.ValueKind == JsonValueKind.Object
            ? Text(mixer, "Name") : "";

    // Read only local raw samples and sound event JSON. Never dispatch scene data to ResourceLoader.
    private sealed class SoundAssets(SboxModels assets, Func<string, AudioStream?>? resolve)
    {
        private readonly Dictionary<string, AudioStream?> _cache = new();
        private ulong _budget = 64 * 1024 * 1024;
        public readonly List<string> Warnings = new();

        public AudioStream? Resolve(string path) => Read(path, true);

        private AudioStream? Read(string path, bool allowEvent)
        {
            path = path.Replace('\\', '/');
            if (path.Contains(':') || path.Contains('\0') || path.Length > 1024) return null;
            foreach (string part in path.Split('/'))
                if (part is "" or "." or "..") return null;
            string ext = path.GetExtension().ToLowerInvariant();
            if (!allowEvent && ext == "sound") return null;
            if (_cache.TryGetValue(path, out var known)) return known;
            _cache[path] = null;
            if (resolve?.Invoke(path) is { } stream) return _cache[path] = stream;
            if (ext == "vsnd")
                return _cache[path] = Read(path[..^4] + "wav", false) ?? Read(path[..^4] + "ogg", false);
            if (ext is not ("wav" or "ogg" or "sound")) return null;

            if (assets.AssetFile(path) is not { } resolved) return null;
            using var file = Godot.FileAccess.Open(resolved, Godot.FileAccess.ModeFlags.Read);
            if (file == null) return null;
            ulong length = file.GetLength();
            if (length == 0 || length > _budget || length > (ext == "sound" ? 1UL : 16UL) * 1024 * 1024) return null;
            _budget -= length;
            try
            {
                if (ext == "sound") return _cache[path] = Event(file.GetAsText());
                byte[] bytes = file.GetBuffer((long)length);
                if (ext == "ogg")
                    return _cache[path] = bytes.AsSpan().StartsWith("OggS"u8) ? AudioStreamOggVorbis.LoadFromBuffer(bytes) : null;
                if (bytes.Length < 44 || !bytes.AsSpan().StartsWith("RIFF"u8) || !bytes.AsSpan(8).StartsWith("WAVE"u8))
                    return null;
                return _cache[path] = AudioStreamWav.LoadFromBuffer(bytes);
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
            {
                Warnings.Add($"{path}: {error.Message}");
                return null;
            }
        }

        private AudioStream? Event(string json)
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
                { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var data = doc.RootElement;
            if (!data.TryGetProperty("Sounds", out var sounds) || sounds.ValueKind != JsonValueKind.Array ||
                sounds.GetArrayLength() > 256) return null;
            var clips = new List<AudioStream>();
            foreach (var sound in sounds.EnumerateArray())
            {
                if (sound.GetString() is not { } path) continue;
                if (Read(path, false) is { } clip) clips.Add(clip);
                else Warnings.Add($"Unresolved sound clip {path}");
            }
            if (clips.Count == 0) return null;
            var mode = Text(data, "SelectionMode", "Random");
            if (mode == "Backward" && clips.Count > 2) clips.Reverse(1, clips.Count - 1);
            var result = new AudioStreamRandomizer
            {
                PlaybackMode = mode is "Forward" or "Backward" ? AudioStreamRandomizer.PlaybackModeEnum.Sequential
                    : AudioStreamRandomizer.PlaybackModeEnum.RandomNoRepeats
            };
            foreach (var clip in clips) result.AddStream(-1, clip);
            result.SetMeta("sbox_ui", Flag(data, "UI"));
            result.SetMeta("sbox_mixer", Mixer(data, "DefaultMixer"));
            result.SetMeta("sbox_volume", Range("Volume"));
            result.SetMeta("sbox_pitch", Range("Pitch"));
            result.SetMeta("sbox_attenuation", Flag(data, "DistanceAttenuation", true));
            result.SetMeta("sbox_distance", Number(data, "Distance", 15000) * MetresPerInch);
            return result;

            Vector2 Range(string key)
            {
                if (!data.TryGetProperty(key, out var value)) return Vector2.One;
                var parts = value.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length is < 1 or > 2) throw new FormatException($"Invalid sound {key}");
                float a = float.Parse(parts[0], CultureInfo.InvariantCulture);
                float b = float.Parse(parts[^1], CultureInfo.InvariantCulture);
                if (!float.IsFinite(a) || !float.IsFinite(b)) throw new FormatException($"Invalid sound {key}");
                return new Vector2(Math.Min(a, b), Math.Max(a, b));
            }
        }
    }

    private Func<string, AudioStream?>? _resolveSound;
    public const float MetresPerInch = 0.0254f;
    public Node3D Root { get; } = new() { Name = "Scene" };
    public Dictionary<Guid, Node> Objects { get; } = new();
    public List<string> Warnings { get; } = new();

    public List<(Node3D Owner, JsonElement Data)> UnhandledComponents { get; } = new();

    /// <summary>Resolve a serialized GameObject or component after the complete scene has loaded.</summary>
    public Node? ResolveReference(JsonElement reference)
    {
        if (reference.ValueKind == JsonValueKind.Object)
        {
            if (!reference.TryGetProperty("component_id", out var id) &&
                !reference.TryGetProperty("go", out id)) return null;
            reference = id;
        }
        return reference.ValueKind == JsonValueKind.String && reference.TryGetGuid(out var guid)
            && Objects.TryGetValue(guid, out var node) ? node : null;
    }

    /// <summary>Resolve model asset names explicitly. Only return trusted, converted scenes from resolveRig. No asset path in the JSON is opened automatically.</summary>
    public static SboxScene Parse(string json, Func<string, Mesh?>? resolveModel = null, Func<string, string?>? resolvePrefab = null,
        Func<string, AudioStream?>? resolveSound = null, Func<string, PackedScene?>? resolveRig = null,
        Func<string, PanoramaSkyMaterial?>? resolveSky = null, byte[]? sceneData = null,
        Func<string, Texture2D?>? resolveParticleTexture = null,
        Func<string, SboxSurface?>? resolveSurface = null, Func<string, SboxAnimationGraph?>? resolveAnimationGraph = null)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 192
        });
        if (resolveSurface == null && resolveModel?.Target is SboxModels models) resolveSurface = models.ResolveSurface;
        if (resolveRig == null && resolveModel?.Target is SboxModels rigs) resolveRig = rigs.ResolveRig;
        var result = new SboxScene { resolveGraph = resolveAnimationGraph ?? (resolveModel?.Target is SboxModels assets ? assets.ResolveAnimationGraph : null),
            _resolveSound = resolveSound, _resolveRig = resolveRig, _resolveSurface = resolveSurface };
        try
        {
            var source = document.RootElement;
            if (!source.TryGetProperty("__blobdata", out result._meshTable) && sceneData is { Length: > 0 })
                result._meshBlobs = ReadBlobTable(sceneData);
            if (resolvePrefab != null)
                source = new PrefabReader(resolvePrefab, result.Warnings).Expand(source);
            if (source.TryGetProperty("GameObjects", out var objects))
                foreach (var obj in objects.EnumerateArray()) result.Build(result.Root, obj, resolveModel);
            else if (source.TryGetProperty("RootObject", out var prefab))
                result.Build(result.Root, prefab, resolveModel);
            else throw new FormatException("Expected GameObjects or RootObject.");
            result.ResolveSurfaceSounds();
            result._resolveSound = null;
            result._resolveRig = null;
            result._resolveSurface = null;
            result.resolveGraph = null;
            result._meshTable = default;
            result._meshBlobs = null;
            result.BindBoneMerges();
            result.BindJoints();
            result.BindPostProcessing(resolveModel?.Target as SboxModels);
            result.BindSky(resolveSky);
            result.BindParticles(resolveParticleTexture);
            result.BindGraphs();
            if (resolvePrefab != null)
                result.ConfigureGridPrefabs(resolvePrefab, jsonText => Parse(jsonText, resolveModel, null, resolveSound,
                    resolveRig, resolveSky, null, resolveParticleTexture, resolveSurface, resolveAnimationGraph));
            return result;
        }
        catch
        {
            result.Root.Free();
            throw;
        }
    }

    /// <summary>Only return trusted, converted scenes from resolveRig.</summary>
    public static SboxScene Load(string path, Func<string, Mesh?>? resolveModel = null, Func<string, string?>? resolvePrefab = null,
        Func<string, AudioStream?>? resolveSound = null, Func<string, PackedScene?>? resolveRig = null,
        Func<string, PanoramaSkyMaterial?>? resolveSky = null, Func<string, Texture2D?>? resolveParticleTexture = null,
        Func<string, SboxSurface?>? resolveSurface = null, Func<string, SboxAnimationGraph?>? resolveAnimationGraph = null)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read)
            ?? throw new System.IO.IOException($"Cannot open {path} ({Godot.FileAccess.GetOpenError()})");
        byte[]? sceneData = null;
        string sidecar = path + "_d";
        if (Godot.FileAccess.FileExists(sidecar))
        {
            using var directory = DirAccess.Open(path.GetBaseDir().Length == 0 ? "." : path.GetBaseDir());
            if (directory != null && !directory.IsLink(sidecar.GetFile()))
            {
                using var payload = Godot.FileAccess.Open(sidecar, Godot.FileAccess.ModeFlags.Read)
                    ?? throw new System.IO.IOException($"Cannot open {sidecar}");
                if (payload.GetLength() > 256 * 1024 * 1024) throw new FormatException("Scene data exceeds 256 MiB");
                sceneData = payload.GetBuffer((long)payload.GetLength());
            }
        }
        return Parse(file.GetAsText(), resolveModel, resolvePrefab, resolveSound, resolveRig, resolveSky, sceneData, resolveParticleTexture, resolveSurface, resolveAnimationGraph);
    }

    /// <summary>Import Metadata.StartupScene from an s&amp;box project and its adjacent Assets directory.
    /// Only return trusted, converted scenes from resolveRig. This loads scene data only. Source scripts, libraries and project hooks are never run.</summary>
    public static SboxScene LoadProject(string path, Func<string, Mesh?>? resolveModel = null,
        Func<string, AudioStream?>? resolveSound = null, Func<string, PackedScene?>? resolveRig = null,
        Func<string, PanoramaSkyMaterial?>? resolveSky = null, Func<string, Texture2D?>? resolveParticleTexture = null,
        Func<string, SboxSurface?>? resolveSurface = null, Func<string, SboxAnimationGraph?>? resolveAnimationGraph = null,
        string? startupScene = null, IEnumerable<string>? assetMounts = null)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read)
            ?? throw new System.IO.IOException($"Cannot open {path} ({Godot.FileAccess.GetOpenError()})");
        using var project = JsonDocument.Parse(file.GetAsText(), new JsonDocumentOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        if (startupScene == null)
        {
            if (!project.RootElement.TryGetProperty("Metadata", out var metadata))
                throw new FormatException("Missing project Metadata");
            startupScene = Text(metadata, "StartupScene");
        }
        string scene = startupScene.Replace('\\', '/');
        if (!scene.EndsWith(".scene", StringComparison.OrdinalIgnoreCase) || scene.Contains(':'))
            throw new FormatException("Expected a relative StartupScene ending in .scene");
        foreach (string part in scene.Split('/'))
            if (part is "" or "." or "..") throw new FormatException("Invalid StartupScene path");
        string assets = path.GetBaseDir().PathJoin("Assets");
        var models = new SboxModels(assets, assetMounts: assetMounts);
        var sounds = new SoundAssets(models, resolveSound);
        string startup = models.AssetFile(scene) ?? throw new System.IO.IOException($"Cannot open {scene}");
        var result = Load(startup, resolveModel ?? models.Resolve, relative =>
        {
            if (models.AssetFile(relative) is not { } location) return null;
            using var prefab = Godot.FileAccess.Open(location, Godot.FileAccess.ModeFlags.Read);
            return prefab?.GetAsText();
        }, sounds.Resolve, resolveRig ?? models.ResolveRig, resolveSky ?? models.ResolveSky, resolveParticleTexture ?? models.ResolveTexture,
            resolveSurface ?? models.ResolveSurface, resolveAnimationGraph ?? models.ResolveAnimationGraph);
        result.Warnings.AddRange(sounds.Warnings);
        result.Warnings.AddRange(models.Warnings);
        return result;
    }

    static string Text(JsonElement o, string key, string fallback = "") =>
        o.TryGetProperty(key, out var v) ? v.GetString() ?? fallback : fallback;
    static bool Flag(JsonElement o, string key, bool fallback = false) =>
        o.TryGetProperty(key, out var v) ? v.GetBoolean() : fallback;
    static float Number(JsonElement o, string key, float fallback = 0)
    {
        if (!o.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        float value = v.GetSingle();
        return float.IsFinite(value) ? value : throw new FormatException(key);
    }

    static float[] Values(string text, int count)
    {
        string[] parts = text.Split(',');
        if (parts.Length != count) throw new FormatException(text);
        var values = new float[count];
        for (int i = 0; i < count; ++i)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) ||
                !float.IsFinite(values[i])) throw new FormatException(text);
        return values;
    }

    // Source coordinates are forward, left, up. Iron uses right, up, back.
    static Vector3 Position(JsonElement o, string key)
    {
        var v = Values(Text(o, key, "0,0,0"), 3);
        return new Vector3(-v[1], v[2], -v[0]) * MetresPerInch;
    }

    static Vector3 Scale(JsonElement o, string fallback)
    {
        var v = Values(Text(o, "Scale", fallback), 3);
        return new Vector3(v[1], v[2], v[0]);
    }

    static Quaternion Rotation(JsonElement o)
    {
        var q = Values(Text(o, "Rotation", "0,0,0,1"), 4);
        var rotation = new Quaternion(-q[1], q[2], -q[0], q[3]);
        if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-12f)
            throw new FormatException("Invalid Rotation");
        return rotation.Normalized();
    }

    void Attach(Node parent, Node child, JsonElement source)
    {
        parent.AddChild(child, true);
        child.Owner = Root;
        if (!source.TryGetProperty("__guid", out var value)) return;
        var id = value.GetGuid();
        if (!Objects.TryAdd(id, child)) throw new FormatException($"Duplicate GUID {id}");
        child.SetMeta("sbox_guid", id.ToString());
    }

    void Build(Node3D parent, JsonElement obj, Func<string, Mesh?>? resolve)
    {
        string name = Text(obj, "Name", "GameObject").ValidateNodeName();
        if (!Flag(obj, "Enabled", true))
        {
            Warnings.Add($"Skipped disabled object {name}");
            return;
        }
        if (obj.TryGetProperty("__Prefab", out _)) Warnings.Add($"Unresolved prefab reference on {name}");
        var components = new List<JsonElement>();
        JsonElement? rigid = null, character = null;
        bool solid = false;
        JsonElement? prop = null;
        if (obj.TryGetProperty("Components", out var list))
        {
            foreach (var c in list.EnumerateArray())
            {
                if (!Flag(c, "__enabled", true)) continue;
                var type = Text(c, "__type");
                if (type == "Sandbox.Rigidbody")
                {
                    if (rigid.HasValue) throw new FormatException($"Multiple rigid bodies on {name}");
                    rigid = c;
                }
                else if (type == "Sandbox.CharacterController")
                {
                    if (character.HasValue) throw new FormatException($"Multiple character controllers on {name}");
                    character = c;
                }
                else if (type == "Sandbox.Prop")
                {
                    if (prop.HasValue) throw new FormatException($"Multiple props on {name}");
                    prop = c;
                }
                else
                {
                    components.Add(c);
                    if ((type is "Sandbox.PlaneCollider" or "Sandbox.BoxCollider" or "Sandbox.SphereCollider" or "Sandbox.CapsuleCollider" or "Sandbox.HullCollider" or "Sandbox.ModelCollider") && !Flag(c, "IsTrigger"))
                        solid = true;
                    if (type == "Sandbox.MeshComponent" && !Flag(c, "IsTrigger") && Text(c, "Collision", "Mesh") != "None")
                        solid = true;
                }
            }
        }
        bool dynamicProp = prop is JsonElement settings && !Flag(settings, "IsStatic");
        if (character.HasValue && (rigid.HasValue || prop.HasValue))
        {
            Warnings.Add($"Conflicting character controller and physics body on {name}");
            character = null;
        }
        Node3D node = character.HasValue ? new CharacterBody3D() : rigid.HasValue || dynamicProp ? new RigidBody3D() :
            solid || prop.HasValue ? new StaticBody3D() : new Node3D();
        if (name.Length > 0) node.Name = name;
        Attach(parent, node, obj);
        node.Position = Position(obj, "Position");
        node.Quaternion = Rotation(obj);
        node.Scale = Scale(obj, "1,1,1");
        if (list.ValueKind == JsonValueKind.Array)
            foreach (var component in list.EnumerateArray())
                if (Flag(component, "__enabled", true)) CollectGraphs(node, component);
        node.Tags.Add(Text(obj, "Tags").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (character is JsonElement controller)
        {
            float radius = Number(controller, "Radius", 16) * MetresPerInch;
            float height = Number(controller, "Height", 64) * MetresPerInch;
            if (radius <= 0 || height < radius * 2) throw new FormatException($"Invalid capsule on {name}");
            var shape = new CollisionShape3D
            {
                Name = "ControllerShape",
                Position = Vector3.Up * height * 0.5f,
                Shape = new CapsuleShape3D { Radius = radius, Height = height }
            };
            var walk = new MoveModeWalk { Name = "Walk" };
            node.AddChild(shape, true);
            shape.Owner = Root;
            node.AddChild(walk, true);
            walk.Owner = Root;
            Attach(node, new CharacterController
            {
                Name = "CharacterController", Collider = shape, Walk = walk,
                GroundAngle = Math.Clamp(Number(controller, "GroundAngle", 45), 0, 89),
                Acceleration = Math.Max(0, Number(controller, "Acceleration", 10)),
                StepHeight = Math.Max(0, Number(controller, "StepHeight", 18)) * MetresPerInch,
                Bounciness = Math.Clamp(Number(controller, "Bounciness", 0.3f), 0, 1)
            }, controller);
            if (Flag(controller, "UseCollisionRules") || Text(controller, "IgnoreLayers").Length != 0)
                Warnings.Add($"Character collision rules on {name} require an Iron collision mask");
        }
        if (rigid is JsonElement body)
        {
            var rb = (RigidBody3D)node;
            rb.Freeze = !Flag(body, "MotionEnabled", true);
            rb.GravityScale = Flag(body, "Gravity", true) ? 1 : 0;
            rb.LinearDamp = Math.Max(0, Number(body, "LinearDamping"));
            rb.AngularDamp = Math.Max(0, Number(body, "AngularDamping"));
            rb.Sleeping = Flag(body, "StartAsleep");
            rb.GravityScale *= Number(body, "GravityScale", 1);
            rb.ContinuousCd = Flag(body, "EnhancedCcd");
            if (body.TryGetProperty("CollisionEventsEnabled", out _))
                rb.CollisionEventsEnabled = Flag(body, "CollisionEventsEnabled", true);
            if (body.TryGetProperty("CollisionUpdateEventsEnabled", out _))
                rb.CollisionUpdateEventsEnabled = Flag(body, "CollisionUpdateEventsEnabled", true);
            if (body.TryGetProperty("Locking", out var locks) && locks.ValueKind != JsonValueKind.Null)
            {
                rb.AxisLockLinearX = Flag(locks, "Y");
                rb.AxisLockLinearY = Flag(locks, "Z");
                rb.AxisLockLinearZ = Flag(locks, "X");
                rb.AxisLockAngularX = Flag(locks, "Pitch");
                rb.AxisLockAngularY = Flag(locks, "Yaw");
                rb.AxisLockAngularZ = Flag(locks, "Roll");
            }
            var mass = Number(body, "MassOverride");
            if (mass > 0) rb.Mass = mass;
            if (Flag(body, "OverrideMassCenter"))
            {
                rb.CenterOfMassMode = RigidBody3D.CenterOfMassModeEnum.Custom;
                rb.CenterOfMass = Position(body, "MassCenterOverride");
            }
            if (body.TryGetProperty("__guid", out var id))
            {
                if (!Objects.TryAdd(id.GetGuid(), rb)) throw new FormatException($"Duplicate GUID {id}");
                rb.SetMeta("sbox_rigidbody_guid", id.GetGuid().ToString());
            }
        }
        if (prop is JsonElement model)
        {
            if (model.TryGetProperty("__guid", out var propId))
            {
                if (!Objects.TryAdd(propId.GetGuid(), node)) throw new FormatException($"Duplicate GUID {propId}");
                node.SetMeta("sbox_prop_guid", propId.GetGuid().ToString());
            }
            string path = Text(model, "Model");
            var mesh = path.Length == 0 ? null : resolve?.Invoke(path);
            float Setting(string key) => mesh != null && mesh.HasMeta(key) ? mesh.GetMeta(key).AsSingle() : 0;
            float health = Number(model, "Health", Setting("sbox_prop_health"));
            node.SetMeta("sbox_prop_health", health);
            if (health > 0)
            {
                var propComponent = node.AddComponent<Prop>();
                propComponent.Owner = Root;
                propComponent.Health = health;
                propComponent.IsFlammable = mesh?.GetMeta("sbox_flammable", false).AsBool() == true;
                propComponent.IsExplosive = mesh?.GetMeta("sbox_explosive", false).AsBool() == true;
                float radius = Setting("sbox_explosive_radius");
                float damage = Setting("sbox_explosive_damage");
                float force = Setting("sbox_explosive_force");
                if (radius > 0) propComponent.ExplosionRadius = radius;
                if (damage > 0) propComponent.ExplosionDamage = damage;
                if (force > 0) propComponent.ExplosionForce = force;
            }
            if (!rigid.HasValue && node is RigidBody3D moving) moving.Sleeping = Flag(model, "StartAsleep");
            bool needsRenderer = !components.Exists(c => Text(c, "__type") is "Sandbox.ModelRenderer" or "Sandbox.SkinnedModelRenderer" or "Sandbox.AnimatedModelComponent");
            if (needsRenderer || !solid)
            {
                if (mesh == null) Warnings.Add($"Unresolved prop model {path} on {name}");
                else
                {
                    // Do not duplicate explicit renderers or colliders serialized alongside a Prop.
                    if (needsRenderer)
                    {
                        var visual = new MeshInstance3D { Name = "Model", Mesh = mesh };
                        node.AddChild(visual, true);
                        visual.Owner = Root;
                        var tint = Values(Text(model, "Tint", "1,1,1,1"), 4);
                        var color = new Color(tint[0], tint[1], tint[2], tint[3]);
                        if (color != Colors.White)
                        {
                            for (int i = 0; i < mesh.GetSurfaceCount(); ++i)
                            {
                                var material = mesh.SurfaceGetMaterial(i);
                                if (material != null && material is not BaseMaterial3D)
                                {
                                    Warnings.Add($"Cannot tint custom material on {name}");
                                    continue;
                                }
                                var copy = material == null ? new StandardMaterial3D() : (BaseMaterial3D)material.Duplicate();
                                copy.AlbedoColor *= color;
                                visual.SetSurfaceOverrideMaterial(i, copy);
                            }
                        }
                    }
                    if (!solid && mesh.GetSurfaceCount() > 0)
                    {
                        Shape3D? shape = node is RigidBody3D ? mesh.CreateConvexShape() : mesh.CreateTrimeshShape();
                        if (shape != null)
                        {
                            var collider = new CollisionShape3D { Name = "Collider", Shape = shape };
                            node.AddChild(collider, true);
                            collider.Owner = Root;
                            BindSurface(collider, model, mesh);
                        }
                        else Warnings.Add($"No collision geometry for {path} on {name}");
                    }
                }
            }
        }
        // A model collider may inherit the model from a renderer later in the source list.
        foreach (var c in components)
            if (IsPostEffect(Text(c, "__type"))) _postEffects.Add((node, c));
            else if (Text(c, "__type") != "Sandbox.ModelCollider") Component(node, c, resolve);
        foreach (var c in components)
            if (Text(c, "__type") == "Sandbox.ModelCollider") Component(node, c, resolve);
        if (obj.TryGetProperty("Children", out var children))
            foreach (var child in children.EnumerateArray()) Build(node, child, resolve);
    }

    static Vector3 ColliderPoint(string text)
    {
        var v = Values(text, 3);
        return new Vector3(-v[1], v[2], -v[0]) * MetresPerInch;
    }

    static Shape3D HullShape(JsonElement c, out Vector3 center)
    {
        center = Position(c, "Center");
        string kind = Text(c, "Type", "Box");
        if (kind == "Box")
        {
            var size = ColliderPoint(Text(c, "BoxSize", "50,50,50")).Abs();
            if (size.X <= 0 || size.Y <= 0 || size.Z <= 0) throw new FormatException("Hull box size");
            return new BoxShape3D { Size = size };
        }

        var points = new List<Vector3>();
        if (kind == "Points")
        {
            // Explicit hull points are already local to the body, unlike the generated primitives.
            center = Vector3.Zero;
            if (!c.TryGetProperty("Points", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new FormatException("Missing hull points");
            foreach (var value in list.EnumerateArray()) points.Add(ColliderPoint(value.GetString() ?? ""));
            if (points.Count < 4) throw new FormatException("Incomplete convex hull");
        }
        else if (kind is "Cone" or "Cylinder")
        {
            float height = Number(c, "Height", 50) * MetresPerInch;
            float lower = Number(c, "Radius", 25) * MetresPerInch;
            float upper = kind == "Cone" ? Number(c, "Radius2") * MetresPerInch : lower;
            if (height <= 0 || lower <= 0 || upper < 0) throw new FormatException("Hull dimensions");
            int slices = (int)Math.Clamp(Number(c, "Slices", 16), 4, 128);
            var half = Vector3.Up * (height * 0.5f);
            if (upper == 0) points.Add(half);
            for (int i = 0; i < slices; ++i)
            {
                float a = Mathf.Tau * i / slices;
                var radial = new Vector3(-Mathf.Sin(a), 0, -Mathf.Cos(a));
                points.Add(radial * lower - half);
                if (upper > 0) points.Add(radial * upper + half);
            }
        }
        else throw new FormatException($"Unknown hull type {kind}");
        return new ConvexPolygonShape3D { Points = points.ToArray() };
    }

    void Collider(Node3D node, JsonElement c, string type, Func<string, Mesh?>? resolve)
    {
        bool trigger = Flag(c, "IsTrigger");
        var center = Vector3.Zero;
        var orientation = Quaternion.Identity;
        Shape3D geometry;
        Mesh? model = null;
        switch (type)
        {
            case "Sandbox.PlaneCollider":
                geometry = PlaneColliderShape(node, c, out center);
                break;
            case "Sandbox.ModelCollider":
                var path = Text(c, "Model");
                if (path.Length > 0) model = resolve?.Invoke(path);
                else
                    foreach (var child in node.GetChildren())
                        if (child is MeshInstance3D renderer) { model = renderer.Mesh; break; }
                if (model == null || model.GetSurfaceCount() == 0)
                {
                    Warnings.Add($"Unresolved collider model {path} on {node.Name}");
                    return;
                }
                // Model physics parts are not present in a resolved render mesh. Only static
                // bodies can use its triangle surface. Moving bodies and triggers use one hull.
                Shape3D? collision = trigger || node is RigidBody3D
                    ? model.CreateConvexShape() : model.CreateTrimeshShape();
                if (collision == null)
                {
                    Warnings.Add($"No collision geometry for {path} on {node.Name}");
                    return;
                }
                geometry = collision;
                break;
            case "Sandbox.HullCollider":
                geometry = HullShape(c, out center);
                break;
            case "Sandbox.CapsuleCollider":
                var start = Position(c, "Start");
                var end = ColliderPoint(Text(c, "End", "0,0,10"));
                var axis = end - start;
                float r = Number(c, "Radius", 16) * MetresPerInch;
                if (r <= 0 || !float.IsFinite(axis.Length())) throw new FormatException("Capsule dimensions");
                center = (start + end) * 0.5f;
                if (axis.IsZeroApprox()) geometry = new SphereShape3D { Radius = r };
                else
                {
                    orientation = new Quaternion(Vector3.Up, axis.Normalized());
                    geometry = new CapsuleShape3D { Height = axis.Length() + 2 * r, Radius = r };
                }
                break;
            case "Sandbox.BoxCollider":
                var size = Scale(c, "50,50,50") * MetresPerInch;
                if (size.X <= 0 || size.Y <= 0 || size.Z <= 0) throw new FormatException("Box size");
                center = Position(c, "Center");
                geometry = new BoxShape3D { Size = size };
                break;
            default:
                float radius = Number(c, "Radius", 25) * MetresPerInch;
                if (radius <= 0) throw new FormatException("Sphere radius");
                center = Position(c, "Center");
                geometry = new SphereShape3D { Radius = radius };
                break;
        }
        Node owner = node;
        if (trigger)
        {
            owner = new Area3D { Name = "Trigger" };
            owner.AddToGroup("sbox_trigger", true);
            node.AddChild(owner, true);
            owner.Owner = Root;
        }
        var collider = new CollisionShape3D
        {
            Name = "Collider", Position = center, Quaternion = orientation, Shape = geometry
        };
        Attach(owner, collider, c);
        BindSurface(collider, c, model);
    }

    // Forward references are common in joint chains. Resolve only after all object and component IDs exist.
    readonly List<(Node3D Owner, JsonElement Data)> _joints = new();

    static PhysicsBody3D? JointBody(Node? node)
    {
        while (node != null && node is not PhysicsBody3D) node = node.GetParent();
        return node as PhysicsBody3D;
    }

    // Imported nodes are detached, so GlobalTransform is unavailable at parse time.
    static Transform3D ScenePose(Node3D node)
    {
        var result = node.Transform;
        for (var parent = node.GetParent() as Node3D; parent != null; parent = parent.GetParent() as Node3D)
            result = parent.Transform * result;
        return result.Orthonormalized();
    }

    static Transform3D JointFrame(JsonElement data, string key) =>
        data.TryGetProperty(key, out var frame) && frame.ValueKind == JsonValueKind.Object
            ? new Transform3D(new Basis(Rotation(frame)), Position(frame, "Position")) : Transform3D.Identity;

    static void BallDrive(IronSceneImport joint, JsonElement c, string mode)
    {
        // Upstream BallSocketJoint takes the upper swing angle, and both twist stops.
        if (Flag(c, "SwingLimitEnabled"))
        {
            var swing = Values(Text(c, "SwingLimit", "0,90"), 2);
            joint.SwingSpan = Mathf.DegToRad(Math.Clamp(swing[1], 0, 180));
        }
        if (Flag(c, "TwistLimitEnabled"))
        {
            var twist = Values(Text(c, "TwistLimit", "-15,15"), 2);
            if (twist[0] > twist[1] || twist[0] < -180 || twist[1] > 180)
                throw new FormatException("Invalid ball joint twist limits");
            joint.TwistSpan = Mathf.DegToRad((twist[1] - twist[0]) * 0.5f);
            joint.TwistCenter = Mathf.DegToRad((twist[1] + twist[0]) * 0.5f);
        }
        if (mode == "TargetVelocity")
        {
            // Ball motors already use radians per second. Remap source vector axes only.
            var v = Values(Text(c, "TargetVelocity", "0,0,0"), 3);
            joint.MotorVelocity = new Vector3(-v[1], v[2], -v[0]);
        }
        else if (mode == "TargetRotation")
        {
            var q = Values(Text(c, "TargetRotation", "0,0,0,1"), 4);
            var rotation = new Quaternion(-q[1], q[2], -q[0], q[3]);
            if (!float.IsFinite(rotation.LengthSquared()) || rotation.LengthSquared() < 1e-12f)
                throw new FormatException("Invalid ball joint target rotation");
            joint.MotorRotation = rotation.Normalized();
        }
        else if (mode == "Disabled")
            joint.FrictionTorque = Math.Max(0, Number(c, "Friction", 0.5f)) * MetresPerInch * MetresPerInch;
    }

    void BindJoints()
    {
        foreach (var (owner, c) in _joints)
        {
            var type = Text(c, "__type");
            bool explicitAnchor = c.TryGetProperty("AnchorBody", out var first) && first.ValueKind != JsonValueKind.Null;
            bool explicitBody = c.TryGetProperty("Body", out var second) && second.ValueKind != JsonValueKind.Null;
            var anchor = explicitAnchor ? ResolveReference(first) as Node3D : owner;
            var target = explicitBody ? ResolveReference(second) as Node3D : null;
            var a = JointBody(anchor);
            var b = JointBody(target);
            if (a == null || (explicitBody && b == null) || a == b)
            {
                Warnings.Add($"Unresolved or identical bodies for {type} on {owner.Name}");
                UnhandledComponents.Add((owner, c.Clone()));
                continue;
            }
            var poseA = ScenePose(a);
            var poseB = b == null ? Transform3D.Identity : ScenePose(b);
            var worldA = ScenePose(anchor!);
            var worldB = target == null ? worldA : ScenePose(target);
            bool manual = Text(c, "Attachment", "Auto") == "LocalFrames";
            if (!manual && type == "Sandbox.FixedJoint")
                worldA = worldB = new Transform3D(poseA.Basis, (worldA.Origin + worldB.Origin) * 0.5f);
            var frameA = manual ? JointFrame(c, "LocalFrame1") : poseA.Inverse() * worldA;
            var frameB = manual ? JointFrame(c, "LocalFrame2") : poseB.Inverse() * worldB;

            bool spring = type == "Sandbox.SpringJoint";
            bool hinge = type == "Sandbox.HingeJoint";
            float unit = hinge ? Mathf.Pi / 180 : MetresPerInch;
            float low = Number(c, hinge ? "MinAngle" : "MinLength") * unit;
            float high = Number(c, hinge ? "MaxAngle" : "MaxLength", spring ? 100 : 0) * unit;
            bool limits = spring || (c.TryGetProperty("LimitEnabled", out var flag) && flag.ValueKind != JsonValueKind.Null
                ? flag.GetBoolean() : high > low);
            if ((limits && low > high) || (spring && low < 0)) throw new FormatException($"Invalid {type} limits");
            var motor = Text(c, "Motor", "Disabled");
            bool ball = type == "Sandbox.BallJoint";
            bool slider = type == "Sandbox.SliderJoint";
            bool servo = (hinge && motor == "TargetAngle") || (slider && motor == "TargetPosition") ||
                (ball && motor == "TargetRotation");
            var joint = new IronSceneImport
            {
                Name = type.Substring("Sandbox.".Length),
                Kind = type,
                FrameA = frameA,
                FrameB = frameB,
                Collide = Flag(c, "EnableCollision"),
                Broken = Flag(c, "StartBroken"),
                Frequency = Math.Max(0, Number(c, spring ? "Frequency" : "LinearFrequency", spring ? 5 : 10)),
                Damping = Math.Max(0, Number(c, spring ? "Damping" : "LinearDamping", spring ? 0.7f : 1)),
                AngularFrequency = Math.Max(0, Number(c, "AngularFrequency", 10)),
                AngularDamping = Math.Max(0, Number(c, "AngularDamping", 1)),
                Limits = limits,
                Minimum = low,
                Maximum = high,
                RestLength = Math.Max(0.001f, Number(c, "RestLength", 50) * MetresPerInch),
                ForceMode = Text(c, "ForceMode", "Both"),
                Motor = motor == "TargetVelocity" && (hinge || slider || ball),
                Servo = servo,
                ServoHertz = Math.Max(0, Number(c, "Frequency", Number(c, "Fequency", 1))),
                ServoDamping = Math.Max(0, Number(c, "DampingRatio", 1)),
                ServoTarget = hinge ? Mathf.Wrap(Mathf.DegToRad(Number(c, "TargetAngle")), -Mathf.Pi, Mathf.Pi)
                    : slider ? Number(c, "TargetPosition") * MetresPerInch : 0,
                Velocity = type is "Sandbox.HingeJoint" or "Sandbox.SliderJoint" ? Number(c, "TargetVelocity") * unit : 0,
                MaxEffort = Math.Max(0, Number(c, hinge || ball ? "MaxTorque" : "MaxForce")) * MetresPerInch * (hinge || ball ? MetresPerInch : 1),
                BreakForce = Number(c, "BreakForce") * MetresPerInch,
                BreakTorque = Number(c, "BreakTorque") * MetresPerInch * MetresPerInch
            };
            if (ball) BallDrive(joint, c, motor);
            ConfigureAdvancedJoint(joint, c, manual, poseA, poseB, worldA);
            Attach(owner, joint, c);
            joint.BodyA = joint.GetPathTo(a);
            if (b != null) joint.BodyB = joint.GetPathTo(b);
            if (motor != "Disabled" && !joint.Motor && !servo)
                Warnings.Add($"Unsupported {type} motor {motor} on {owner.Name}");
        }
        _joints.Clear();
    }

    void Component(Node3D node, JsonElement c, Func<string, Mesh?>? resolve)
    {
        string type = Text(c, "__type");
        switch (type)
        {
            case "Sandbox.PlaneCollider":
            case "Sandbox.BoxCollider":
            case "Sandbox.SphereCollider":
            case "Sandbox.CapsuleCollider":
            case "Sandbox.ModelCollider":
            case "Sandbox.HullCollider":
                Collider(node, c, type, resolve);
                break;
            case "Sandbox.NavMeshAgent":
                Attach(node, new NavMeshAgent
                {
                    Name = "NavMeshAgent",
                    Height = Math.Max(0, Number(c, "Height", 64)) * MetresPerInch,
                    Radius = Math.Max(0, Number(c, "Radius", 16)) * MetresPerInch,
                    MaxSpeed = Math.Max(0, Number(c, "MaxSpeed", 120)) * MetresPerInch,
                    Acceleration = Math.Max(0, Number(c, "Acceleration", 120)) * MetresPerInch,
                    Separation = Math.Max(0, Number(c, "Separation", 0.25f)),
                    UpdatePosition = Flag(c, "UpdatePosition", true),
                    UpdateRotation = Flag(c, "UpdateRotation")
                }, c);
                break;
            case "Sandbox.Terrain":
                ImportTerrain(node, c, resolve?.Target as SboxModels);
                break;
            case "Sandbox.MeshComponent":
                ImportPolygonMesh(node, c, resolve?.Target as SboxModels);
                break;
            case "Sandbox.SpotLight":
            case "Sandbox.PointLight":
            case "Sandbox.DirectionalLight":
                Light3D light = type switch
                {
                    "Sandbox.PointLight" => new OmniLight3D(),
                    "Sandbox.SpotLight" => new SpotLight3D(),
                    _ => new DirectionalLight3D()
                };
                light.Name = "Light";
                Attach(node, light, c);
                var color = Values(Text(c, "LightColor", "1,1,1,1"), 4);
                var energy = Math.Max(1f, Math.Max(color[0], Math.Max(color[1], color[2])));
                light.LightColor = new Color(color[0] / energy, color[1] / energy, color[2] / energy);
                light.LightEnergy = energy * Math.Max(0, Number(c, "Intensity", 1));
                light.ShadowEnabled = Flag(c, "Shadows");
                if (light is OmniLight3D point)
                {
                    point.OmniRange = Math.Max(0.001f, Number(c, "Radius", 256) * MetresPerInch);
                    point.OmniAttenuation = Math.Max(0, Number(c, "Attenuation", 1));
                }
                else if (light is SpotLight3D spot)
                {
                    spot.SpotRange = Math.Max(0.001f, Number(c, "Radius", 500) * MetresPerInch);
                    spot.SpotAttenuation = Math.Max(0, Number(c, "Attenuation", 1));
                    float outer = Math.Clamp(Number(c, "ConeOuter", 45), 0.1f, 90);
                    float inner = Math.Clamp(Number(c, "ConeInner", 15), 0, outer);
                    spot.SpotAngle = outer;
                    // Fit Borealis' 1 - rim^exponent to half power between the two cones.
                    float mid = Mathf.DegToRad((outer + inner) * 0.5f);
                    float rim = (1 - Mathf.Cos(mid)) / (1 - Mathf.Cos(Mathf.DegToRad(outer)));
                    spot.SpotAngleAttenuation = Mathf.Log(0.5f) / Mathf.Log(Math.Clamp(rim, 0.001f, 0.999f));
                }
                break;
            case "Sandbox.ParticleEffect":
            case "Sandbox.ParticleSpriteRenderer":
            case "Sandbox.ParticleConeEmitter":
            case "Sandbox.ParticleSphereEmitter":
            case "Sandbox.ParticleBoxEmitter":
            case "Sandbox.ParticleRingEmitter":
                _particleParts.Add((node, c));
                break;
            case "Sandbox.SoundPointComponent":
                var sound = new SoundPointComponent { Name = "SoundPoint" };
                Attach(node, sound, c);
                sound.PlayOnStart = Flag(c, "PlayOnStart", true);
                sound.StopOnNew = Flag(c, "StopOnNew");
                sound.Repeat = Flag(c, "Repeat");
                sound.MinRepeatTime = Number(c, "MinRepeatTime", 1);
                sound.MaxRepeatTime = Number(c, "MaxRepeatTime", 1);
                sound.SoundOverride = Flag(c, "SoundOverride");
                sound.Volume = Number(c, "Volume", 1);
                sound.Pitch = Number(c, "Pitch", 1);
                sound.Force2d = Flag(c, "Force2d");
                sound.DistanceAttenuationOverride = Flag(c, "DistanceAttenuationOverride");
                sound.DistanceAttenuation = Flag(c, "DistanceAttenuation");
                sound.Distance = Number(c, "Distance", 512) * MetresPerInch;
                sound.TargetMixer = Mixer(c, "TargetMixer");
                var path = Text(c, "SoundEvent");
                if (path.Length > 0)
                {
                    sound.SoundEvent = _resolveSound?.Invoke(path);
                    if (sound.SoundEvent == null) Warnings.Add($"Unresolved sound event {path} on {node.Name}");
                }
                break;
            case "Sandbox.SceneInformation":
                var info = new Node { Name = "SceneInformation" };
                Attach(node, info, c);
                foreach (string key in new[] { "Title", "Description", "Author", "Group", "SceneTags", "Changes" })
                    if (c.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                        info.SetMeta(key, value.GetString() ?? "");
                break;
            case "Sandbox.SkyBox2D":
                if (_pendingSky.HasValue) Warnings.Add($"Skipped additional sky on {node.Name}");
                else _pendingSky = (node, c);
                break;
            case "Sandbox.SpriteRenderer":
                ImportSpriteRenderer(node, c, resolve?.Target as SboxModels);
                break;
            case "Sandbox.TextRenderer":
                ImportText(node, c);
                break;
            case "Sandbox.CameraComponent":
                var camera = new Camera3D { Name = "Camera" };
                Attach(node, camera, c);
                _cameraSettings.Add((node, camera, c));
                camera.Current = Flag(c, "IsMainCamera");
                camera.KeepAspect = Camera3D.KeepAspectEnum.Width;
                camera.Near = Math.Max(0.001f, Number(c, "ZNear", 10) * MetresPerInch);
                camera.Far = Math.Max(camera.Near + 0.01f, Number(c, "ZFar", 10000) * MetresPerInch);
                camera.Fov = Math.Clamp(Number(c, "FieldOfView", 60), 1, 179);
                if (Flag(c, "Orthographic"))
                {
                    camera.Projection = Camera3D.ProjectionType.Orthogonal;
                    camera.KeepAspect = Camera3D.KeepAspectEnum.Height;
                    camera.Size = Math.Max(0.001f, Number(c, "OrthographicHeight", 1204) * MetresPerInch);
                }
                break;
            case "Sandbox.SkinnedModelRenderer":
            case "Sandbox.AnimatedModelComponent":
                ImportRig(node, c);
                break;
            case "Sandbox.ModelRenderer":
                var asset = Text(c, "Model");
                if (asset.Length == 0) break;
                var mesh = resolve?.Invoke(asset);
                if (mesh == null) Warnings.Add($"Unresolved model {asset} on {node.Name}");
                else
                {
                    var instance = new MeshInstance3D { Name = "Model", Mesh = mesh };
                    Attach(node, instance, c);
                    if (c.TryGetProperty("MaterialOverride", out var material) && material.ValueKind == JsonValueKind.String &&
                        material.GetString() is { Length: > 0 } overridePath)
                    {
                        instance.MaterialOverride = (resolve?.Target as SboxModels)?.ResolveMaterial(overridePath);
                        if (instance.MaterialOverride == null) Warnings.Add($"Unresolved material '{overridePath}' on {node.Name}");
                    }
                    StyleModel(instance, c, node.Name.ToString());
                }
                break;
            case "Sandbox.SpringJoint":
            case "Sandbox.FixedJoint":
            case "Sandbox.BallJoint":
            case "Sandbox.HingeJoint":
            case "Sandbox.WheelJoint":
            case "Sandbox.ControlJoint":
            case "Sandbox.PhysicsFilter":
            case "Sandbox.UprightJoint":
            case "Sandbox.SliderJoint":
                _joints.Add((node, c));
                break;
            default:
                UnhandledComponents.Add((node, c.Clone()));
                Warnings.Add($"Unsupported component {type} on {node.Name}");
                break;
        }
    }
}

// Apply instance patches in prefab coordinates before substituting instance GUIDs.
internal sealed class PrefabReader(Func<string, string?> read, List<string> warnings)
{
    readonly Dictionary<string, JsonObject> _cache = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);
    int _remaining = 100_000;
    static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 192
    };

    public JsonElement Expand(JsonElement source)
    {
        var doc = JsonNode.Parse(source.GetRawText(), documentOptions: Options)!.AsObject();
        if (doc["GameObjects"] is JsonArray objects) ExpandChildren(objects, 0);
        if (doc["RootObject"] is JsonObject root) doc["RootObject"] = ExpandOne(root, 0);
        using var expanded = JsonDocument.Parse(doc.ToJsonString(new JsonSerializerOptions { MaxDepth = 192 }), Options);
        return expanded.RootElement.Clone();
    }

    void ExpandChildren(JsonArray children, int depth)
    {
        for (int i = 0; i < children.Count; i++)
        {
            var original = children[i]?.AsObject() ?? throw new FormatException("Null child");
            var result = ExpandOne(original, depth);
            if (result != original) children[i] = result;
        }
    }

    JsonObject ExpandOne(JsonObject obj, int depth)
    {
        if (depth > 80 || --_remaining < 0) throw new FormatException("Scene expansion limit exceeded");
        if (obj["__Prefab"] is not JsonNode reference)
        {
            if (obj["Children"] is JsonArray children) ExpandChildren(children, depth + 1);
            return obj;
        }
        string path = (reference is JsonObject entry ? entry["Path"] : reference)?.GetValue<string>() ?? "";
        path = path.Replace('\\', '/');
        if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) || path.Contains(':'))
            throw new FormatException("Invalid prefab path");
        foreach (var part in path.Split('/'))
            if (part is "" or "." or "..") throw new FormatException("Invalid prefab path");
        if (!_active.Add(path)) throw new FormatException($"Circular prefab {path}");
        try
        {
            if (!_cache.TryGetValue(path, out var template))
            {
                string? json = read(path);
                if (json == null) return obj;
                template = JsonNode.Parse(json, documentOptions: Options)?["RootObject"]?.AsObject()
                    ?? throw new FormatException($"Missing RootObject in {path}");
                _cache.Add(path, template);
            }
            var root = ExpandOne(template.DeepClone().AsObject(), depth + 1);
            var ids = new Dictionary<Guid, Guid>();
            if (obj["__PrefabIdToInstanceId"] is JsonObject mapping)
                foreach (var pair in mapping) ids[Guid.Parse(pair.Key)] = Guid.Parse(pair.Value!.GetValue<string>());
            if (Id(root) is Guid sourceId && Id(obj) is Guid instanceId) ids[sourceId] = instanceId;
            foreach (var item in Tree(root))
                if (Id(item) is Guid id && !ids.ContainsKey(id)) ids.Add(id, Guid.NewGuid());
            // Added objects already carry instance IDs. Only template IDs need substitution.
            if (obj["__PrefabInstancePatch"] is JsonObject patch) Apply(root, patch, depth + 1);
            Remap(root, ids);
            foreach (var key in new[] { "Name", "Position", "Rotation", "Scale", "Enabled", "Tags", "__guid" })
                if (obj.ContainsKey(key)) root[key] = obj[key]?.DeepClone();
            return root;
        }
        finally { _active.Remove(path); }
    }

    static Guid? Id(JsonObject item) => Guid.TryParse((string?)item["__guid"], out var id) ? id : null;

    static IEnumerable<JsonObject> Tree(JsonObject root)
    {
        var stack = new Stack<JsonObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;
            if (current["Components"] is JsonArray components)
                foreach (var component in components) yield return component!.AsObject();
            if (current["Children"] is JsonArray children)
                foreach (var child in children) stack.Push(child!.AsObject());
        }
    }

    static void Remap(JsonNode? node, Dictionary<Guid, Guid> ids, int depth = 0)
    {
        if (depth > 188) throw new FormatException("Prefab nesting limit exceeded");
        if (node is JsonObject obj)
        {
            foreach (var key in new[] { "__guid", "go", "component_id" })
                if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text) &&
                    Guid.TryParse(text, out var id) && ids.TryGetValue(id, out var mapped))
                    obj[key] = mapped.ToString();
            foreach (var item in obj) Remap(item.Value, ids, depth + 1);
        }
        else if (node is JsonArray list)
            foreach (var item in list) Remap(item, ids, depth + 1);
    }

    void Apply(JsonObject root, JsonObject patch, int depth)
    {
        var index = new Dictionary<Guid, JsonObject>();
        void Index(JsonObject obj)
        {
            foreach (var item in Tree(obj))
                if (Id(item) is Guid id) index.Add(id, item);
        }
        Index(root);
        JsonObject? Find(JsonNode? token)
        {
            if (token is not JsonObject entry || !Guid.TryParse((string?)entry["IdValue"], out var id)) return null;
            return index.GetValueOrDefault(id);
        }
        if (patch["RemovedObjects"] is JsonArray removed)
            foreach (var change in removed)
            {
                var item = Find(change?["Id"]);
                if (item?.Parent is not JsonArray container) { warnings.Add("Unknown prefab removal"); continue; }
                container.Remove(item);
                foreach (var child in Tree(item)) if (Id(child) is Guid key) index.Remove(key);
            }
        foreach (bool move in new[] { false, true })
        {
            if (patch[move ? "MovedObjects" : "AddedObjects"] is not JsonArray edits) continue;
            foreach (var edit in edits)
            {
                var parent = Find(edit?[move ? "NewParent" : "Parent"]);
                string? key = (string?)edit?[move ? "NewContainerProperty" : "ContainerProperty"];
                var item = move ? Find(edit?["Id"]) : edit?["Data"]?.DeepClone().AsObject();
                if (item == null || parent == null || key is not ("Children" or "Components"))
                {
                    warnings.Add("Unresolved prefab addition or move");
                    continue;
                }
                if (move)
                {
                    for (JsonNode? p = parent; p != null; p = p.Parent)
                        if (p == item) throw new FormatException("Circular prefab move");
                    if (item.Parent is not JsonArray old) throw new FormatException("Cannot move prefab root");
                    old.Remove(item);
                }
                else
                {
                    if (key == "Children") item = ExpandOne(item, depth + 1);
                    Index(item);
                }
                var list = (parent[key] ??= new JsonArray()).AsArray();
                var previous = Find(edit?[move ? "NewPreviousElement" : "PreviousElement"]);
                list.Insert(previous == null ? 0 : list.IndexOf(previous) + 1, item);
            }
        }
        if (patch["PropertyOverrides"] is JsonArray properties)
            foreach (var edit in properties)
            {
                var target = Find(edit?["Target"]);
                string? key = (string?)edit?["Property"];
                if (target == null || string.IsNullOrEmpty(key) || key is "__guid" or "Children" or "Components")
                {
                    warnings.Add($"Unsupported prefab override {key}");
                    continue;
                }
                target[key] = edit?["Value"]?.DeepClone();
            }
    }
}

/// <summary>
/// Runtime binding for imported constraints with two independent local frames.
/// Relative paths and settings survive scene packing. Native RIDs belong to one tree entry.
/// </summary>
public partial class IronSceneImport : Node
{
    [Export] public string Kind { get; set; } = "";
    [Export] public NodePath BodyA { get; set; } = new NodePath("");
    [Export] public NodePath BodyB { get; set; } = new NodePath("");
    [Export] public Transform3D FrameA { get; set; } = Transform3D.Identity;
    [Export] public Transform3D FrameB { get; set; } = Transform3D.Identity;
    [Export] public bool Collide { get; set; }
    [Export] public bool Broken { get; set; }
    [Export] public float Frequency { get; set; }
    [Export] public float Damping { get; set; }
    [Export] public float AngularFrequency { get; set; }
    [Export] public float AngularDamping { get; set; }
    [Export] public bool Limits { get; set; }
    [Export] public float Minimum { get; set; }
    [Export] public float Maximum { get; set; }
    [Export] public float RestLength { get; set; }
    [Export] public string ForceMode { get; set; } = "Both";
    [Export] public bool Motor { get; set; }
    [Export] public bool Servo { get; set; }
    [Export] public float ServoTarget { get; set; }
    [Export] public float ServoHertz { get; set; }
    [Export] public float ServoDamping { get; set; }
    [Export] public Vector3 MotorVelocity { get; set; }
    [Export] public Quaternion MotorRotation { get; set; } = Quaternion.Identity;
    [Export] public float FrictionTorque { get; set; }
    [Export] public float SwingSpan { get; set; } = Mathf.Pi;
    [Export] public float TwistSpan { get; set; } = Mathf.Pi;
    [Export] public float TwistCenter { get; set; }
    [Export] public float Velocity { get; set; }
    [Export] public float MaxEffort { get; set; }
    [Export] public float BreakForce { get; set; }
    [Export] public float BreakTorque { get; set; }
    public Rid JointRid { get; private set; }
    private PhysicsBody3D? _a, _b;

    public override void _Ready()
    {
        SetPhysicsProcess(false);
        if (Broken) return;
        _a = GetNodeOrNull<PhysicsBody3D>(BodyA);
        _b = BodyB.IsEmpty ? null : GetNodeOrNull<PhysicsBody3D>(BodyB);
        if (_a == null || (!BodyB.IsEmpty && _b == null) || _a == _b)
        {
            GD.PushWarning($"Invalid {Kind} endpoints at {GetPath()}");
            return;
        }
        var frameB = FrameB;
        if (_b == null && Owner is Node3D root) frameB = root.GlobalTransform.Orthonormalized() * frameB;
        JointRid = PhysicsServer3D.JointCreate();
        if (!Configure(_a.GetRid(), _b?.GetRid() ?? default, frameB))
        {
            Release();
            GD.PushWarning($"Unable to configure {Kind} at {GetPath()}");
            return;
        }
        PhysicsServer3D.JointDisableCollisionsBetweenBodies(JointRid, !Collide);
        _a.TreeExiting += Release;
        if (_b != null) _b.TreeExiting += Release;
        SetPhysicsProcess(BreakForce > 0 || BreakTorque > 0);
    }

    private bool Configure(Rid a, Rid b, Transform3D frameB)
    {
        var joint = JointRid;
        switch (Kind)
        {
            case "Sandbox.SpringJoint":
                return Box3D.DistanceJointMake(joint, a, FrameA.Origin, b, frameB.Origin,
                        Minimum == Maximum ? Math.Max(0.001f, Minimum) : RestLength) &&
                    Box3D.DistanceJointSetSpring(joint, true, Frequency, Damping) &&
                    Box3D.DistanceJointSetLimits(joint, true, Minimum, Maximum) &&
                    Box3D.DistanceJointSetSpringForceRange(joint, ForceMode == "Push" ? 0 : -float.MaxValue,
                        ForceMode == "Pull" ? 0 : float.MaxValue);
            case "Sandbox.FixedJoint":
                return Box3D.WeldJointMake(joint, a, FrameA, b, frameB) &&
                    Box3D.WeldJointSetLinearSpring(joint, Frequency, Damping) &&
                    Box3D.WeldJointSetAngularSpring(joint, AngularFrequency, AngularDamping);
            case "Sandbox.BallJoint":
                return ConfigureBall(a, b, frameB);
            case "Sandbox.HingeJoint":
                // Sandbox hinges rotate around local up. Iron hinges rotate around local Z.
                var hinge = new Transform3D(new Basis(Vector3.Right, -Mathf.Pi / 2), Vector3.Zero);
                PhysicsServer3D.JointMakeHinge(joint, a, FrameA * hinge, b, frameB * hinge);
                PhysicsServer3D.HingeJointSetParam(joint, PhysicsServer3D.HingeJointParam.LimitLower, Minimum);
                PhysicsServer3D.HingeJointSetParam(joint, PhysicsServer3D.HingeJointParam.LimitUpper, Maximum);
                PhysicsServer3D.HingeJointSetFlag(joint, PhysicsServer3D.HingeJointFlag.UseLimit, Limits);
                if (Servo) return Box3D.HingeJointSetSpring(joint, true, ServoTarget, ServoHertz, ServoDamping);
                return !Motor || Box3D.HingeJointSetMotor(joint, true, Velocity, MaxEffort);
            case "Sandbox.SliderJoint":
                // Sandbox forward (-Z) is the slider's translation direction. Iron uses X.
                var slide = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2), Vector3.Zero);
                PhysicsServer3D.JointMakeSlider(joint, a, FrameA * slide, b, frameB * slide);
                if (!Box3D.SliderJointSetLimits(joint, Limits, Minimum, Maximum)) return false;
                if (Servo) return Box3D.SliderJointSetSpring(joint, true, ServoTarget, ServoHertz, ServoDamping);
                return !Motor || Box3D.SliderJointSetMotor(joint, true, Velocity, MaxEffort);
            default:
                return ConfigureAdvancedJoint(a, b, frameB);
        }
    }

    private bool ConfigureBall(Rid a, Rid b, Transform3D frameB)
    {
        if (!Motor && !Servo && SwingSpan >= Mathf.Pi && TwistSpan >= Mathf.Pi)
        {
            PhysicsServer3D.JointMakePin(JointRid, a, FrameA.Origin, b, frameB.Origin);
        }
        else
        {
            // Source twist is about up. Godot uses frame X and symmetric stops. Offset only
            // frame B so a requested [lo,hi] maps to [-span,span] in the solver.
            var axis = new Quaternion(Vector3.Back, Mathf.Pi / 2);
            var offset = axis * new Quaternion(Vector3.Right, -TwistCenter);
            var coneA = FrameA * new Transform3D(new Basis(axis), Vector3.Zero);
            var coneB = frameB * new Transform3D(new Basis(offset), Vector3.Zero);
            PhysicsServer3D.JointMakeConeTwist(JointRid, a, coneA, b, coneB);
            PhysicsServer3D.ConeTwistJointSetParam(JointRid, PhysicsServer3D.ConeTwistJointParam.SwingSpan, SwingSpan);
            PhysicsServer3D.ConeTwistJointSetParam(JointRid, PhysicsServer3D.ConeTwistJointParam.TwistSpan, TwistSpan);
            if (Motor) return Box3D.SphericalJointSetMotor(JointRid, true, axis.Inverse() * MotorVelocity, MaxEffort);
            if (Servo)
            {
                var target = (axis.Inverse() * MotorRotation * offset).Normalized();
                return Box3D.SphericalJointSetSpring(JointRid, true, target, ServoHertz, ServoDamping);
            }
        }
        return FrictionTorque <= 0 || Box3D.SphericalJointSetFriction(JointRid, true, FrictionTorque);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!JointRid.IsValid || !Box3D.JointTryGetReaction(JointRid, out var reaction)) return;
        if ((BreakForce > 0 && reaction.Force.Length() > BreakForce) ||
            (BreakTorque > 0 && reaction.Torque.Length() > BreakTorque))
        {
            Broken = true;
            Release();
        }
    }

    private void Release()
    {
        SetPhysicsProcess(false);
        if (IsInstanceValid(_a)) _a!.TreeExiting -= Release;
        if (IsInstanceValid(_b)) _b!.TreeExiting -= Release;
        _a = _b = null;
        if (JointRid.IsValid) PhysicsServer3D.FreeRid(JointRid);
        JointRid = default;
        ReleaseJointAnchor();
    }

    public override void _ExitTree()
    {
        Release();
        RequestReady();
    }
}
