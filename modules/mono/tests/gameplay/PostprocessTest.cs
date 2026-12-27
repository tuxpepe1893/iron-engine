using Godot;
using Iron.Gameplay;
using System;

public partial class PostprocessTest : Node
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            using var image = Image.CreateEmpty(256, 16, false, Image.Format.Rgba8);
            for (int z = 0; z < 16; ++z)
                for (int y = 0; y < 16; ++y)
                    for (int x = 0; x < 16; ++x)
                        image.SetPixel(z * 16 + x, y, new Color(z / 15f, x / 15f, y / 15f));
            var texture = ImageTexture.CreateFromImage(image);
            var models = new SboxModels("user://", path => path == "test.png" ? texture : null);
            var scene = SboxScene.Parse("""
                {"GameObjects":[{"Name":"View","Components":[
                    {"__type":"Sandbox.AmbientOcclusion","__version":1,"Intensity":1,"Radius":1024,
                     "__guid":"40376a66-013d-4634-b807-971249115973"},
                    {"__type":"Sandbox.DepthOfField","BlurSize":94,"FocalDistance":1500,"FocusRange":1000,
                     "FrontBlur":true,"BackBlur":true},
                    {"__type":"Sandbox.Tonemapping","__version":3,"Mode":"AgX","ExposureCompensation":1,
                     "AutoExposureEnabled":true,"MaximumExposure":3,"MinimumExposure":1,"Rate":2},
                    {"__type":"Sandbox.ColorGrading","GradingMethod":"LUT","LookupTexture":"test.png","BlendFactor":0.5},
                    {"__type":"Sandbox.CameraComponent"}
                ]},{"Name":"World","Components":[
                    {"__type":"Sandbox.Bloom","Strength":1},
                    {"__type":"Sandbox.ColorAdjustments","Brightness":1.6,"Blend":0.5},
                    {"__type":"Sandbox.Tonemapping","Mode":"ACES","AutoExposureEnabled":false}
                ]},{"Name":"Other","Components":[
                    {"__type":"Sandbox.CameraComponent","AutoExposure":{"Enabled":true,"Rate":4}}
                ]},{"Name":"Off","Components":[
                    {"__type":"Sandbox.CameraComponent","EnablePostProcessing":false}
                ]}]}
                """, models.Resolve);
            var world = scene.Root.GetNode<WorldEnvironment>("World/Bloom");
            var view = scene.Root.GetNode<Camera3D>("View/Camera");
            var env = view.Environment;
            Check(scene.Root.FindChildren("*", "WorldEnvironment", true, false).Count == 1 &&
                env != world.Environment && env.GlowEnabled && env.AdjustmentEnabled &&
                Mathf.IsEqualApprox(env.AdjustmentBrightness, 1.3f), "inherit shared world effects");
            Check(env.SsaoEnabled && Mathf.IsEqualApprox(env.SsaoRadius, 26.0096f) &&
                !world.Environment.SsaoEnabled && world.Environment.TonemapMode == Godot.Environment.ToneMapper.Aces &&
                env.TonemapMode == Godot.Environment.ToneMapper.Agx, "camera effect isolation");
            Check(scene.Objects[Guid.Parse("40376a66-013d-4634-b807-971249115973")].GetMeta("environment").AsGodotObject() == env,
                "effect GUID maps to camera resource");
            var attrs = (CameraAttributesPractical)view.Attributes;
            Check(attrs.DofBlurNearEnabled && attrs.DofBlurFarEnabled && Mathf.IsEqualApprox(attrs.DofBlurAmount, .94f) &&
                Mathf.IsEqualApprox(attrs.DofBlurFarDistance, 38.1f) &&
                Mathf.IsEqualApprox(attrs.DofBlurNearTransition, 25.4f), "depth of field in metres");
            Check(attrs.AutoExposureEnabled && attrs.ExposureMultiplier == 2 && attrs.AutoExposureSpeed == 2 &&
                Mathf.IsEqualApprox(attrs.AutoExposureMinSensitivity * 3, attrs.AutoExposureMaxSensitivity) &&
                !world.CameraAttributes.AutoExposureEnabled, "exposure and gain limits");
            var other = scene.Root.GetNode<Camera3D>("Other/Camera");
            Check(other.Attributes.AutoExposureEnabled && other.Attributes.AutoExposureSpeed == 4 &&
                !scene.Root.GetNode<Camera3D>("Off/Camera").Environment.GlowEnabled, "camera settings");
            var cube = env.AdjustmentColorCorrection as ImageTexture3D;
            Check(cube != null && cube.GetDepth() == 16 && cube.GetWidth() == 16, "grading cube");
            if (DisplayServer.GetName() != "headless")
            {
                var color = cube.GetData()[15].GetPixel(0, 0);
                Check(Math.Abs(color.R - .5f) < .01f && Math.Abs(color.B - .5f) < .01f && color.G == 0,
                    "strip axes and LUT blend");
            }
            scene.Root.Free();
            GD.Print("IRON_GAMEPLAY_POSTPROCESS_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
