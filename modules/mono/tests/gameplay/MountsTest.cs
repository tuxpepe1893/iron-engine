using Godot;
using Iron.Gameplay;
using System;

public partial class MountsTest : Node
{
    static void Write(string path, string data)
    {
        DirAccess.MakeDirRecursiveAbsolute(path.GetBaseDir());
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        file.StoreString(data);
    }

    public override void _Ready()
    {
        try
        {
            string root = "user://mounts-" + Guid.NewGuid().ToString("N");
            string assets = root + "/Assets", first = root + "/Shared", second = root + "/Common";
            Write(root + "/game.sbproj", """{"Metadata":{"StartupScene":"levels/main.scene"}}""");
            Write(first + "/Levels/Main.scene", """{"GameObjects":[{"__Prefab":"unit.prefab"},{"__Prefab":"lamp.prefab"}]}""");
            Write(assets + "/Unit.Prefab", """{"RootObject":{"Name":"Local"}}""");
            Write(first + "/unit.prefab", "{}");
            Write(first + "/Lamp.prefab", """{"RootObject":{"Name":"First","Components":[{"__type":"Sandbox.ModelRenderer","Model":"props/stone.vmdl"}]}}""");
            Write(second + "/lamp.prefab", "{}");
            Write(second + "/Props/Stone.vmdl", """
                { rootNode = { children = [{ _class = "RenderMeshList" children = [
                    { _class = "RenderPrimitiveBox" name = "box" dimensions = [10,20,30] }
                ] }] } }
                """);
            var scene = SboxScene.LoadProject(root + "/game.sbproj", assetMounts: [first, second]);
            if (!scene.Root.HasNode("Local") || scene.Root.GetNode<MeshInstance3D>("First/Model").Mesh == null ||
                scene.Warnings.Count != 0) throw new Exception("Asset priority or fallback failed " + string.Join(", ", scene.Warnings));
            scene.Root.Free();
            var models = new SboxModels(assets, assetMounts: [first, second]);
            if (models.AssetFile("../Common/Props/Stone.vmdl") != null || models.AssetFile(second + "/Props/Stone.vmdl") != null)
                throw new Exception("Invalid virtual asset path accepted");
            GD.Print("IRON_GAMEPLAY_MOUNTS_PASS");
            GetTree().Quit();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
            GetTree().Quit(1);
        }
    }
}
