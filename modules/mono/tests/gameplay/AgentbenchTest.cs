using Godot;
using Iron.Gameplay;
using Iron.Gameplay.Benchmarks;
using System;
using System.Threading.Tasks;

public partial class AgentbenchTest : Node
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static PackedScene Rig()
    {
        var root = new Node3D { Name = "Rig" };
        var bones = new Skeleton3D { Name = "Bones" };
        root.AddChild(bones);
        bones.Owner = root;
        bones.AddBone("root");
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[] { Vector3.Left, Vector3.Right, Vector3.Up };
        arrays[(int)Mesh.ArrayType.Bones] = new int[12];
        arrays[(int)Mesh.ArrayType.Weights] = new float[] { 1,0,0,0, 1,0,0,0, 1,0,0,0 };
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        var body = new MeshInstance3D { Name = "Body", Mesh = mesh, Skeleton = "../Bones" };
        root.AddChild(body);
        body.Owner = root;
        var packed = new PackedScene();
        Check(packed.Pack(root) == Error.Ok, "Pack benchmark rig");
        root.Free();
        return packed;
    }

    private async Task Steps(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    public override async void _Ready()
    {
        try
        {
            var ground = new StaticBody3D { Position = Vector3.Down * 0.5f };
            ground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new(40, 1, 40) } });
            AddChild(ground);
            var map = new NavigationMesh();
            map.SetVertices(new Vector3[] { new(-20, 0, -20), new(20, 0, -20), new(20, 0, 20), new(-20, 0, 20) });
            map.AddPolygon(new[] { 0, 1, 2, 3 });
            AddChild(new NavigationRegion3D { NavigationMesh = map });
            var rig = Rig();
            var schema = SboxAnimationGraph.Parse("""
                { _class = "CAnimationGraph" m_pParameterList = { m_Parameters = [
                    { _class = "CBoolAnimParameter" m_name = "b_grounded" },
                    { _class = "CFloatAnimParameter" m_name = "wish_groundspeed" },
                    { _class = "CFloatAnimParameter" m_name = "move_x" },
                    { _class = "CFloatAnimParameter" m_name = "move_y" },
                    { _class = "CFloatAnimParameter" m_name = "move_z" }
                ] } }
                """);
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Walker","Position":"0,0,1","Components":[
                        {"__type":"Sandbox.CharacterController","Acceleration":80,"Radius":16,"Height":64},
                        {"__type":"CharacterControllerTest"}]},
                    {"Name":"Counters","Components":[
                        {"__type":"Sandbox.TextRenderer","Text":"initial"},{"__type":"CharacterControllerText"}]},
                    {"Name":"Agents","Components":[{"__type":"NavMeshTestText"}]},
                    {"Name":"Bare","Position":"0,-240,0","Components":[
                        {"__type":"Sandbox.NavMeshAgent","Separation":0},
                        {"__type":"NavMeshTest","Body":{"component_id":"aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"}}]},
                    {"Name":"Animated","Position":"0,240,0","Components":[
                        {"__type":"Sandbox.NavMeshAgent","Separation":0},
                        {"__type":"NavMeshTest","Body":{"_type":"component","component_id":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"}}],
                     "Children":[{"Name":"Visual","Components":[
                        {"__type":"Sandbox.SkinnedModelRenderer","__guid":"bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
                         "Model":"agent.vmdl","UseAnimGraph":false,"AnimationGraph":"agent.vanmgrph"}]}]}
                ]}
                """, resolveRig: _ => rig, resolveAnimationGraph: _ => schema);
            Check(scene.UnhandledComponents.Count == 5, "Benchmarks require opt-in registration");
            Check(scene.BindComponents(BenchmarkComponents.CreateRegistry()) == 5 && scene.Warnings.Count == 0,
                string.Join(", ", scene.Warnings));
            AddChild(scene.Root);
            var walker = scene.Root.GetNode("Walker").GetComponent<CharacterControllerTest>();
            var bare = scene.Root.GetNode("Bare").GetComponent<NavMeshTest>();
            var animated = scene.Root.GetNode("Animated").GetComponent<NavMeshTest>();
            var initial = bare.Agent.AgentPosition;
            Check(bare.Body == null && bare.Agent.TargetPosition is Vector3 target &&
                target.DistanceTo(initial) <= 200 * SboxScene.MetresPerInch + 0.0001f, "Initial destination without rig");
            Check(animated.Body == scene.Root.GetNode("Animated/Visual").GetComponent<SkinnedModelRenderer>(),
                "Forward reference to renderer");
            // Use a known destination so an unlucky random point cannot hide movement.
            bool followedPath = false;
            for (int i = 0; i < 24; ++i)
            {
                bare.Agent.MoveTo(initial + Vector3.Forward * 4);
                await Steps(1);
                followedPath |= bare.Agent.IsNavigating;
            }
            Check(bare.Agent.AgentPosition.DistanceTo(initial) > 0.05f && followedPath,
                $"Navigation without rig {initial} to {bare.Agent.AgentPosition}");
            Check(walker.Controller.IsOnGround && walker.Controller.Body.GlobalPosition.Slide(Vector3.Up).Length() > 0.08f,
                $"Walking on ground {walker.Controller.Body.GlobalPosition}");
            var controllers = scene.Root.GetNode<Label3D>("Counters/Text");
            var agents = scene.Root.GetNode<Label3D>("Agents/Text");
            Check(controllers.Text == "1 Controllers" && agents.Text == "2 Agents", "Benchmark counts");
            var parameters = animated.Body.Animation.Parameters;
            // At most one scheduled retarget can interrupt these consecutive input samples.
            bool driven = false;
            for (int i = 0; i < 3; ++i)
            {
                animated.Agent.Velocity = new Vector3(30, 12, -40) * SboxScene.MetresPerInch;
                await Steps(1);
                driven |= parameters.GetBool("b_grounded") &&
                    Mathf.IsEqualApprox(parameters.GetFloat("move_x"), 40) &&
                    Mathf.IsEqualApprox(parameters.GetFloat("move_y"), 30) &&
                    Mathf.IsEqualApprox(parameters.GetFloat("move_z"), 12) &&
                    Mathf.IsEqualApprox(parameters.GetFloat("wish_groundspeed"), 50);
            }
            Check(driven, "Local locomotion animation in authored units");
            bare.Enabled = walker.Enabled = false;
            await Steps(2);
            Check(controllers.Text == "0 Controllers" && agents.Text == "1 Agents", "Live counters");
            GD.Print("IRON_GAMEPLAY_AGENTBENCH_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
