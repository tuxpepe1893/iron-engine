using Godot;
using Iron.Gameplay;
using System;
using System.Collections.Generic;

public partial class MaterialimportTest : Node
{
    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    private static void Write(string path, string text)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        file.StoreString(text);
    }

    public override void _Ready()
    {
        try
        {
            using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgb8);
            image.Fill(Colors.White);
            var texture = ImageTexture.CreateFromImage(image);
            var warnings = new List<string>();
            int calls = 0;
            var material = SboxModels.ParseMaterial("""
                // Both quoted and bare keys occur in text materials.
                "Layer0" {
                    "shader" "shaders/complex.shader"
                    "g_vColorTint" "[0.5 0.25 1 0]"
                    TextureColor "maps/main.tga"
                    TextureRoughness "[0.8 0.8 0.8 0]"
                    g_flRoughnessScaleFactor "0.5"
                    g_flMetalness 0.75
                    TextureNormal "maps/normal.png"
                    TextureAmbientOcclusion "../invalid.png"
                    F_ALPHA_TEST 1
                    g_flAlphaTestReference 0.3
                    F_RENDER_BACKFACES 1
                    g_vTexCoordScale "[2 3]"
                    g_vTexCoordOffset "[0.25 0.5]"
                    F_SELF_ILLUM 1
                    g_vSelfIllumTint "[1 0 0 0]"
                    g_flSelfIllumBrightness 4
                    DynamicParams { g_flSelfIllumBrightness "sin(Time)" }
                }
                """, name =>
            {
                Check(name is "maps/main.tga" or "maps/normal.png", "Texture callback received an invalid path");
                calls++;
                return texture;
            }, warnings.Add);
            Check(calls == 2 && warnings.Count == 1 && material.AlbedoTexture == texture &&
                material.NormalEnabled && material.NormalTexture == texture && !material.AOEnabled, "Texture resolution");
            Check(material.AlbedoColor.IsEqualApprox(new Color(0.5f, 0.25f, 1, 1)) &&
                Mathf.IsEqualApprox(material.Metallic, 0.75f) && Mathf.IsEqualApprox(material.Roughness, 0.4f),
                "Tint ignores unused alpha and scalar channels combine");
            Check(material.Uv1Scale == new Vector3(2, 3, 1) && material.Uv1Offset == new Vector3(0.25f, 0.5f, 0),
                "UV settings");
            Check(material.CullMode == BaseMaterial3D.CullModeEnum.Disabled &&
                material.Transparency == BaseMaterial3D.TransparencyEnum.AlphaScissor &&
                Mathf.IsEqualApprox(material.AlphaScissorThreshold, 0.3f), "Cutout settings");
            Check(material.EmissionEnabled && material.Emission.IsEqualApprox(Colors.Red) &&
                material.EmissionEnergyMultiplier == 4, "Static emission only");
            try
            {
                SboxModels.ParseMaterial("""Layer0 { g_flMetalness "NaN" }""");
                throw new Exception("Non-finite VMAT value accepted");
            }
            catch (FormatException) { }

            const string root = "user://material_import";
            DirAccess.MakeDirRecursiveAbsolute(root + "/maps");
            Check(image.SavePng(root + "/maps/paint.png") == Error.Ok &&
                image.SaveJpg(root + "/maps/rough.jpg") == Error.Ok, "Create local test textures");
            Write(root + "/paint.vmat", """
                Layer0 { TextureColor "maps/paint.png" TextureRoughness "maps/rough.jpg" F_TRANSLUCENT 1 g_flOpacityScale 0.5 }
                """);
            Write(root + "/other.vmat", """Layer0 { TextureColor "[0 1 0 0]" F_UNLIT 1 }""");
            Write(root + "/asset.vmdl", """
                { rootNode = { children = [
                    { _class = "DefaultMaterialGroup" use_global_default = true global_default_material = "paint.vmat"
                      remaps = [ { from = "placeholder.vmat" to = "other.vmat" } ] },
                    { _class = "RenderPrimitiveBox" dimensions = [1,2,3] },
                    { _class = "RenderPrimitivePlane" width = 1 height = 2 material_name = "placeholder.vmat" }
                ] } }
                """);
            var models = new SboxModels(root);
            var mesh = models.Resolve("asset.vmdl");
            var paint = models.ResolveMaterial("paint.vmat");
            Check(mesh != null && paint != null && models.Warnings.Count == 0 && mesh.SurfaceGetMaterial(0) == paint &&
                paint.AlbedoTexture != null && paint.RoughnessTexture != null && paint.AlbedoColor.A == 0.5f &&
                paint.Transparency == BaseMaterial3D.TransparencyEnum.Alpha, "Local textures, default material, cache");
            Check(mesh.SurfaceGetMaterial(1) is StandardMaterial3D other &&
                other.AlbedoColor.IsEqualApprox(new Color(0, 1, 0, 1)) && other.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded,
                "ModelDoc material remap");
            Check(models.ResolveMaterial("../paint.vmat") == null && models.ResolveMaterial("res://paint.vmat") == null,
                "Reject non-relative material paths");
            GD.Print("IRON_GAMEPLAY_MATERIALIMPORT_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
