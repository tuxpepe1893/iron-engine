using Godot;
using Iron.Gameplay;
using System;
using System.Linq;

public partial class SkinsTest : Node
{
    private static void Check(bool ok, string why)
    {
        if (!ok) throw new Exception(why);
    }

    private static PackedScene MakeRig(bool weighted, bool graph = false)
    {
        var rig = new Node3D { Name = "Rig" };
        try
        {
            var bones = new Skeleton3D { Name = "Bones" };
            rig.AddChild(bones);
            bones.Owner = rig;
            bones.AddBone("root");
            bones.AddBone("tip");
            bones.SetBoneParent(1, 0);
            bones.SetBoneRest(1, new Transform3D(Basis.Identity, Vector3.Up));
            bones.ResetBonePoses();

            var mesh = new ArrayMesh();
            mesh.AddBlendShape("smile");
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[] { Vector3.Left, Vector3.Right, Vector3.Up };
            if (weighted)
            {
                arrays[(int)Mesh.ArrayType.Bones] = new int[] { 0,0,0,0, 0,0,0,0, 1,0,0,0 };
                arrays[(int)Mesh.ArrayType.Weights] = new float[] { 1,0,0,0, 1,0,0,0, 1,0,0,0 };
            }
            var morph = new Godot.Collections.Array();
            morph.Resize((int)Mesh.ArrayType.Max);
            morph[(int)Mesh.ArrayType.Vertex] = new Vector3[] { Vector3.Left, Vector3.Right, Vector3.Up * 1.2f };
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { morph });
            mesh.SurfaceSetMaterial(0, new StandardMaterial3D());
            var skin = new Skin();
            skin.AddNamedBind("root", Transform3D.Identity);
            skin.AddNamedBind("tip", new Transform3D(Basis.Identity, Vector3.Down));
            var geometry = new MeshInstance3D { Name = "Body", Mesh = mesh, Skin = skin, Skeleton = "../Bones" };
            rig.AddChild(geometry);
            geometry.Owner = rig;

            var player = new AnimationPlayer { Name = "Player" };
            rig.AddChild(player);
            player.Owner = rig;
            var motion = new Animation { Length = 1 };
            var track = motion.AddTrack(Animation.TrackType.Position3D);
            motion.TrackSetPath(track, "Bones:tip");
            motion.PositionTrackInsertKey(track, 0, Vector3.Up);
            motion.PositionTrackInsertKey(track, 1, Vector3.Up + Vector3.Right);
            var library = new AnimationLibrary();
            library.AddAnimation("wave", motion);
            player.AddAnimationLibrary("", library);
            if (graph)
            {
                var root = new AnimationNodeBlendTree();
                root.AddNode("Wave", new AnimationNodeAnimation { Animation = "wave" });
                root.AddNode("speed", new AnimationNodeTimeScale());
                root.ConnectNode("speed", 0, "Wave");
                root.ConnectNode("output", 0, "speed");
                var tree = new AnimationTree { Name = "Graph", TreeRoot = root, AnimPlayer = "../Player", Active = false };
                rig.AddChild(tree);
                tree.Owner = rig;
            }
            var packed = new PackedScene();
            Check(packed.Pack(rig) == Error.Ok, "Pack rig");
            return packed;
        }
        finally { rig.Free(); }
    }

    public override async void _Ready()
    {
        try
        {
            var packed = MakeRig(true);
            var plain = MakeRig(false);
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                  {"Name":"Sleeve","Position":"0,-100,0","Components":[
                    {"__type":"Sandbox.SkinnedModelRenderer","Model":"rig.vmdl","UseAnimGraph":false,
                     "BoneMergeTarget":{"component_id":"56bacd55-2150-4cd9-89d7-25bbf1a5953c"},
                     "Sequence":{"Name":"wave","Looping":false}}]},
                  {"Name":"Actor","Position":"0,-100,0","Components":[
                    {"__type":"Sandbox.SkinnedModelRenderer","Model":"rig.vmdl","CreateBoneObjects":true,
                     "__guid":"56bacd55-2150-4cd9-89d7-25bbf1a5953c","PlaybackRate":0.5,
                     "UseAnimGraph":false,"Sequence":{"Name":"wave","Looping":true},
                     "Tint":"0.25,0.5,1,1","RenderType":"TwoSided","Morphs":{"smile":0.7}}]},
                  {"Name":"Bad","Components":[{"__type":"Sandbox.SkinnedModelRenderer","Model":"static.vmdl"}]},
                  {"Name":"Missing","Components":[{"__type":"Sandbox.SkinnedModelRenderer","Model":"missing.vmdl"}]}
                ]}
                """, resolveRig: path => path switch { "rig.vmdl" => packed, "static.vmdl" => plain, _ => null });
            Check(scene.Warnings.Count == 2 && scene.Warnings.Any(w => w.Contains("static.vmdl")) &&
                scene.Warnings.Any(w => w.Contains("missing.vmdl")) && scene.Root.GetNode("Bad").GetChildCount() == 0,
                string.Join(", ", scene.Warnings));
            AddChild(scene.Root);
            var actor = scene.Root.GetNode("Actor").GetComponent<SkinnedModelRenderer>();
            var sleeve = scene.Root.GetNode("Sleeve").GetComponent<SkinnedModelRenderer>();
            Check(actor == scene.Objects[Guid.Parse("56bacd55-2150-4cd9-89d7-25bbf1a5953c")] &&
                sleeve.BoneMergeTarget == actor && actor.Skeleton != sleeve.Skeleton, "GUID and forward merge reference");
            var mesh = actor.Rig.GetNode<MeshInstance3D>("Body");
            Check(mesh.GetNode(mesh.Skeleton) == actor.Skeleton && mesh.Skin.GetBindCount() == 2 &&
                mesh.CastShadow == GeometryInstance3D.ShadowCastingSetting.DoubleSided &&
                Mathf.IsEqualApprox(mesh.GetBlendShapeValue(0), .7f) &&
                ((BaseMaterial3D)mesh.GetActiveMaterial(0)).AlbedoColor == new Color(.25f, .5f, 1) &&
                ((BaseMaterial3D)sleeve.Rig.GetNode<MeshInstance3D>("Body").GetActiveMaterial(0)).AlbedoColor == Colors.White,
                "Skin, morph, shadows or instance tint");
            Check(actor.Player.IsPlaying() && actor.Player.CurrentAnimation == "wave" &&
                actor.Player.SpeedScale == .5f && actor.Player.GetAnimation("wave").LoopMode == Animation.LoopModeEnum.Linear &&
                sleeve.Player.GetAnimation("wave").LoopMode == Animation.LoopModeEnum.None, "Independent animation playback");
            actor.Sequence.TimeNormalized = .5f;
            actor.PlaybackRate = 0;
            for (int i = 0; i < 4; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(actor.TryGetBoneTransformLocal("tip", out var local) &&
                local.Origin.IsEqualApprox(new Vector3(.5f, 1, 0)) && !actor.TryGetBoneTransform("missing", out _),
                "Animated parent-relative bone");
            Check(actor.TryGetBoneTransform("tip", out var world) && world.Origin.IsEqualApprox(new Vector3(3.04f, 1, 0)) &&
                actor.GetBoneObject("tip").GlobalPosition.IsEqualApprox(world.Origin) &&
                sleeve.TryGetBoneTransform("tip", out var matched) && matched.IsEqualApprox(world),
                "World pose, bone attachment or merged skeleton");
            actor.Enabled = false;
            Check(!actor.Rig.Visible && !actor.Player.IsPlaying(), "Disable rig");
            actor.Enabled = true;
            Check(actor.Rig.Visible && actor.Player.IsPlaying(), "Resume rig");
            var converted = MakeRig(true, true);
            var schema = SboxAnimationGraph.Parse("""
                { _class = "CAnimationGraph" m_pParameterList = { m_Parameters = [
                    { _class = "CFloatAnimParameter" m_name = "speed" m_fDefaultValue = 0.75 },
                    { _class = "CBoolAnimParameter" m_name = "jump" m_bAutoReset = true },
                    { _class = "CVectorAnimParameter" m_name = "aim" m_defaultValue = [ 100,0,0 ] },
                    { _class = "CEnumAnimParameter" m_name = "weapon" m_enumOptions = ["none","rifle"] m_defaultValue = 0 }
                ] } }
                """);
            var animated = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Walk","Components":[{"__type":"Sandbox.SkinnedModelRenderer","Model":"rig.vmdl",
                      "Animation":{"Graph":"walk.vanmgrph","Parameters":{"floats":{"speed":0.5},"ids":{"weapon":"rifle"}}},
                      "Parameters":{"ints":{"hit_bone":4},"rotations":{"turn":"0,0,0,1"}}}]},
                    {"Name":"Run","Components":[{"__type":"Sandbox.SkinnedModelRenderer","Model":"rig.vmdl",
                      "AnimationGraph":"walk.vanmgrph"}]}
                ]}
                """, resolveRig: _ => converted, resolveAnimationGraph: path => path == "walk.vanmgrph" ? schema : null);
            Check(animated.Warnings.Count == 0, string.Join(", ", animated.Warnings));
            AddChild(animated.Root);
            var walk = animated.Root.GetNode("Walk").GetComponent<SkinnedModelRenderer>();
            var run = animated.Root.GetNode("Run").GetComponent<SkinnedModelRenderer>();
            var controls = walk.Animation.Parameters;
            Check(walk.UseAnimGraph && walk.Animation.IsValid && controls.IsBound("speed") &&
                controls.Contains("Speed") && walk.Graph.Get("parameters/speed/scale").AsSingle() == .5f &&
                run.Graph.Get("parameters/speed/scale").AsSingle() == .75f, "Live per-instance tree parameters");
            Check(controls.GetString("weapon") == "rifle" && controls.TrySet("weapon", 0) &&
                controls.GetString("weapon") == "none" && !controls.TrySet("weapon", "missing") &&
                controls.GetInt("hit_bone") == 4 && controls.GetRotation("turn") == Quaternion.Identity &&
                controls.GetVector("aim") == Vector3.Forward * 100, "Imported vector, rotation, integer and enum values");
            Check(!controls.TrySet("speed", true) && !controls.TrySet("speed", float.NaN) &&
                !controls.TrySet("active", false) && walk.Graph.Active, "Invalid parameters rejected");
            controls.Set("speed", 2);
            controls.Trigger("jump");
            Check(controls.GetBool("jump"), "Trigger was not armed");
            walk.Graph.Advance(.1);
            walk.Graph.Advance(.1);
            Check(walk.TryGetBoneTransformLocal("tip", out var tip) && !controls.GetBool("jump") && tip.Origin.X > .15f,
                $"AnimationTree playback and trigger reset {tip}");
            controls.Reset();
            Check(controls.GetFloat("speed") == .5f && controls.GetString("weapon") == "rifle", "Reset overrides");
            controls.Clear("speed");
            Check(!controls.Contains("speed") && controls.GetFloat("speed") == .75f, "Reset authored default");
            animated.Root.Free();
            var source = SboxAnimationGraph.Parse("""
                { _class = "CAnimationGraph"
                  m_pParameterList = { m_Parameters = [
                    { _class = "CFloatAnimParameter" m_name = "speed" m_id = { m_id = 12 } m_fDefaultValue = 1 },
                    { _class = "CFloatAnimParameter" m_name = "move" m_id = { m_id = 13 } m_fDefaultValue = 0 }
                  ] }
                  m_nodeManager = { m_nodes = [
                    { key = { m_id = 1 } value = { _class = "CRootAnimNode" m_inputConnection = { m_nodeID = { m_id = 2 } } } },
                    { key = { m_id = 2 } value = { _class = "CSpeedScaleAnimNode" m_param = { m_id = 12 }
                        m_inputConnection = { m_nodeID = { m_id = 3 } } } },
                    { key = { m_id = 3 } value = { _class = "CBlendAnimNode" m_param = { m_id = 13 } m_blendValueSource = "Parameter"
                        m_children = [
                            { m_inputConnection = { m_nodeID = { m_id = 4 } } m_blendValue = 0 },
                            { m_inputConnection = { m_nodeID = { m_id = 5 } } m_blendValue = 1 }
                        ] } },
                    { key = { m_id = 4 } value = { _class = "CSequenceAnimNode" m_sequenceName = "wave" m_bLoop = true m_playbackSpeed = 0.5 } },
                    { key = { m_id = 5 } value = { _class = "CSequenceAnimNode" m_sequenceName = "wave" m_bLoop = true m_playbackSpeed = 1 } }
                  ] }
                }
                """);
            var loaded = SboxScene.Parse("""
                {"GameObjects":[{"Name":"Generated","Components":[{"__type":"Sandbox.SkinnedModelRenderer","Model":"rig.vmdl",
                  "Animation":{"Graph":"motion.vanmgrph","Parameters":{"floats":{"speed":2.0,"move":1.0}}}}]}]}
                """, resolveRig: _ => packed, resolveAnimationGraph: _ => source);
            Check(loaded.Warnings.Count == 0, string.Join(", ", loaded.Warnings));
            AddChild(loaded.Root);
            var generated = loaded.Root.GetNode("Generated").GetComponent<SkinnedModelRenderer>();
            Check(generated.UseAnimGraph && generated.Animation.Parameters.IsBound("move") &&
                generated.Animation.Parameters.IsBound("speed"), "Generated animation parameter binding");
            generated.Graph.Advance(0);
            generated.Graph.Advance(.15);
            Check(generated.TryGetBoneTransformLocal("tip", out var pose) && Mathf.Abs(pose.Origin.X - .3f) < .01f,
                $"Imported sequence speed and blend pose {pose.Origin}");
            loaded.Root.Free();
            GD.Print("IRON_GAMEPLAY_SKINS_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
