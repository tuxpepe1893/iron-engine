using Godot;
using Iron.Gameplay;
using System;

public partial class SpriteimportTest : Node
{
    const string Folder = "user://sprite_import";
    const string Scene = """
        {"GameObjects":[
            {"Name":"Animated","Components":[{"__type":"Sandbox.SpriteRenderer","Sprite":"hero.sprite",
              "__guid":"019a9465-7993-4c1b-bdaf-ad117dcd62bc","StartingAnimationName":"run",
              "Size":"100,50","Color":"0.5,1,0.25,1","PlaybackSpeed":2,"Billboard":"YOnly",
              "TextureFilter":"Point","FlipHorizontal":true,"Opaque":true,"AlphaCutoff":0.4}]},
            {"Name":"Static","Components":[{"__type":"Sandbox.SpriteRenderer","Sprite":{"$compiler":"embed",
              "data":{"Animations":[{"Name":"Default","Frames":[{"Texture":"image.vtex"}]}]}}}]},
            {"Name":"Legacy","Components":[{"__type":"Sandbox.SpriteRenderer","Texture":"b.png"}]}
        ]}
        """;
    const string Asset = """
        {"Animations":[
          {"Name":"Once","LoopMode":"None","FrameRate":10,"Frames":[{"Texture":"b.png"},{"Texture":"a.png"}]},
          {"Name":"Run","Origin":"0,1","FrameRate":10,"LoopMode":"PingPong","LoopStart":1,"LoopEnd":2,
           "Frames":[{"Texture":{"$compiler":"texture","$source":"imagefile","data":{"FilePath":"a.png"}}},
             {"Texture":"b.png","BroadcastMessages":[{"Type":"CustomMessage","Message":"step"}]},
             {"Texture":"a.png"},{"Texture":"b.png"}]},
          {"Name":"Loop","FrameRate":10,"LoopMode":"Loop","Frames":[{"Texture":"a.png"},{"Texture":"b.png"}]},
          {"Name":"Single","FrameRate":10,"LoopMode":"None","Frames":[{"Texture":"a.png"}]}
        ]}
        """;

    static void Write(string name, string data)
    {
        using var file = FileAccess.Open(Folder + "/" + name, FileAccess.ModeFlags.Write);
        file.StoreString(data);
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    public override void _Ready()
    {
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(Folder);
            Write("hero.sprite", Asset);
            Write("image.vtex", """{"Sequences":[{"Source":"a.png"}]}""");
            var a = new GradientTexture1D();
            var b = new GradientTexture2D();
            var models = new SboxModels(Folder, path => path switch { "a.png" => a, "b.png" => b, _ => null });
            var scene = SboxScene.Parse(Scene, models.Resolve);
            var source = (SpriteRenderer)scene.Objects[Guid.Parse("019a9465-7993-4c1b-bdaf-ad117dcd62bc")];
            Check(scene.Warnings.Count == 0 && source.Texture == a && source.CurrentAnimation == "Run", "Selected clip by name");
            Check(source.Quad.Size.IsEqualApprox(new Vector2(2.54f, 1.27f)) &&
                source.Quad.CenterOffset.IsEqualApprox(new Vector3(1.27f, 0.635f, 0)), "Metres and pivot");
            Check(source.Material.BillboardMode == BaseMaterial3D.BillboardModeEnum.FixedY &&
                source.Material.TextureFilter == BaseMaterial3D.TextureFilterEnum.Nearest &&
                source.Material.Uv1Scale.X == -1 && source.Material.AlbedoColor.R == 0.5f &&
                Mathf.IsEqualApprox(source.Material.AlphaScissorThreshold, 0.4f), "Sprite material");
            Check(scene.Root.GetNode<SpriteRenderer>("Static/SpriteRenderer").Texture == a &&
                scene.Root.GetNode<SpriteRenderer>("Legacy/SpriteRenderer").Texture == b, "Embedded, VTEX and legacy frames");
            var packed = new PackedScene();
            Check(packed.Pack(scene.Root) == Error.Ok, "Pack sprite scene");
            scene.Root.Free();
            var copy = packed.Instantiate();
            var second = packed.Instantiate();
            AddChild(copy);
            AddChild(second);
            var sprite = copy.GetNode("Animated").GetComponent<SpriteRenderer>();
            var other = second.GetNode("Animated").GetComponent<SpriteRenderer>();
            int starts = 0, ends = 0, steps = 0;
            sprite.OnAnimationStart = _ => starts++;
            sprite.OnAnimationEnd = _ => ends++;
            sprite.OnBroadcastMessage = message => { if (message == "step") steps++; };
            sprite.Advance(0.05);
            Check(sprite.CurrentFrameIndex == 1 && steps == 1 && sprite.Material.AlbedoTexture == b &&
                other.Material.AlbedoTexture == a, "Frame messages and isolated materials");
            sprite.Advance(0.05);
            sprite.Advance(0.05);
            Check(sprite.CurrentFrameIndex == 1 && ends == 1 && steps == 2, "Bounded ping pong");
            sprite.PlayAnimation(0);
            for (int i = 0; i < 4; i++) sprite.Advance(0.05);
            Check(sprite.CurrentAnimation == "Once" && sprite.CurrentFrameIndex == 1 && starts == 1 && ends == 2 &&
                sprite.Quad.CenterOffset.IsZeroApprox(), "One-shot completion and pivot reset");
            sprite.PlayAnimation("loop");
            sprite.PlaybackSpeed = -1;
            sprite.Advance(0.1);
            Check(sprite.CurrentFrameIndex == 1 && ends == 3, "Backwards loop wraps");
            sprite.PlayAnimation("Single");
            sprite.Advance(0.1);
            sprite.Advance(0.1);
            Check(ends == 4, "Static one-shot completes exactly once");
            sprite.Enabled = false;
            Check(!sprite.Visual.Visible && other.Visual.Visible, "Independent visibility");
            GD.Print("IRON_GAMEPLAY_SPRITEIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
