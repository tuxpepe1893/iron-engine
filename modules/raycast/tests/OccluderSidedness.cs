using Godot;
using System;

public partial class OccluderSidedness : Node3D
{
    public override async void _Ready()
    {
        int failures = 0;
        try
        {
            GetViewport().UseOcclusionCulling = true;
            var camera = new Camera3D(); AddChild(camera); camera.Current = true;
            var target = new MeshInstance3D { Mesh = new BoxMesh(), MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Red } };
            AddChild(target);
            var occluder = new ArrayOccluder3D();
            occluder.SetArrays(new Vector3[] { new(-4,-4,0), new(-4,4,0), new(4,4,0), new(4,-4,0) }, new int[] { 0,1,2,0,2,3 });
            AddChild(new OccluderInstance3D { Occluder = occluder });
            // Legacy occluders block both sides. Imported faces explicitly retain
            // the clockwise front face used by their visible render geometry.
            foreach (var (oneSided, z, expected) in new[] { (false, 4, false), (false, -4, false), (true, 4, false), (true, -4, true) })
            {
                occluder.Set("backface_culling", oneSided);
                camera.Position = new(0, 0, z); camera.LookAt(Vector3.Zero);
                target.Position = new(0, 0, -Math.Sign(z) * 2);
                for (int frame = 0; frame < 30; frame++)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                }
                using var image = GetViewport().GetTexture().GetImage();
                var pixel = image.GetPixel(image.GetWidth() / 2, image.GetHeight() / 2);
                bool visible = pixel.R > .8 && pixel.G < .2;
                GD.Print($"OCCLUDER_SIDEDNESS one_sided={oneSided} camera_z={z} visible={visible}");
                if (visible != expected) failures++;
            }
            occluder.Set("backface_culling", true);
            if (ResourceSaver.Save(occluder, "res://one-sided.res") != Error.Ok) failures++;
            var restored = ResourceLoader.Load<ArrayOccluder3D>("res://one-sided.res", cacheMode: ResourceLoader.CacheMode.Ignore);
            if (!restored.Get("backface_culling").AsBool()) failures++;
        }
        catch (Exception error) { GD.PushError(error.ToString()); failures++; }
        GD.Print($"OCCLUDER_SIDEDNESS_RESULT failures={failures}");
        GetTree().Quit(failures == 0 ? 0 : 1);
    }
}
