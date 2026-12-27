using Godot;
using Iron.Gameplay;
using Iron.Gameplay.Benchmarks;
using System;
using System.Linq;

public partial class GridbenchTest : Node
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public override async void _Ready()
    {
        try
        {
            var registry = BenchmarkComponents.CreateRegistry();
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                  {"Name":"View","Components":[{"__type":"Sandbox.CameraComponent","IsMainCamera":true}]},
                  {"Name":"Driver","Position":"100,0,0","Components":[
                    {"__type":"GridScene","Size":2,"Spacing":100,"Duration":10,"OrbitLoops":2,"WaitForSleep":true,
                     "TestName":"physics.events.sleeping","Prefab":{"_type":"gameobject","go":"73469f60-e1b6-4325-913b-34e43e324d0d"}}]},
                  {"Name":"Template","__guid":"73469f60-e1b6-4325-913b-34e43e324d0d","Position":"1000,0,0",
                   "Components":[{"__type":"Sandbox.Rigidbody"},{"__type":"Sandbox.BoxCollider","Scale":"10,10,10"}]}
                ]}
                """);
            Check(scene.BindComponents(registry) == 1 && scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
            var grid = scene.Root.GetNode<GridScene>("Driver/GridScene");
            AddChild(scene.Root);
            var camera = scene.Root.GetNode<Camera3D>("View/Camera");
            Check(grid.Prefab == scene.Root.GetNode("Template") && grid.TestName == "physics.events.sleeping" &&
                grid.Created.Count == 8 && grid.Created[0].GlobalPosition.IsEqualApprox(new Vector3(2.54f, -2.54f, 2.54f)) &&
                grid.Created[7].GlobalPosition.IsZeroApprox() && !grid.IsReady(), "standalone cubic grid");
            grid.Start();
            Check(grid.Created.Count == 8 && grid.Camera == camera, "idempotent start and camera selection");
            foreach (var body in grid.Created.Cast<RigidBody3D>()) body.Sleeping = true;
            Check(grid.IsReady(), "settled grid");
            grid.Advance(1);
            Check(camera.GlobalPosition.Z < 0, "preview orbit");
            grid.OnBeginSample();
            var initial = new Vector3(-3.81f, 3.81f, 0);
            Check(grid.SampleDuration == 10 && camera.GlobalPosition.IsEqualApprox(initial) &&
                (-camera.GlobalBasis.Z).IsEqualApprox(-initial.Normalized()), "sample resets to first pose");
            grid.Advance(1.25);
            Check(camera.GlobalPosition.IsEqualApprox(new Vector3(0, 3.81f, -3.81f)), "two-loop phase");
            grid.OnBeginSample(4);
            grid.Advance(4);
            Check(camera.GlobalPosition.IsEqualApprox(initial), "whole loops and sample duration override");
            var old = grid.Created[0];
            grid.End();
            Check(grid.Created.Count == 0 && !grid.IsSampling, "end clears grid");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(!IsInstanceValid(old), "release clones");
            grid.StandalonePreview = false;
            grid.Size = 10;
            grid.DoZAxis = false;
            grid.Start();
            grid.Advance(2);
            Check(grid.Created.Count == 100 && grid.Created.All(cell => cell.GlobalPosition.Y == 0) &&
                camera.GlobalPosition.IsEqualApprox(new Vector3(-15.24f, 15.24f, 0)), "flat grid and warm-up pose");
            foreach (var body in grid.Created.Cast<RigidBody3D>()) body.Sleeping = true;
            ((RigidBody3D)grid.Created[0]).Sleeping = false;
            Check(grid.IsReady(), "one percent awake allowed");
            ((RigidBody3D)grid.Created[1]).Sleeping = false;
            Check(!grid.IsReady(), "two percent awake");
            grid.StaticCamera = true;
            grid.Advance(1);
            Check(camera.GlobalTransform.IsEqualApprox(Transform3D.Identity), "static camera");
            scene.Root.Free();

            var guarded = SboxScene.Parse("""
                {"GameObjects":[
                    {"Name":"Paths","Components":[{"__type":"GridScene","Size":1,
                      "Prefab":{"_type":"gameobject","prefab":"prefabs/box.prefab"}}]},
                    {"Name":"Self","__guid":"2475cb6e-66f9-4024-808f-32858c2a2345","Components":[
                        {"__type":"GridScene","Prefab":{"go":"2475cb6e-66f9-4024-808f-32858c2a2345"}}]},
                    {"Name":"Huge","Components":[{"__type":"GridScene","Size":2147483647,
                      "Prefab":{"go":"73469f60-e1b6-4325-913b-34e43e324d0d"}}]},
                    {"Name":"Empty","Components":[{"__type":"GridScene","Size":48}]},
                    {"Name":"Box","__guid":"73469f60-e1b6-4325-913b-34e43e324d0d"}
                ]}
                """);
            Check(guarded.BindComponents(registry) == 4 && guarded.Warnings.Count == 3,
                "unresolved, recursive and oversized guards " + string.Join(", ", guarded.Warnings));
            var paths = guarded.Root.GetNode<GridScene>("Paths/GridScene");
            Check(paths.Prefab == null && paths.PrefabPath == "prefabs/box.prefab", "no path loads");
            paths.Prefab = guarded.Root.GetNode<Node3D>("Box");
            AddChild(guarded.Root);
            Check(paths.Created.Count == 1 && guarded.Root.GetNode("Self").GetComponent<GridScene>().Created.Count == 0 &&
                guarded.Root.GetNode("Huge").GetComponent<GridScene>().Created.Count == 0 && guarded.Warnings.Count == 3,
                "trusted template and bounded allocation");
            guarded.Root.Free();
            GD.Print("IRON_GAMEPLAY_GRIDBENCH_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
