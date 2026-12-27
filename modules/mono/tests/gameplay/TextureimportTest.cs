using Godot;
using Iron.Gameplay;
using System;

public partial class TextureimportTest : Node
{
    const string Root = "user://texture_import";

    static void Write(string file, string text)
    {
        using var stream = FileAccess.Open(Root + "/" + file, FileAccess.ModeFlags.Write);
        stream.StoreString(text);
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static Color Pixel(Texture2D texture)
    {
        using var data = texture.GetImage();
        return data.GetPixel(0, 0);
    }

    public override void _Ready()
    {
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(Root + "/Textures");
            using var image = Image.CreateEmpty(4, 2, false, Image.Format.Rgba8);
            image.FillRect(new Rect2I(0, 0, 2, 1), Colors.Red);
            image.FillRect(new Rect2I(2, 0, 2, 1), Colors.Blue);
            image.FillRect(new Rect2I(0, 1, 2, 1), Colors.White);
            image.FillRect(new Rect2I(2, 1, 2, 1), Colors.Black);
            Check(image.SavePng(Root + "/Textures/Sheet.png") == Error.Ok, "source pixels");
            Write("icon.vtex", """
                {"$compiler":"texture","$source":"imagefile",
                 "data":{"FilePath":"textures/sheet.png","FlipHorizontal":true,"Lossless":true},"compiled":null}
                """);
            Write("anim.vtex", """
                {"Images":null,"Sequences":[
                  {"Source":"Textures/Sheet.png","IsLooping":false,"FlipBook":true,"Columns":2,"Rows":2,"Frames":3},
                  {"Source":"icon.vtex_c","IsLooping":true,"FlipBook":false,"Columns":0,"Rows":0,"Frames":64}
                ],"OutputTypeString":"2D","OutputMipAlgorithm":"None"}
                """);
            Write("Textures/mask.vtex", """
                <!-- dmx encoding keyvalues2_noids 1 format vtex 1 -->
                "CDmeVtex"
                {
                    "m_inputTextureArray" "element_array" [
                        "CDmeInputTexture" { "m_fileName" "string" "./Sheet.png" }
                    ]
                    "m_outputTypeString" "string" "2D"
                    "m_textureOutputChannelArray" "element_array" [
                        "CDmeTextureOutputChannel" { "m_srcChannels" "string" "rrr" "m_dstChannels" "string" "rgb" }
                    ]
                }
                """);
            Write("panel.vmat", """Layer0 { TextureColor "icon.vtex" TextureRoughness "Textures/mask.vtex" }""");
            var models = new SboxModels(Root);
            var material = models.ResolveMaterial("panel.vmat");
            Check(material != null && Pixel(material.AlbedoTexture) == Colors.Blue &&
                Pixel(material.RoughnessTexture) == Colors.White, "image generator, DMX channels and material");
            Check(models.ResolveTexture("icon.vtex_c") == material.AlbedoTexture &&
                Pixel(models.ResolveTexture("textures/sheet.png")) == Colors.Red, "cache and independent source pixels");
            var clip = models.ResolveTextureSequence("anim.vtex");
            Check(clip != null && !clip.IsLooping && clip.Frames.Count == 3 && clip.Frames[0].GetWidth() == 2 &&
                clip.Frames[0].GetHeight() == 1 && Pixel(clip.Frames[1]) == Colors.Blue &&
                Pixel(clip.Frames[2]) == Colors.White && models.ResolveTexture("anim.vtex") == clip.Frames[0],
                "flipbook order and frame count");
            var second = models.ResolveTextureSequence("anim.vtex", 1);
            Check(second != null && second.IsLooping && second.Frames.Count == 1 &&
                second.Frames[0] == material.AlbedoTexture, "non-flipbook sequence");
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Hero","Components":[{"__type":"Sandbox.SpriteRenderer","Texture":"anim.vtex"}]},
                    {"Name":"Still","Components":[{"__type":"Sandbox.SpriteRenderer","Texture":{
                         "$compiler":"texture","$source":"imagefile","data":{"FilePath":"Textures/Sheet.png","FlipVertical":true}}}]}
                ]}
                """, models.Resolve);
            try
            {
                var hero = scene.Root.GetNode<SpriteRenderer>("Hero/SpriteRenderer");
                Check(hero.Sprite.GetFrameCount("Default") == 3 &&
                    hero.Sprite.GetAnimationLoopMode("Default") == SpriteFrames.LoopMode.None &&
                    hero.Sprite.GetFrameTexture("Default", 1) == clip.Frames[1], "sprite flipbook");
                Check(Pixel(scene.Root.GetNode<SpriteRenderer>("Still/SpriteRenderer").Texture) == Colors.White,
                    "embedded image generator");
                Check(models.Warnings.Count == 0 && scene.Warnings.Count == 0, "unexpected texture warning");
            }
            finally { scene.Root.Free(); }
            Write("cycle.vtex", """{"Sequences":[{"Source":"cycle.vtex"}]}""");
            Write("invalid.vtex", """{"Sequences":[{"Source":"Textures/Sheet.png","FlipBook":true,"Columns":0,"Rows":2}]}""");
            Write("escape.vtex", """{"$compiler":"texture","$source":"imagefile","data":{"FilePath":"../outside.png"}}""");
            var custom = new SboxModels(Root, path => path == "../outside.png" ? material.AlbedoTexture : null);
            Check(models.ResolveTexture("cycle.vtex") == null && models.ResolveTexture("invalid.vtex") == null &&
                custom.ResolveTexture("escape.vtex") == null && models.Warnings.Count >= 2, "invalid descriptors");
            GD.Print("IRON_GAMEPLAY_TEXTUREIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
