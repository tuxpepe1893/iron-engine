// Sprite and SpriteRenderer behavior adapted from Facepunch s&box (MIT).
#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Iron.Gameplay;

/// <summary>A world-space sprite with named clips and independent playback per instance.</summary>
public sealed partial class SpriteRenderer : Component
{
    [Export] public MeshInstance3D Visual { get; set; } = null!;
    [Export] public SpriteFrames Sprite { get; set; } = null!;
    [Export] public string[] AnimationNames { get; set; } = Array.Empty<string>();
    [Export] public int AnimationIndex { get; set; }
    [Export] public float PlaybackSpeed { get; set; } = 1;
    public string CurrentAnimation => AnimationNames[AnimationIndex];
    public bool IsAnimated => AnimationNames.Length > 1 || Sprite.GetFrameCount(CurrentAnimation) > 1;
    public Texture2D Texture => Sprite.GetFrameTexture(CurrentAnimation, _frame);
    public QuadMesh Quad => (QuadMesh)Visual.Mesh;
    public StandardMaterial3D Material => (StandardMaterial3D)Quad.Material;
    public Action<string>? OnAnimationStart { get; set; }
    public Action<string>? OnAnimationEnd { get; set; }
    public Action<string>? OnBroadcastMessage { get; set; }

    int _frame;
    bool _returning, _finished;
    double _elapsed;

    public int CurrentFrameIndex
    {
        get => _frame;
        set
        {
            _frame = Math.Clamp(value, 0, Sprite.GetFrameCount(CurrentAnimation) - 1);
            _elapsed = 0;
            _returning = _finished = false;
            Material.AlbedoTexture = Texture;
        }
    }

    public void PlayAnimation(string name) =>
        PlayAnimation(Array.FindIndex(AnimationNames, key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)));

    public void PlayAnimation(int index)
    {
        if ((uint)index >= AnimationNames.Length || (AnimationIndex == index && !_finished)) return;
        AnimationIndex = index;
        CurrentFrameIndex = 0;
        ApplyFrame();
        OnAnimationStart?.Invoke(CurrentAnimation);
    }

    internal void ApplyFrame()
    {
        var pivot = Sprite.GetMeta($"origin_{AnimationIndex}").AsVector2();
        var quad = Quad;
        quad.CenterOffset = new Vector3((0.5f - pivot.X) * quad.Size.X, (pivot.Y - 0.5f) * quad.Size.Y, 0);
        Material.AlbedoTexture = Texture;
    }

    protected override void OnEnabled()
    {
        if (!IsInstanceValid(Visual) || AnimationNames.Length == 0) return;
        ApplyFrame();
        Visual.Visible = true;
    }

    protected override void OnDisabled()
    {
        if (IsInstanceValid(Visual)) Visual.Visible = false;
    }

    protected override void OnDestroy()
    {
        if (IsInstanceValid(Visual) && !Visual.IsQueuedForDeletion()) Visual.QueueFree();
    }

    protected override void OnUpdate()
    {
        if (!_finished && IsInstanceValid(Visual) && AnimationNames.Length != 0 && PlaybackSpeed != 0)
            Advance(Delta);
    }

    internal void Advance(double delta)
    {
        string name = CurrentAnimation;
        int count = Sprite.GetFrameCount(name);
        var mode = Sprite.GetAnimationLoopMode(name);
        if (_finished || count == 0 || (count == 1 && mode != SpriteFrames.LoopMode.None)) return;
        double frames = delta * Math.Abs(PlaybackSpeed) * Sprite.GetAnimationSpeed(name);
        if (!(frames > 0) || !double.IsFinite(frames)) return;
        _elapsed += frames;
        if (_elapsed < 1) return;
        // A renderer can display one new frame per update. Never skip its frame messages.
        _elapsed = 0;
        var bounds = mode == SpriteFrames.LoopMode.None
            ? new Vector2I(0, count - 1) : Sprite.GetMeta($"bounds_{AnimationIndex}").AsVector2I();
        bool forward = (PlaybackSpeed > 0) != _returning;
        int next = _frame + (forward ? 1 : -1);
        bool end = forward ? next > bounds.Y : next < bounds.X;
        if (end)
        {
            switch (mode)
            {
                case SpriteFrames.LoopMode.Pingpong:
                    _returning = !_returning;
                    next = forward ? Math.Max(bounds.X, bounds.Y - 1) : Math.Min(bounds.Y, bounds.X + 1);
                    break;
                case SpriteFrames.LoopMode.Linear:
                    next = forward ? bounds.X : bounds.Y;
                    break;
                default:
                    _finished = true;
                    next = _frame;
                    break;
            }
        }
        _frame = next;
        Material.AlbedoTexture = Texture;
        string key = $"messages_{AnimationIndex}_{next}";
        var messages = Sprite.HasMeta(key) ? Sprite.GetMeta(key).AsStringArray() : Array.Empty<string>();
        if (end) OnAnimationEnd?.Invoke(name);
        foreach (string message in messages)
        {
            if (!IsInstanceValid(this) || IsQueuedForDeletion()) return;
            OnBroadcastMessage?.Invoke(message);
        }
    }
}

