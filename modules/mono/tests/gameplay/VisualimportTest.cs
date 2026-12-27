using Godot;
using Iron.Gameplay;
using System;

public partial class VisualimportTest : Node
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            using var image = Image.CreateEmpty(8, 4, false, Image.Format.Rgba8);
            image.Fill(Colors.SkyBlue);
            const string folder = "user://sky_import";
            DirAccess.MakeDirRecursiveAbsolute(folder);
            Check(image.SavePng(folder + "/panorama.png") == Error.Ok, "sky PNG");
            using (var file = Godot.FileAccess.Open(folder + "/sky.vmat", Godot.FileAccess.ModeFlags.Write))
                file.StoreString("""
                    Layer0
                    {
                        shader "shaders/sky.shader"
                        SkyTexture "panorama.png"
                        g_flBrightnessExposureBias "1"
                    }
                    """);
            var models = new SboxModels(folder);
            var scene = SboxScene.Parse("""
                {"GameObjects":[{"Name":"View","Components":[
                    {"__type":"Sandbox.SkyBox2D","SkyMaterial":"sky.vmat","Tint":"0.5,0.5,0.5,1"},
                    {"__type":"Sandbox.Bloom","Strength":1.5,"Threshold":0.5,"Mode":"Screen"},
                    {"__type":"Sandbox.CameraComponent"},
                    {"__type":"Sandbox.TextRenderer","FontFamily":"sans-serif","FontWeight":800,"FontSize":24,
                     "Text":"First","Color":"1,0.5,0.25,1","TextAlignment":"Left","Scale":2}
                ]},{"Name":"World","Components":[
                    {"__type":"Sandbox.Bloom","__version":1,"Strength":0,"Threshold":0.75},
                    {"__type":"Sandbox.TextRenderer","VerticalAlignment":"Bottom","Billboard":"YOnly",
                     "TextScope":{"Text":"Label\nTwo","FontSize":19.5,"FontName":"sans-serif",
                                  "TextColor":"1,1,1,0.5","Outline":{"Enabled":true,"Size":3,"Color":"0,0,1,1"}}}
                ]}]}
                """, resolveSky: models.ResolveSky);
            try
            {
                Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
                var local = scene.Root.GetNode<Camera3D>("View/Camera").Environment;
                Check(local.GlowEnabled && Mathf.IsEqualApprox(local.GlowHdrThreshold, 1.25f)
                    && Mathf.IsEqualApprox(local.GlowIntensity, 0.75f)
                    && local.GlowBlendMode == Godot.Environment.GlowBlendModeEnum.Screen, "camera bloom");
                var world = scene.Root.GetNode<WorldEnvironment>("World/Bloom").Environment;
                Check(!world.GlowEnabled && Mathf.IsEqualApprox(world.GlowHdrThreshold, 0.75f), "global bloom");
                Check(world.Sky != null && local.Sky == world.Sky && world.BackgroundMode == Godot.Environment.BGMode.Sky
                    && world.Sky.SkyMaterial is PanoramaSkyMaterial sky && sky.Panorama.GetWidth() == 8
                    && Mathf.IsEqualApprox(sky.EnergyMultiplier, 1), "shared camera and world panorama");
                var first = scene.Root.GetNode<Label3D>("View/Text");
                Check(first.Text == "First" && first.Font is SystemFont { FontWeight: 800 }
                    && first.HorizontalAlignment == HorizontalAlignment.Left && Mathf.IsEqualApprox(first.PixelSize, 0.0508f),
                    "legacy text");
                var label = scene.Root.GetNode<Label3D>("World/Text");
                Check(label.Text == "Label\nTwo" && label.VerticalAlignment == VerticalAlignment.Bottom
                    && label.Billboard == BaseMaterial3D.BillboardModeEnum.FixedY && label.OutlineSize == 3
                    && label.OutlineModulate.B == 1 && Mathf.IsEqualApprox(label.Modulate.A, 0.5f)
                    && Mathf.IsEqualApprox(label.PixelSize * label.FontSize, 19.5f * 0.0254f), "nested text");
                using var packed = new PackedScene();
                Check(packed.Pack(scene.Root) == Error.Ok, "pack");
                var restored = packed.Instantiate();
                try { Check(restored.GetNode<Camera3D>("View/Camera").Environment.GlowEnabled, "restore"); }
                finally { restored.Free(); }
            }
            finally { scene.Root.Free(); }
            GD.Print("IRON_GAMEPLAY_VISUALIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
