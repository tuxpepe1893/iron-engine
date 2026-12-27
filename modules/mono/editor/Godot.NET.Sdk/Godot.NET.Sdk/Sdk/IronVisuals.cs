#nullable enable
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Iron.Gameplay;

public sealed partial class SboxScene
{
    static Color VisualColor(JsonElement source, string key, string fallback = "1,1,1,1")
    {
        var channels = Values(Text(source, key, fallback), 4);
        return new Color(channels[0], channels[1], channels[2], channels[3]);
    }

    void ImportText(Node3D owner, JsonElement data)
    {
        var scope = data.TryGetProperty("TextScope", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? nested : data;
        float size = Math.Clamp(Number(scope, "FontSize", 32), 1, 1024);
        int pixels = Mathf.RoundToInt(size);
        float scale = Math.Max(0, Number(data, "Scale", 1));
        var label = new Label3D { Name = "Text" };
        Attach(owner, label, data);
        label.Text = Text(scope, "Text");
        label.Modulate = VisualColor(scope, "TextColor", Text(scope, "Color", "1,1,1,1"));
        label.Font = new SystemFont
        {
            FontNames = new[] { Text(scope, "FontName", Text(scope, "FontFamily", "Poppins")) },
            FontWeight = (int)Math.Clamp(Number(scope, "FontWeight", 400), 100, 999),
            FontItalic = Flag(scope, "FontItalic"),
            AllowSystemFallback = true
        };
        label.FontSize = pixels;
        label.Visible = scale > 0;
        label.PixelSize = MetresPerInch * (scale > 0 ? scale : 1) * size / pixels;
        label.LineSpacing = size * (Number(scope, "LineHeight", 1) - 1);
        label.OutlineSize = 0;
        if (scope.TryGetProperty("Outline", out var outline) && outline.ValueKind == JsonValueKind.Object && Flag(outline, "Enabled"))
        {
            label.OutlineSize = Mathf.RoundToInt(Math.Clamp(Number(outline, "Size"), 0, 128));
            label.OutlineModulate = VisualColor(outline, "Color", "0,0,0,1");
        }
        label.HorizontalAlignment = Text(data, "HorizontalAlignment", Text(data, "TextAlignment")) switch
        {
            "Left" => HorizontalAlignment.Left,
            "Right" => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        label.VerticalAlignment = Text(data, "VerticalAlignment") switch
        {
            "Top" => VerticalAlignment.Top,
            "Bottom" => VerticalAlignment.Bottom,
            _ => VerticalAlignment.Center
        };
        label.Billboard = Text(data, "Billboard") switch
        {
            "Always" => BaseMaterial3D.BillboardModeEnum.Enabled,
            "YOnly" => BaseMaterial3D.BillboardModeEnum.FixedY,
            _ => BaseMaterial3D.BillboardModeEnum.Disabled
        };
    }

    private readonly List<(Node3D Owner, JsonElement Data)> _postEffects = new();
    private readonly List<(Node3D Owner, Camera3D Camera, JsonElement Data)> _cameraSettings = new();

    private static bool IsPostEffect(string type) => type is "Sandbox.Bloom" or "Sandbox.AmbientOcclusion" or
        "Sandbox.DepthOfField" or "Sandbox.Tonemapping" or "Sandbox.ColorAdjustments" or "Sandbox.ColorGrading";

    // A camera's environment replaces the entire world resource. Resolve world defaults first,
    // then copy them only for cameras that need overrides. BindSky runs after these resources exist.
    private void BindPostProcessing(SboxModels? models)
    {
        var cameras = _cameraSettings.Select(item => item.Owner).ToHashSet();
        var global = _postEffects.Where(item => !cameras.Contains(item.Owner)).ToList();
        var local = _postEffects.Where(item => cameras.Contains(item.Owner)).ToLookup(item => item.Owner);
        WorldEnvironment? world = null;
        JsonElement? globalGrade = null;
        float globalHue = 0;
        if (global.Count > 0)
        {
            world = new WorldEnvironment { Name = Text(global[0].Data, "__type")[8..], Environment = new Godot.Environment() };
            Attach(global[0].Owner, world, global[0].Data);
            CameraAttributesPractical? attributes = null;
            foreach (var (owner, data) in global)
            {
                Apply(owner, data, world.Environment, ref attributes, ref globalGrade, ref globalHue, !data.Equals(global[0].Data));
            }
            world.CameraAttributes = attributes;
            Grade(world.Environment, globalGrade, globalHue, models);
        }

        foreach (var (owner, camera, data) in _cameraSettings)
        {
            if (!Flag(data, "EnablePostProcessing", true))
            {
                camera.Environment = new Godot.Environment();
                camera.Attributes = new CameraAttributesPractical();
                foreach (var item in local[owner]) UnhandledComponents.Add((owner, item.Data.Clone()));
                continue;
            }
            bool manual = data.TryGetProperty("AutoExposure", out var exposure) && exposure.ValueKind == JsonValueKind.Object;
            if (!manual && !local.Contains(owner)) continue;
            var attributes = world?.CameraAttributes?.Duplicate() as CameraAttributesPractical;
            if (manual) ApplyExposure(attributes ??= new CameraAttributesPractical(), exposure, true);
            if (local.Contains(owner))
            {
                camera.Environment = world?.Environment.Duplicate() as Godot.Environment ?? new Godot.Environment();
                var grade = globalGrade;
                float hue = globalHue;
                foreach (var item in local[owner])
                    Apply(owner, item.Data, camera.Environment, ref attributes, ref grade, ref hue, true);
                if (!Nullable.Equals(grade, globalGrade) || hue != globalHue)
                    Grade(camera.Environment, grade, hue, models);
            }
            if (attributes != null) camera.Attributes = attributes;
        }
        _postEffects.Clear();
        _cameraSettings.Clear();
    }

    private void Apply(Node3D owner, JsonElement data, Godot.Environment environment,
        ref CameraAttributesPractical? attributes, ref JsonElement? grade, ref float hue, bool attach)
    {
        string name = Text(data, "__type")[8..];
        switch (name)
        {
            case "Bloom":
                ApplyBloom(environment, data);
                break;
            case "AmbientOcclusion":
                // Version 1 of the upstream component reset the obsolete pre-GTAO fields.
                bool legacy = Number(data, "__version", 2) < 1;
                float intensity = legacy ? 1 : Math.Max(0, Number(data, "Intensity", 1));
                environment.SsaoEnabled = intensity > 0;
                environment.SsaoRadius = Math.Max(1, legacy ? 128 : Number(data, "Radius", 128)) * MetresPerInch;
                environment.SsaoIntensity = intensity;
                environment.SsaoPower = Math.Clamp(intensity * 4, .01f, 8);
                break;
            case "DepthOfField":
                attributes ??= new CameraAttributesPractical();
                float focus = Math.Max(0, Number(data, "FocalDistance", 200)) * MetresPerInch;
                float transition = Math.Max(.001f, Number(data, "FocusRange", 15000) * MetresPerInch);
                attributes.DofBlurAmount = Math.Clamp(Number(data, "BlurSize", 30) / 100, 0, 1);
                attributes.DofBlurNearEnabled = Flag(data, "FrontBlur") && attributes.DofBlurAmount > 0;
                attributes.DofBlurFarEnabled = Flag(data, "BackBlur", true) && attributes.DofBlurAmount > 0;
                attributes.DofBlurNearDistance = attributes.DofBlurFarDistance = focus;
                attributes.DofBlurNearTransition = attributes.DofBlurFarTransition = transition;
                break;
            case "Tonemapping":
                environment.TonemapMode = Text(data, "Mode") switch
                {
                    "ACES" => Godot.Environment.ToneMapper.Aces,
                    "ReinhardJodie" => Godot.Environment.ToneMapper.Reinhardt,
                    "Linear" => Godot.Environment.ToneMapper.Linear,
                    "AgX" => Godot.Environment.ToneMapper.Agx,
                    _ => Godot.Environment.ToneMapper.Filmic
                };
                ApplyExposure(attributes ??= new CameraAttributesPractical(), data, false);
                if (data.TryGetProperty("CurveMaterial", out var custom) && custom.ValueKind != JsonValueKind.Null)
                    Warnings.Add($"Unsupported custom tone mapping material on {owner.Name}");
                break;
            case "ColorAdjustments":
                float blend = Math.Clamp(Number(data, "Blend", 1), 0, 1);
                float Adjust(string key) => Mathf.Lerp(1, Math.Clamp(Number(data, key, 1), 0, 2), blend);
                environment.AdjustmentEnabled = true;
                environment.AdjustmentBrightness = Adjust("Brightness");
                environment.AdjustmentContrast = Adjust("Contrast");
                environment.AdjustmentSaturation = Adjust("Saturation");
                hue = Number(data, "HueRotate") * blend / 360;
                break;
            case "ColorGrading":
                grade = data;
                break;
        }
        if (!attach) return;
        var handle = new Node { Name = name };
        Attach(owner, handle, data);
        handle.SetMeta("environment", environment);
        if (attributes != null) handle.SetMeta("camera_attributes", attributes);
    }

    private static void ApplyExposure(CameraAttributesPractical attributes, JsonElement data, bool camera)
    {
        float compensation = Number(data, camera ? "Compensation" : "ExposureCompensation");
        if (!camera && Number(data, "__version", 3) < 3 &&
            Text(data, "Mode", "HableFilmic") is "HableFilmic" or "Legacy")
            compensation += Number(data, "ExposureBias") * .5f;
        attributes.AutoExposureEnabled = Flag(data, camera ? "Enabled" : "AutoExposureEnabled", !camera);
        attributes.ExposureMultiplier = Mathf.Pow(2, Math.Clamp(compensation, -10, 10));
        attributes.AutoExposureSpeed = Math.Max(0, Number(data, "Rate", 1));
        // Approximate source gain bounds with a middle-gray target. Practical attributes convert
        // ISO to scene luminance by multiplying by 0.125 / sensitivity, so the bounds invert.
        const float gray = .18f;
        float minimum = Math.Max(.001f, Number(data, "MinimumExposure", 1));
        float maximum = Math.Max(minimum, Number(data, "MaximumExposure", 3));
        float scale = gray * attributes.ExposureSensitivity / .125f;
        attributes.AutoExposureScale = gray;
        attributes.AutoExposureMinSensitivity = scale / maximum;
        attributes.AutoExposureMaxSensitivity = scale / minimum;
    }

    // Bake s&box's horizontal 16-slice strip and optional grading curves into Borealis' RGB volume.
    private void Grade(Godot.Environment environment, JsonElement? grade, float hue, SboxModels? models)
    {
        string method = grade is { } g ? Text(g, "GradingMethod", "None") : "None";
        string space = grade is { } s ? Text(s, "ColorSpace", "None") : "None";
        float blend = grade is { } b ? Math.Clamp(Number(b, "BlendFactor", 1), 0, 1) : 0;
        environment.AdjustmentColorCorrection = null;
        if (hue == 0 && (blend == 0 || (method == "None" && space == "None"))) return;
        string path = method == "LUT" && grade is { } source ? Text(source, "LookupTexture").Replace('\\', '/') : "";
        using var strip = method == "LUT" && blend > 0 && path.Length > 0 ? models?.ResolveTexture(path)?.GetImage() : null;
        if (method == "LUT" && blend > 0 && (strip == null || strip.GetWidth() != 256 || strip.GetHeight() != 16 ||
            (strip.IsCompressed() && strip.Decompress() != Error.Ok)))
        {
            Warnings.Add($"Expected a 256 by 16 color grading texture for '{path}'");
            if (hue == 0 && space == "None") return;
            method = "None";
        }
        var temperature = method == "TemperatureControl" && grade is { } t ? Temperature(Number(t, "ColorTempK", 6500)) : Colors.White;
        Curve? Channel(string key) => grade is { } item && item.TryGetProperty(key + "Curve", out var curve) ?
            ParticleCurve(curve) : null;
        var a = Channel(space == "HSV" ? "Hue" : "Red");
        var bChannel = Channel(space == "HSV" ? "Saturation" : "Green");
        var c = Channel(space == "HSV" ? "Value" : "Blue");
        Color Map(int x, int y, int z)
        {
            var original = new Color(x / 15f, y / 15f, z / 15f);
            var color = method == "LUT" && blend > 0 ? strip!.GetPixel(z * 16 + x, y) : original * temperature;
            if (space == "RGB")
                color = new Color(a?.Sample(color.R) ?? color.R, bChannel?.Sample(color.G) ?? color.G, c?.Sample(color.B) ?? color.B);
            if (space == "HSV")
            {
                color.ToHsv(out var h, out var sat, out var val);
                color = Color.FromHsv(a?.Sample(h) ?? h, bChannel?.Sample(sat) ?? sat, c?.Sample(val) ?? val);
            }
            color = original.Lerp(color, blend);
            if (hue != 0)
            {
                color.ToHsv(out var h, out var sat, out var val);
                color = Color.FromHsv(Mathf.PosMod(h + hue, 1), sat, val);
            }
            color.A = 1;
            return color;
        }
        var slices = new Godot.Collections.Array<Image>();
        for (int z = 0; z < 16; ++z)
        {
            var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
            for (int y = 0; y < 16; ++y)
                for (int x = 0; x < 16; ++x)
                    image.SetPixel(x, y, Map(x, y, z));
            slices.Add(image);
        }
        var lut = new ImageTexture3D();
        if (lut.Create(Image.Format.Rgba8, 16, 16, 16, false, slices) != Error.Ok)
            throw new FormatException("Failed to create the color grading volume");
        environment.AdjustmentEnabled = true;
        environment.AdjustmentColorCorrection = lut;
    }

    private static Color Temperature(float kelvin)
    {
        float t = Math.Clamp(kelvin, 1000, 40000) / 100;
        float red = t <= 66 ? 1 : 1.2929362f * MathF.Pow(t - 60, -.13320476f);
        float green = t <= 66 ? .39008158f * MathF.Log(t) - .63184144f : 1.1298909f * MathF.Pow(t - 60, -.07551485f);
        float blue = t >= 66 ? 1 : t <= 19 ? 0 : .5432068f * MathF.Log(t - 10) - 1.1962541f;
        return new Color(Math.Clamp(red, 0, 1), Math.Clamp(green, 0, 1), Math.Clamp(blue, 0, 1));
    }

    private static void ApplyBloom(Godot.Environment environment, JsonElement data)
    {
        float strength = Math.Max(0, Number(data, "Strength", 1));
        float threshold = Math.Max(0, Number(data, "Threshold", 1));
        if (Number(data, "__version") < 1 && data.TryGetProperty("Threshold", out _))
            threshold = 1 + threshold * 0.5f;
        environment.GlowEnabled = strength > 0;
        environment.GlowBloom = 0;
        environment.GlowIntensity = strength * 0.5f;
        environment.GlowHdrThreshold = threshold;
        environment.GlowHdrScale = Math.Clamp(Number(data, "SoftKnee", Number(data, "ThresholdWidth", 0.5f)), 0, 1);
        environment.GlowBlendMode = Text(data, "Mode") switch
        {
            "Screen" => Godot.Environment.GlowBlendModeEnum.Screen,
            "Blur" => Godot.Environment.GlowBlendModeEnum.Replace,
            _ => Godot.Environment.GlowBlendModeEnum.Additive
        };
        float scatter = Math.Clamp(Number(data, "Scatter", 0.7f), 0, 1);
        environment.GlowNormalized = true;
        for (int i = 0; i < 7; ++i) environment.SetGlowLevel(i, i == 0 ? 1 : Mathf.Pow(scatter, i));
    }

    (Node3D Owner, JsonElement Data)? _pendingSky;

    void BindSky(Func<string, PanoramaSkyMaterial?>? resolve)
    {
        if (_pendingSky is not { } pending) return;
        _pendingSky = null;
        string path = Text(pending.Data, "SkyMaterial");
        if (resolve?.Invoke(path) is not { Panorama: not null } source)
        {
            Warnings.Add($"Unresolved sky material {path} on {pending.Owner.Name}");
            UnhandledComponents.Add((pending.Owner, pending.Data.Clone()));
            return;
        }
        var tint = VisualColor(pending.Data, "Tint");
        if (!Mathf.IsEqualApprox(tint.R, tint.G) || !Mathf.IsEqualApprox(tint.R, tint.B))
            Warnings.Add($"Using luminance for colored sky tint on {pending.Owner.Name}");
        var panorama = (PanoramaSkyMaterial)source.Duplicate();
        panorama.EnergyMultiplier *= Math.Max(0, tint.Luminance);
        var sky = new Sky { SkyMaterial = panorama };
        var environments = Root.FindChildren("*", "WorldEnvironment", true, false);
        Godot.Environment world;
        if (environments.Count == 0)
        {
            world = new Godot.Environment();
            Attach(pending.Owner, new WorldEnvironment { Name = "Sky", Environment = world }, pending.Data);
        }
        else
        {
            world = ((WorldEnvironment)environments[0]).Environment;
            var handle = new Node { Name = "Sky" };
            Attach(pending.Owner, handle, pending.Data);
            handle.SetMeta("environment", world);
        }
        void Apply(Godot.Environment environment)
        {
            environment.Sky = sky;
            environment.BackgroundMode = Godot.Environment.BGMode.Sky;
        }
        Apply(world);
        foreach (Camera3D camera in Root.FindChildren("*", "Camera3D", true, false))
            if (camera.Environment != null) Apply(camera.Environment);
    }
}