public sealed partial class SboxModels
{
    internal JsonElement? SpriteAsset(string path)
    {
        path = path.Replace('\\', '/');
        if (!path.EndsWith(".sprite", StringComparison.OrdinalIgnoreCase) || AssetFile(path) is not { } resolved) return null;
        return SpriteJson(resolved);
    }

    JsonElement SpriteJson(string path)
    {
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() > 8 * 1024 * 1024) throw new FormatException($"Invalid sprite asset {path}");
        using var document = JsonDocument.Parse(file.GetAsText(), new JsonDocumentOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        return document.RootElement.Clone();
    }
}

public sealed partial class SboxScene
{
    Texture2D SpriteImage(JsonElement frame, SboxModels? models)
    {
        string path = "";
        if (frame.TryGetProperty("Texture", out var texture))
        {
            if (texture.ValueKind == JsonValueKind.String) path = texture.GetString() ?? "";
            else if (texture.ValueKind == JsonValueKind.Object && texture.TryGetProperty("data", out var image) &&
                image.ValueKind == JsonValueKind.Object)
            {
                path = Text(image, "FilePath");
                if (models?.ImageFile(image) is { } generated) return generated;
            }
        }
        if (path.Length != 0 && models?.ResolveTexture(path) is { } resolved) return resolved;
        Warnings.Add($"Unresolved sprite texture {path}, using a placeholder");
        if (path == "textures/particles/base_sprite.vtex")
            return new GradientTexture2D
            {
                Fill = GradientTexture2D.FillEnum.Radial, FillFrom = Vector2.One * 0.5f, FillTo = new Vector2(0.5f, 1),
                Gradient = new Gradient { Colors = new[] { Colors.White, new Color(1, 1, 1, 0) } }
            };
        return new PlaceholderTexture2D { Size = Vector2.One };
    }

