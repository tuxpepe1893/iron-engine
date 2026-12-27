using Godot;
using Iron.Gameplay;
using Iron.Gameplay.Benchmarks;
using System;

public partial class ClonebenchTest : Node
{
    public partial class Link : Component
    {
        [Property] public Node3D Target { get; set; }
        [Property] public int Strength { get; set; }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public override async void _Ready()
    {
        try
        {
            const string data = """
                {"GameObjects":[
                  {"Name":"Manager","Position":"9999,0,0","Components":[
                    {"__type":"CloneAndDelete","Amount":3,"Prefab":{"_type":"gameobject","go":"00000000-0000-0000-0000-000000000001"}}]},
                  {"Name":"Source","__guid":"00000000-0000-0000-0000-000000000001","Position":"4000,0,0",
                   "Children":[{"Name":"Part","Components":[{"__type":"Sandbox.PointLight"},
                     {"__type":"Sandbox.ParticleEffect","MaxParticles":16,"Lifetime":1},
                     {"__type":"Sandbox.ParticleSpriteRenderer"},
                     {"__type":"Sandbox.ParticleSphereEmitter","Radius":20,"Burst":1}]}]},
                  {"Name":"External","Components":[
                    {"__type":"CloneAndDelete","Amount":2,"Prefab":{"_type":"gameobject","prefab":"prefabs/item.prefab"}}]}
                ]}
                """;
            const string prefab = """
                {"RootObject":{"Name":"Item","Components":[
                  {"__type":"Link","Strength":7,"Target":{"go":"00000000-0000-0000-0000-000000000002"}}],
                  "Children":[{"Name":"Socket","__guid":"00000000-0000-0000-0000-000000000002"}]}}
                """;
            int reads = 0;
            var registry = BenchmarkComponents.CreateRegistry().Register<Link>("Link");
            var scene = SboxScene.Parse(data, resolvePrefab: path =>
            {
                Check(path == "prefabs/item.prefab", "unexpected prefab path");
                reads++;
                return prefab;
            });
            Check(scene.BindComponents(registry) == 2, "clone bindings");
            AddChild(scene.Root);
            var local = scene.Root.GetNode("Manager").GetComponent<CloneAndDelete>();
            var external = scene.Root.GetNode("External").GetComponent<CloneAndDelete>();
            Check(local.Prefab == scene.Root.GetNode("Source") && external.PrefabPath == "prefabs/item.prefab",
                "live and external templates");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(local.Generation > 0 && local.Spawned.Count == 3 && external.Spawned.Count == 2,
                "spawn count: " + string.Join(", ", scene.Warnings));
            foreach (var clone in local.Spawned)
            {
                var part = clone.GetNode("Part");
                var effect = part.GetComponent<ParticleEffect>();
                var emitter = part.GetComponent<ParticleSphereEmitter>();
                Check(effect.Particles.GetParent() == part && effect.Particles.DrawPass1 == part.GetComponent<ParticleSpriteRenderer>().Sprite &&
                    emitter.Effect == effect && emitter.Burst == 1 && Mathf.IsEqualApprox(emitter.Radius, 20 * SboxScene.MetresPerInch),
                    "particle links and emitter settings");
                Check(clone.GlobalPosition.Length() <= 1000 * SboxScene.MetresPerInch + 0.001f &&
                    clone.GetNodeOrNull<OmniLight3D>("Part/Light") != null, "world-space position and hierarchy");
            }
            foreach (var clone in external.Spawned)
            {
                var link = clone.GetComponent<Link>();
                Check(link.Target == clone.GetNode("Socket") && link.Strength == 7, "independent prefab bindings");
            }

            var first = local.Spawned[0];
            var oldSocket = external.Spawned[0].GetNode("Socket");
            int generation = local.Generation;
            local.Amount = 1;
            local._Process(0.01);
            external._Process(0.01);
            Check(!IsInstanceValid(first) && !IsInstanceValid(oldSocket) && local.Generation == generation + 1 &&
                local.Spawned.Count == 1 && external.Spawned.Count == 2, "immediate replacement");
            Check(IsInstanceValid(local.Prefab) && reads == 1 && scene.Warnings.Count == 0, "preserve templates");
            external.Enabled = false;
            local.Amount = 0;
            local._Process(0.01);
            Check(local.Spawned.Count == 0 && external.Spawned.Count == 0, "empty generation and disable");
            local.Amount = CloneAndDelete.MaxInstances + 1;
            local._Process(0.01);
            Check(local.Spawned.Count == 0 && scene.Warnings.Count == 1, "instance limit");
            local.Amount = 1;
            local.Prefab = scene.Root.GetNode<Node3D>("Manager");
            local._Process(0.01);
            Check(local.Spawned.Count == 0 && scene.Warnings.Exists(w => w.Contains("Recursive")), "recursive template");
            scene.Root.Free();

            var unresolved = SboxScene.Parse(data);
            Check(unresolved.BindComponents(registry) == 2 &&
                unresolved.Warnings.Exists(w => w.Contains("prefabs/item.prefab")), "missing resolver diagnostic");
            unresolved.Root.Free();
            var capped = SboxScene.Parse(data.Replace("\"Amount\":3", "\"Amount\":4096").Replace("\"MaxParticles\":16", "\"MaxParticles\":128"));
            Check(capped.BindComponents(registry) == 2 && capped.Warnings.Exists(w => w.Contains("slots per effect")) &&
                capped.Root.GetNode("Source/Part").GetComponent<ParticleEffect>(true).MaxParticles == 128,
                "detached particle budget diagnostic without mutating the source");
            capped.Root.Free();
            GD.Print("IRON_GAMEPLAY_CLONEBENCH_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