    void ImportSpriteRenderer(Node3D node, JsonElement c, SboxModels? models)
    {
        JsonElement source = c;
        if (c.TryGetProperty("Sprite", out var sprite))
        {
            if (sprite.ValueKind == JsonValueKind.String)
            {
                var path = sprite.GetString() ?? "";
                if (models?.SpriteAsset(path) is not { } asset)
                {
                    Warnings.Add($"Unresolved sprite asset {path} on {node.Name}");
                    return;
                }
                source = asset;
            }
            else if (sprite.ValueKind == JsonValueKind.Object)
                source = sprite.TryGetProperty("data", out var data) ? data : sprite;
        }
        var frames = new SpriteFrames();
        frames.RemoveAnimation("default");
        var names = new List<string>();
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Clip(JsonElement clip, bool legacy)
        {
            string name = legacy ? "Default" : Text(clip, "Name", "Default");
            if (name.Length == 0 || !known.Add(name)) throw new FormatException($"Invalid or duplicate sprite animation '{name}'");
            int index = names.Count;
            names.Add(name);
            frames.AddAnimation(name);
            var origin = Values(Text(clip, "Origin", "0.5,0.5"), 2);
            frames.SetMeta($"origin_{index}", new Vector2(origin[0], origin[1]));
            frames.SetAnimationSpeed(name, Math.Max(0, Number(clip, "FrameRate", 15)));
            frames.SetAnimationLoopMode(name, Text(clip, "LoopMode", "Loop") switch
            {
                "PingPong" => SpriteFrames.LoopMode.Pingpong,
                "None" => SpriteFrames.LoopMode.None,
                _ => SpriteFrames.LoopMode.Linear
            });
            if (legacy)
            {
                if (clip.TryGetProperty("Texture", out var texture) && texture.ValueKind == JsonValueKind.String &&
                    models?.ResolveTextureSequence(texture.GetString() ?? "", (int)Number(clip, "Sequence")) is { } sequence)
                {
                    foreach (var frame in sequence.Frames) frames.AddFrame(name, frame);
                    if (!clip.TryGetProperty("LoopMode", out _) && !sequence.IsLooping)
                        frames.SetAnimationLoopMode(name, SpriteFrames.LoopMode.None);
                }
                else frames.AddFrame(name, SpriteImage(clip, models));
            }
            else if (clip.TryGetProperty("Frames", out var items))
            {
                foreach (var frame in items.EnumerateArray())
                {
                    int number = frames.GetFrameCount(name);
                    frames.AddFrame(name, SpriteImage(frame, models));
                    if (!frame.TryGetProperty("BroadcastMessages", out var messages) || messages.ValueKind != JsonValueKind.Array)
                        continue;
                    var custom = new List<string>();
                    foreach (var message in messages.EnumerateArray())
                    {
                        if (message.ValueKind != JsonValueKind.Object) continue;
                        string type = Text(message, "Type", "CustomMessage");
                        if (type == "CustomMessage") custom.Add(Text(message, "Message"));
                        else Warnings.Add($"Skipped sprite event {type} in {name}");
                    }
                    if (custom.Count > 0) frames.SetMeta($"messages_{index}_{number}", custom.ToArray());
                }
            }
            int last = frames.GetFrameCount(name) - 1;
            if (last < 0) throw new FormatException($"Empty sprite animation {name}");
            int start = Math.Clamp((int)Number(clip, "LoopStart", -1), 0, last);
            int end = (int)Number(clip, "LoopEnd", -1);
            frames.SetMeta($"bounds_{index}", new Vector2I(start, end < 0 ? last : Math.Clamp(end, start, last)));
        }
        if (source.ValueKind == JsonValueKind.Object && source.TryGetProperty("Animations", out var clips))
            foreach (var clip in clips.EnumerateArray()) Clip(clip, false);
        else if (c.TryGetProperty("Texture", out _)) Clip(c, true);
        if (names.Count == 0)
        {
            Warnings.Add($"Missing sprite animations on {node.Name}");
            return;
        }
        var size = Values(Text(c, "Size", "10,10"), 2);
        bool flipX = Flag(c, "FlipHorizontal"), flipY = Flag(c, "FlipVertical");
        float feather = Math.Max(0, Number(c, "DepthFeather")) * MetresPerInch;
        var material = new StandardMaterial3D
        {
            ResourceLocalToScene = true,
            AlbedoColor = VisualColor(c, "Color"),
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            BillboardKeepScale = true,
            BillboardMode = Text(c, "Billboard", "Always") switch
            {
                "YOnly" => BaseMaterial3D.BillboardModeEnum.FixedY,
                "None" => BaseMaterial3D.BillboardModeEnum.Disabled,
                _ => BaseMaterial3D.BillboardModeEnum.Enabled
            },
            Transparency = Flag(c, "Opaque") ? BaseMaterial3D.TransparencyEnum.AlphaScissor : BaseMaterial3D.TransparencyEnum.Alpha,
            AlphaScissorThreshold = Math.Clamp(Number(c, "AlphaCutoff", 0.5f), 0, 1),
            BlendMode = Flag(c, "Additive") ? BaseMaterial3D.BlendModeEnum.Add : BaseMaterial3D.BlendModeEnum.Mix,
            ShadingMode = Flag(c, "Lighting") ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded,
            TextureFilter = Text(c, "TextureFilter") == "Point" ? BaseMaterial3D.TextureFilterEnum.Nearest : BaseMaterial3D.TextureFilterEnum.Linear,
            Uv1Scale = new Vector3(flipX ? -1 : 1, flipY ? -1 : 1, 1),
            Uv1Offset = new Vector3(flipX ? 1 : 0, flipY ? 1 : 0, 0),
            TextureRepeat = false,
            ProximityFadeEnabled = feather > 0, ProximityFadeDistance = Math.Max(0.001f, feather),
            DisableFog = Number(c, "FogStrength", 1) <= 0
        };
        var quad = new QuadMesh
        {
            ResourceLocalToScene = true, Material = material,
            Size = new Vector2(Math.Abs(size[0]), Math.Abs(size[1])) * MetresPerInch
        };
        var visual = new MeshInstance3D
        {
            Name = "Sprite", Mesh = quad,
            CastShadow = Flag(c, "Shadows") ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off
        };
        node.AddChild(visual, true);
        visual.Owner = Root;
        string initial = Text(c, "StartingAnimationName", names[0]);
        int selected = names.FindIndex(key => string.Equals(key, initial, StringComparison.OrdinalIgnoreCase));
        var renderer = new SpriteRenderer
        {
            Name = "SpriteRenderer", Sprite = frames, AnimationNames = names.ToArray(),
            AnimationIndex = Math.Max(0, selected), PlaybackSpeed = Number(c, "PlaybackSpeed", 1), Visual = visual
        };
        Attach(node, renderer, c);
        renderer.ApplyFrame();
        if (Flag(c, "Refraction") || VisualColor(c, "OverlayColor", "1,1,1,0").A > 0)
            Warnings.Add($"Sprite refraction or overlay tint on {node.Name} needs a custom material");
    }
}
