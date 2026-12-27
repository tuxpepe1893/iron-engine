using Godot;
using Iron.Gameplay;
using System;

public partial class ActiongraphTest : Node
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private const string Data = """
        {"GameObjects":[{"Name":"Source","Components":[{"__type":"Sandbox.SceneInformation",
          "OnComponentEnabled":{"__version":9,"Nodes":[
            {"Id":0,"Type":"input"},
            {"Id":1,"Type":"property","Properties":{"_type":"Sandbox.GameObject","_name":"Transform"}},
            {"Id":2,"Type":"property","Properties":{"_type":"Sandbox.GameTransform","_name":"LocalPosition"}}],
            "Links":[{"SrcId":0,"SrcName":"_target","DstId":1,"DstName":"_target"},
              {"SrcId":1,"SrcName":"_result","DstId":2,"DstName":"_target"},
              {"SrcId":0,"SrcName":"_signal","DstId":2,"DstName":"_signal"}],
            "Defaults":{"$2._value":"10,20,30"}},
          "OnComponentUpdate":{"__version":9,"Nodes":[
            {"Id":0,"Type":"input"},
            {"Id":1,"Type":"scene.ref"},
            {"Id":2,"Type":"property","Properties":{"_type":"Sandbox.ModelRenderer","_name":"Tint"}},
            {"Id":3,"Type":"random.color","Properties":{"saturation":0,"lightness":0.5}}],
            "Links":[{"SrcId":0,"SrcName":"_signal","DstId":2,"DstName":"_signal"},
              {"SrcId":1,"SrcName":"_result","DstId":2,"DstName":"_target"},
              {"SrcId":3,"SrcName":"_result","DstId":2,"DstName":"_value"}],
            "Defaults":{"$1.component":{"component_id":"81337c86-b77d-4427-b8e6-29fbee1a7bae"}}}
        }]},{"Name":"Target","Components":[{"__type":"Sandbox.ModelRenderer","Model":"cube.vmdl",
          "__guid":"81337c86-b77d-4427-b8e6-29fbee1a7bae"}]}]}
        """;

    // A live getter feeds two branches. Distances stay in source inches all the way through
    // the expression; only the final position/radius writes convert to engine units.
    private const string Movement = """
        {"RootObject":{"Name":"Mover","Components":[{"__type":"Sandbox.PointLight",
          "OnComponentUpdate":{"__version":9,"Nodes":[
            {"Id":0,"Type":"input"},
            {"Id":1,"Type":"property","Properties":{"_type":"Sandbox.GameObject","_name":"LocalPosition"}},
            {"Id":2,"Type":"const.float","Properties":{"value":30}},
            {"Id":3,"Type":"vec3.new"},
            {"Id":4,"Type":"geom.movetowards"},
            {"Id":5,"Type":"property","Properties":{"_type":"Sandbox.GameObject","_name":"LocalPosition"}},
            {"Id":6,"Type":"rotation.fromaxis"},
            {"Id":7,"Type":"geom.slerp"},
            {"Id":8,"Type":"property","Properties":{"_type":"Sandbox.GameObject","_name":"WorldRotation"}},
            {"Id":9,"Type":"scene.get","Properties":{"T":"Sandbox.PointLight"}},
            {"Id":10,"Type":"geom.dist"},
            {"Id":11,"Type":"property","Properties":{"_type":"Sandbox.PointLight","_name":"Radius"}},
            {"Id":12,"Type":"time.delta"},
            {"Id":13,"Type":"color.new"},
            {"Id":14,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"LightColor"}},
            {"Id":15,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Shadows"}},
            {"Id":16,"Type":"random.chance"}],
          "Links":[
            {"SrcId":0,"SrcName":"_target","DstId":1,"DstName":"_target"},
            {"SrcId":2,"SrcName":"_result","DstId":3,"DstName":"x"},
            {"SrcId":1,"SrcName":"_result","DstId":4,"DstName":"current"},
            {"SrcId":3,"SrcName":"_result","DstId":4,"DstName":"target"},
            {"SrcId":4,"SrcName":"_result","DstId":5,"DstName":"_value"},
            {"SrcId":0,"SrcName":"_target","DstId":5,"DstName":"_target"},
            {"SrcId":0,"SrcName":"_signal","DstId":5,"DstName":"_signal"},
            {"SrcId":6,"SrcName":"_result","DstId":7,"DstName":"b"},
            {"SrcId":7,"SrcName":"_result","DstId":8,"DstName":"_value"},
            {"SrcId":0,"SrcName":"_target","DstId":8,"DstName":"_target"},
            {"SrcId":5,"SrcName":"_signal","DstId":8,"DstName":"_signal"},
            {"SrcId":0,"SrcName":"_target","DstId":9,"DstName":"_this"},
            {"SrcId":1,"SrcName":"_result","DstId":10,"DstName":"a"},
            {"SrcId":3,"SrcName":"_result","DstId":10,"DstName":"b"},
            {"SrcId":10,"SrcName":"_result","DstId":11,"DstName":"_value"},
            {"SrcId":9,"SrcName":"_result","DstId":11,"DstName":"_target"},
            {"SrcId":8,"SrcName":"_signal","DstId":11,"DstName":"_signal"},
            {"SrcId":12,"SrcName":"_result","DstId":13,"DstName":"g"},
            {"SrcId":13,"SrcName":"_result","DstId":14,"DstName":"_value"},
            {"SrcId":9,"SrcName":"_result","DstId":14,"DstName":"_target"},
            {"SrcId":11,"SrcName":"_signal","DstId":14,"DstName":"_signal"},
            {"SrcId":16,"SrcName":"_result","DstId":15,"DstName":"_value"},
            {"SrcId":9,"SrcName":"_result","DstId":15,"DstName":"_target"},
            {"SrcId":14,"SrcName":"_signal","DstId":15,"DstName":"_signal"}],
          "Defaults":{"$3.y":40,"$3.z":0,"$4.maxDistanceDelta":5,"$6.axis":"0,0,1","$6.degrees":90,
            "$7.a":"0,0,0,1","$7.amount":0.5,"$13.r":0.25,"$13.b":0.75,"$16.probability":1}}
        }]}}
        """;

    private void TestMovement()
    {
        var scene = SboxScene.Parse(Movement);
        Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
        using var packed = new PackedScene();
        Check(packed.Pack(scene.Root) == Error.Ok, "pack expression graph");
        scene.Root.Free();
        var copy = packed.Instantiate();
        AddChild(copy);
        var owner = copy.GetNode<Node3D>("Mover");
        var lamp = owner.GetNode<OmniLight3D>("Light");
        var graph = owner.GetNode<ActionGraph>("OnComponentUpdate");
        graph._Process(0.125);
        const float unit = SboxScene.MetresPerInch;
        Check(owner.Position.IsEqualApprox(new Vector3(-4, 0, -3) * unit), "move towards typed expression");
        Check(Mathf.IsEqualApprox(lamp.OmniRange, 50 * unit), "shared getter evaluated before first write");
        Check(lamp.ShadowEnabled && lamp.LightColor.IsEqualApprox(new Color(0.25f, 0.125f, 0.75f)), "time and color nodes");
        Check((-owner.GlobalBasis.Z).IsEqualApprox(new Vector3(-1, 0, -1).Normalized()), "world quaternion slerp");
        graph._Process(0.25);
        Check(Mathf.IsEqualApprox(lamp.OmniRange, 45 * unit) && owner.Position.IsEqualApprox(new Vector3(-8, 0, -6) * unit),
            "property reads refreshed on next dispatch");
        copy.Free();

        foreach (string bad in new[]
        {
            Movement.Replace("\"SrcId\":1,\"SrcName\":\"_result\",\"DstId\":4", "\"SrcId\":4,\"SrcName\":\"_result\",\"DstId\":4"),
            Movement.Replace("const.float", "const.color"),
            Movement.Replace("maxDistanceDelta", "unknown")
        })
        {
            var skipped = SboxScene.Parse(bad);
            Check(skipped.Warnings.Exists(w => w.Contains("Skipped ActionGraph")) &&
                skipped.Root.GetNodeOrNull("Mover/OnComponentUpdate") == null, "invalid expression installed a partial graph");
            skipped.Root.Free();
        }
    }

    // Version 9 "if" dispatches the chosen branch before its primary continuation.
    // Zero division is deliberately invalid: neither lazy operator should evaluate it.
    private const string Branches = """
        {"RootObject":{"Name":"Lamp","Components":[{"__type":"Sandbox.PointLight",
          "OnComponentUpdate":{"__version":9,"Nodes":[
            {"Id":0,"Type":"input"},
            {"Id":1,"Type":"scene.get","Properties":{"T":"Sandbox.PointLight"}},
            {"Id":2,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":3,"Type":"op.greaterthan"},
            {"Id":4,"Type":"if"},
            {"Id":5,"Type":"all","Properties":{"count":2}},
            {"Id":6,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":7,"Type":"op.conditional"},
            {"Id":8,"Type":"op.add"},
            {"Id":9,"Type":"const","Properties":{"_value":2}},
            {"Id":10,"Type":"op.divide"},
            {"Id":11,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Shadows"}},
            {"Id":12,"Type":"op.orelse"},
            {"Id":13,"Type":"op.equal"},
            {"Id":14,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":15,"Type":"if"},
            {"Id":16,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Shadows"}},
            {"Id":17,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":18,"Type":"property","Properties":{"_type":"Sandbox.PointLight","_name":"Radius"}},
            {"Id":19,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":20,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"LightColor"}}],
          "Links":[
            {"SrcId":0,"SrcName":"_target","DstId":1,"DstName":"_this"},
            {"SrcId":1,"SrcName":"_result","DstId":2,"DstName":"_target"},
            {"SrcId":2,"SrcName":"_result","DstId":3,"DstName":"a"},
            {"SrcId":3,"SrcName":"_result","DstId":4,"DstName":"condition"},
            {"SrcId":0,"SrcName":"_signal","DstId":4,"DstName":"_signal"},
            {"SrcId":4,"SrcName":"true","DstId":5,"DstName":"_signal"},
            {"SrcId":5,"SrcName":"body.0","DstId":6,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":6,"DstName":"_target"},
            {"SrcId":7,"SrcName":"_result","DstId":6,"DstName":"_value"},
            {"SrcId":3,"SrcName":"_result","DstId":7,"DstName":"x"},
            {"SrcId":8,"SrcName":"_result","DstId":7,"DstName":"a"},
            {"SrcId":10,"SrcName":"_result","DstId":7,"DstName":"b"},
            {"SrcId":2,"SrcName":"_result","DstId":8,"DstName":"a"},
            {"SrcId":9,"SrcName":"_result","DstId":8,"DstName":"b"},
            {"SrcId":5,"SrcName":"body.1","DstId":11,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":11,"DstName":"_target"},
            {"SrcId":12,"SrcName":"_result","DstId":11,"DstName":"_value"},
            {"SrcId":13,"SrcName":"_result","DstId":12,"DstName":"b"},
            {"SrcId":10,"SrcName":"_result","DstId":13,"DstName":"a"},
            {"SrcId":4,"SrcName":"false","DstId":14,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":14,"DstName":"_target"},
            {"SrcId":14,"SrcName":"_signal","DstId":15,"DstName":"_signal"},
            {"SrcId":15,"SrcName":"false","DstId":16,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":16,"DstName":"_target"},
            {"SrcId":15,"SrcName":"true","DstId":17,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":17,"DstName":"_target"},
            {"SrcId":4,"SrcName":"_signal","DstId":18,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":18,"DstName":"_target"},
            {"SrcId":19,"SrcName":"_result","DstId":18,"DstName":"_value"},
            {"SrcId":1,"SrcName":"_result","DstId":19,"DstName":"_target"},
            {"SrcId":5,"SrcName":"_signal","DstId":20,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":20,"DstName":"_target"}],
          "Defaults":{"$3.b":5,"$10.a":1,"$10.b":0,"$12.a":true,"$13.b":1,"$14._value":2,
            "$15.condition":false,"$16._value":false,"$17._value":99,"$20._value":"0,1,0,1"}}
        }]}}
        """;

    private void TestBranches()
    {
        var scene = SboxScene.Parse(Branches);
        Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
        using var packed = new PackedScene();
        Check(packed.Pack(scene.Root) == Error.Ok, "pack control flow");
        scene.Root.Free();
        var copy = packed.Instantiate();
        AddChild(copy);
        var graph = copy.GetNode<ActionGraph>("Lamp/OnComponentUpdate");
        var light = copy.GetNode<OmniLight3D>("Lamp/Light");
        light.LightEnergy = 10;
        graph._Process(0.1);
        Check(light.LightEnergy == 12 && light.ShadowEnabled && light.LightColor == Colors.Green,
            "true arm, both all branches, continuation and short circuit");
        Check(Mathf.IsEqualApprox(light.OmniRange, 12 * SboxScene.MetresPerInch), "continuation after true arm");
        light.LightEnergy = 5;
        light.LightColor = Colors.Red;
        graph._Process(0.1);
        Check(light.LightEnergy == 2 && !light.ShadowEnabled && light.LightColor == Colors.Red,
            "nested false arm and suppression of all outputs");
        Check(Mathf.IsEqualApprox(light.OmniRange, 2 * SboxScene.MetresPerInch), "continuation after false arm");
        copy.Free();
        foreach (string bad in new[] { Branches.Replace("body.1", "body.2"),
            Branches.Replace("\"SrcName\":\"true\"", "\"SrcName\":\"unknown\""),
            Branches.Replace("op.greaterthan", "op.multiply") })
        {
            var skipped = SboxScene.Parse(bad);
            Check(skipped.Warnings.Exists(w => w.Contains("Skipped ActionGraph")) &&
                skipped.Root.GetNodeOrNull("Lamp/OnComponentUpdate") == null, "invalid branch compiled");
            skipped.Root.Free();
        }
    }

    // The v9 library writes both explicit "var" nodes and direct VarName links.
    // Reuse the same expression before and after a mutation, then read the original
    // assignment's _result after a second write to the same variable.
    private const string Locals = """
        {"RootObject":{"Name":"Local","Components":[{"__type":"Sandbox.PointLight",
          "OnComponentUpdate":{"__version":9,"Variables":[
            {"Name":"amount","Type":"System.Private.CoreLib/System.Single","Default":2},
            {"Name":"count","Type":"System.Int32","Default":16777217},
            {"Name":"flag","Type":"System.Boolean"},
            {"Name":"offset","Type":"Vector3","Default":"1,2,3"},
            {"Name":"tint","Type":"Color","Default":"0.25,0.5,1,1"},
            {"Name":"facing","Type":"Rotation","Default":"0,0,1,0"}],
          "Nodes":[
            {"Id":0,"Type":"input"},
            {"Id":1,"Type":"scene.get","Properties":{"T":"Sandbox.PointLight"}},
            {"Id":2,"Type":"var","Properties":{"_var":"amount"}},
            {"Id":3,"Type":"op.multiply"},
            {"Id":4,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":5,"Type":"var","Properties":{"_var":"amount","_kind":1}},
            {"Id":6,"Type":"property","Properties":{"_type":"Sandbox.PointLight","_name":"Radius"}},
            {"Id":7,"Type":"var","Properties":{"_var":"count","_kind":5}},
            {"Id":8,"Type":"op.equal"},
            {"Id":9,"Type":"var","Properties":{"_var":"flag","_kind":0}},
            {"Id":10,"Type":"if"},
            {"Id":11,"Type":"var","Properties":{"_var":"offset","_kind":1}},
            {"Id":12,"Type":"var","Properties":{"_var":"offset","_kind":0}},
            {"Id":13,"Type":"property","Properties":{"_type":"Sandbox.GameObject","_name":"LocalPosition"}},
            {"Id":14,"Type":"var","Properties":{"_var":"amount","_kind":3}},
            {"Id":15,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity","_kind":1}},
            {"Id":16,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"LightColor"}},
            {"Id":17,"Type":"property","Properties":{"_type":"Sandbox.GameObject","_name":"LocalRotation"}},
            {"Id":18,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Shadows"}}],
          "Links":[
            {"SrcId":0,"SrcName":"_target","DstId":1,"DstName":"_this"},
            {"SrcId":2,"SrcName":"_result","DstId":3,"DstName":"a"},
            {"SrcId":0,"SrcName":"_signal","DstId":4,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":4,"DstName":"_target"},
            {"SrcId":3,"SrcName":"_result","DstId":4,"DstName":"_value"},
            {"SrcId":4,"SrcName":"_signal","DstId":5,"DstName":"_signal"},
            {"VarName":"amount","DstId":5,"DstName":"_value"},
            {"SrcId":5,"SrcName":"_signal","DstId":6,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":6,"DstName":"_target"},
            {"SrcId":3,"SrcName":"_result","DstId":6,"DstName":"_value"},
            {"SrcId":6,"SrcName":"_signal","DstId":7,"DstName":"_signal"},
            {"SrcId":7,"SrcName":"_result","DstId":8,"DstName":"a"},
            {"SrcId":7,"SrcName":"_signal","DstId":9,"DstName":"_signal"},
            {"SrcId":8,"SrcName":"_result","DstId":9,"DstName":"_value"},
            {"SrcId":9,"SrcName":"_signal","DstId":10,"DstName":"_signal"},
            {"VarName":"flag","DstId":10,"DstName":"condition"},
            {"SrcId":10,"SrcName":"true","DstId":11,"DstName":"_signal"},
            {"SrcId":10,"SrcName":"false","DstId":12,"DstName":"_signal"},
            {"SrcId":10,"SrcName":"_signal","DstId":13,"DstName":"_signal"},
            {"SrcId":0,"SrcName":"_target","DstId":13,"DstName":"_target"},
            {"VarName":"offset","DstId":13,"DstName":"_value"},
            {"SrcId":13,"SrcName":"_signal","DstId":14,"DstName":"_signal"},
            {"SrcId":14,"SrcName":"_signal","DstId":15,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":15,"DstName":"_target"},
            {"SrcId":5,"SrcName":"_result","DstId":15,"DstName":"_value"},
            {"SrcId":15,"SrcName":"_signal","DstId":16,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":16,"DstName":"_target"},
            {"VarName":"tint","DstId":16,"DstName":"_value"},
            {"SrcId":16,"SrcName":"_signal","DstId":17,"DstName":"_signal"},
            {"SrcId":0,"SrcName":"_target","DstId":17,"DstName":"_target"},
            {"VarName":"facing","DstId":17,"DstName":"_value"},
            {"SrcId":17,"SrcName":"_signal","DstId":18,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":18,"DstName":"_target"},
            {"VarName":"flag","DstId":18,"DstName":"_value"}],
          "Defaults":{"$3.b":3,"$8.b":16777218,"$11._value":"3,4,5","$12._value":"10,20,30","$14._value":7}}
        }]}}
        """;

    private void TestVariables()
    {
        foreach (bool matched in new[] { true, false })
        {
            var scene = SboxScene.Parse(matched ? Locals : Locals.Replace("16777218", "16777219"));
            Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
            using var packed = new PackedScene();
            Check(packed.Pack(scene.Root) == Error.Ok, "pack local variables");
            scene.Root.Free();
            var copy = packed.Instantiate();
            AddChild(copy);
            var owner = copy.GetNode<Node3D>("Local");
            var graph = owner.GetNode<ActionGraph>("OnComponentUpdate");
            var light = owner.GetNode<OmniLight3D>("Light");
            var position = matched ? new Vector3(-6, 8, -4) : new Vector3(-20, 30, -10);
            for (int eventIndex = 0; eventIndex < 2; ++eventIndex)
            {
                graph._Process(0.125);
                Check(light.LightEnergy == 10 && Mathf.IsEqualApprox(light.OmniRange, 12 * SboxScene.MetresPerInch),
                    "getter refresh, setter result snapshot, compound property and per-event reset");
                Check(light.ShadowEnabled == matched && owner.Position.IsEqualApprox(position * SboxScene.MetresPerInch),
                    "full-width integer comparison and branch-local assignment");
                Check(light.LightColor.IsEqualApprox(new Color(0.25f, 0.5f, 1)) &&
                    owner.Basis.Z.IsEqualApprox(Vector3.Forward), "color and rotation defaults");
            }
            copy.Free();
        }
        foreach (string bad in new[] { Locals.Replace("\"VarName\":\"amount\"", "\"VarName\":\"missing\""),
            Locals.Replace("System.Boolean", "System.Single"), Locals.Replace("\"_kind\":5", "\"_kind\":42"),
            Locals.Replace("\"Name\":\"flag\"", "\"Name\":\"count\"") })
        {
            var skipped = SboxScene.Parse(bad);
            Check(skipped.Warnings.Exists(w => w.Contains("Skipped ActionGraph")) &&
                skipped.Root.GetNodeOrNull("Local/OnComponentUpdate") == null, "invalid variable compiled");
            skipped.Root.Free();
        }
    }

    // The v9 serializer uses Value links for inline arrays and scalar arguments.
    // Each outer value contributes twice, and the zero-based index resets at each new foreach.
    private const string Loops = """
        {"RootObject":{"Name":"Loops","Components":[{"__type":"Sandbox.PointLight",
          "OnComponentUpdate":{"__version":9,"Variables":[{"Name":"sum","Type":"System.Int32"}],
          "Nodes":[
            {"Id":0,"Type":"input"},
            {"Id":1,"Type":"scene.get","Properties":{"T":"Sandbox.PointLight"}},
            {"Id":2,"Type":"forrange"},
            {"Id":3,"Type":"foreach","Properties":{"T":"System.Private.CoreLib/System.Int32"}},
            {"Id":4,"Type":"op.add"},
            {"Id":5,"Type":"op.add"},
            {"Id":6,"Type":"var","Properties":{"_var":"sum","_kind":1}},
            {"Id":7,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":8,"Type":"while"},
            {"Id":9,"Type":"op.lessthan"},
            {"Id":10,"Type":"var","Properties":{"_var":"sum","_kind":5}},
            {"Id":11,"Type":"property","Properties":{"_type":"Sandbox.PointLight","_name":"Radius"}}],
          "Links":[
            {"SrcId":0,"SrcName":"_target","DstId":1,"DstName":"_this"},
            {"SrcId":0,"SrcName":"_signal","DstId":2,"DstName":"_signal"},
            {"Value":3,"DstId":2,"DstName":"count"},
            {"Value":5,"DstId":2,"DstName":"start"},
            {"Value":-2,"DstId":2,"DstName":"increment"},
            {"SrcId":2,"SrcName":"body","DstId":3,"DstName":"_signal"},
            {"Value":[2,4],"DstId":3,"DstName":"enumerable"},
            {"SrcId":3,"SrcName":"body","DstId":6,"DstName":"_signal"},
            {"SrcId":2,"SrcName":"body.value","DstId":4,"DstName":"a"},
            {"SrcId":3,"SrcName":"body.value","DstId":4,"DstName":"b"},
            {"SrcId":4,"SrcName":"_result","DstId":5,"DstName":"a"},
            {"SrcId":3,"SrcName":"body.index","DstId":5,"DstName":"b"},
            {"SrcId":5,"SrcName":"_result","DstId":6,"DstName":"_value"},
            {"SrcId":2,"SrcName":"_signal","DstId":7,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":7,"DstName":"_target"},
            {"VarName":"sum","DstId":7,"DstName":"_value"},
            {"SrcId":7,"SrcName":"_signal","DstId":8,"DstName":"_signal"},
            {"VarName":"sum","DstId":9,"DstName":"a"},
            {"Value":42,"DstId":9,"DstName":"b"},
            {"SrcId":9,"SrcName":"_result","DstId":8,"DstName":"condition"},
            {"SrcId":8,"SrcName":"body","DstId":10,"DstName":"_signal"},
            {"SrcId":8,"SrcName":"_signal","DstId":11,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":11,"DstName":"_target"},
            {"VarName":"sum","DstId":11,"DstName":"_value"}]}
        }]}}
        """;

    private void TestLoops()
    {
        void Run(string data, int before, int after, bool limit = false)
        {
            var imported = SboxScene.Parse(data);
            Check(imported.Warnings.Count == 0, string.Join(", ", imported.Warnings));
            using var packed = new PackedScene();
            Check(packed.Pack(imported.Root) == Error.Ok, "loop serialization");
            imported.Root.Free();
            var copy = packed.Instantiate();
            AddChild(copy);
            var graph = copy.GetNode<ActionGraph>("Loops/OnComponentUpdate");
            var lamp = copy.GetNode<OmniLight3D>("Loops/Light");
            for (int i = 1; i <= 2; ++i)
            {
                lamp.LightEnergy = 100;
                lamp.OmniRange = 5;
                graph._Process(0.01);
                Check(lamp.LightEnergy == before, $"nested loop accumulation {lamp.LightEnergy} != {before}");
                Check(Mathf.IsEqualApprox(lamp.OmniRange, limit ? 5 : after * SboxScene.MetresPerInch),
                    "while loop condition and continuation");
                Check(graph.LoopLimitCount == (limit ? i : 0), "loop budget");
            }
            copy.Free();
        }
        Run(Loops, 39, 42);
        Run(Loops.Replace("\"Value\":-2", "\"Value\":0"), 51, 51);
        Run(Loops.Replace("[2,4]", "[]"), 0, 42);
        Run(Loops.Replace("\"Value\":42", "\"Value\":1024"), 39, 1024);
        Run(Loops.Replace("\"Value\":42", "\"Value\":1055"), 39, 0, true);

        foreach (var bad in new[] {
            Loops.Replace("\"VarName\":\"sum\",\"DstId\":7", "\"SrcId\":3,\"SrcName\":\"body.value\",\"DstId\":7"),
            Loops.Replace("\"SrcId\":2,\"SrcName\":\"body.value\"", "\"SrcId\":2,\"SrcName\":\"body.index\""),
            Loops.Replace("[2,4]", "[true]") })
        {
            var rejected = SboxScene.Parse(bad);
            Check(rejected.Warnings.Exists(w => w.Contains("Skipped ActionGraph")), "invalid loop accepted");
            rejected.Root.Free();
        }
    }

    private const string Delays = """
        {"GameObjects":[{"Name":"Source","Components":[{"__type":"Sandbox.SceneInformation",
          "OnComponentUpdate":{"__version":9,"Nodes":[
            {"Id":0,"Type":"input"},
            {"Id":1,"Type":"scene.ref"},
            {"Id":2,"Type":"all","Properties":{"count":2}},
            {"Id":3,"Type":"time.delay"},
            {"Id":4,"Type":"time.delayobj"},
            {"Id":5,"Type":"time.delta"},
            {"Id":6,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Intensity"}},
            {"Id":7,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"Shadows"}},
            {"Id":8,"Type":"property","Properties":{"_type":"Sandbox.Light","_name":"LightColor"}}],
          "Links":[
            {"SrcId":0,"SrcName":"_signal","DstId":2,"DstName":"_signal"},
            {"SrcId":2,"SrcName":"body.0","DstId":3,"DstName":"_signal"},
            {"SrcId":5,"SrcName":"_result","DstId":3,"DstName":"seconds"},
            {"SrcId":3,"SrcName":"_signal","DstId":6,"DstName":"_signal"},
            {"SrcId":5,"SrcName":"_result","DstId":6,"DstName":"_value"},
            {"SrcId":1,"SrcName":"_result","DstId":6,"DstName":"_target"},
            {"SrcId":2,"SrcName":"body.1","DstId":4,"DstName":"_signal"},
            {"SrcId":0,"SrcName":"_target","DstId":4,"DstName":"target"},
            {"SrcId":4,"SrcName":"_signal","DstId":7,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":7,"DstName":"_target"},
            {"SrcId":2,"SrcName":"_signal","DstId":8,"DstName":"_signal"},
            {"SrcId":1,"SrcName":"_result","DstId":8,"DstName":"_target"}],
          "Defaults":{"$1.component":{"component_id":"81337c86-b77d-4427-b8e6-29fbee1a7bae"},
            "$4.seconds":0.04,"$7._value":true,"$8._value":"0,1,0,1"}}
        }]},{"Name":"Lamp","Components":[{"__type":"Sandbox.PointLight",
          "__guid":"81337c86-b77d-4427-b8e6-29fbee1a7bae"}]}]}
        """;

    private async System.Threading.Tasks.Task TestDelays()
    {
        var scene = SboxScene.Parse(Delays);
        Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
        using var packed = new PackedScene();
        Check(packed.Pack(scene.Root) == Error.Ok, "pack delays");
        var copy = packed.Instantiate();

        OmniLight3D Begin(Node root)
        {
            AddChild(root);
            var graph = root.GetNode<ActionGraph>("Source/OnComponentUpdate");
            graph.SetProcess(false);
            var lamp = root.GetNode<OmniLight3D>("Lamp/Light");
            lamp.LightEnergy = 1;
            lamp.LightColor = Colors.Red;
            lamp.ShadowEnabled = false;
            graph._Process(0.32);
            graph._Process(0.16);
            return lamp;
        }
        var tree = GetTree();
        async System.Threading.Tasks.Task Frames(int count)
        {
            while (count-- > 0) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        var live = Begin(scene.Root);
        var removed = Begin(copy);
        copy.GetNode("Source").QueueFree();
        tree.Paused = true;
        try
        {
            await Frames(7);
            Check(!live.ShadowEnabled && live.LightEnergy == 1 && live.LightColor == Colors.Red, "paused delay ran");
        }
        finally { tree.Paused = false; }
        await Frames(6);
        Check(live.ShadowEnabled && live.LightEnergy == 1 && live.LightColor == Colors.Red,
            "short parallel arm must run before long arm and join");
        await Frames(8);
        Check(Mathf.IsEqualApprox(live.LightEnergy, 0.16f) && live.LightColor == Colors.Green, "first completed join");
        await Frames(10);
        Check(Mathf.IsEqualApprox(live.LightEnergy, 0.32f), "overlapping events shared registers");
        Check(!removed.ShadowEnabled && removed.LightColor == Colors.Red && Mathf.IsEqualApprox(removed.LightEnergy, 0.32f),
            "destroyed target must cancel the object wait and join but preserve the independent scene delay");
        scene.Root.Free();
        copy.Free();

        var skipped = SboxScene.Parse(Delays.Replace("\"$4.seconds\":0.04", "\"$4.ct\":1,\"$4.seconds\":0.04"));
        Check(skipped.Warnings.Exists(w => w.Contains("Skipped ActionGraph")), "custom token was ignored");
        skipped.Root.Free();
    }

    public override async void _Ready()
    {
        try
        {
            await TestDelays();
            TestLoops();
            TestVariables();
            TestBranches();
            TestMovement();
            var material = new StandardMaterial3D();
            var mesh = new BoxMesh { Material = material };
            var scene = SboxScene.Parse(Data, _ => mesh);
            Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
            using var packed = new PackedScene();
            Check(packed.Pack(scene.Root) == Error.Ok, "graph serialization");
            var copy = packed.Instantiate();
            AddChild(scene.Root);
            AddChild(copy);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            foreach (Node root in new Node[] { scene.Root, copy })
            {
                var source = root.GetNode<Node3D>("Source");
                Check(source.Position.IsEqualApprox(new Vector3(-20, 30, -10) * SboxScene.MetresPerInch), "enabled position");
                var graph = source.GetNode<ActionGraph>("OnComponentUpdate");
                Check(graph.ExecutionCount > 0, "update dispatch");
                var renderer = root.GetNode<MeshInstance3D>("Target/Model");
                Check(renderer.GetActiveMaterial(0) is StandardMaterial3D m && m != material &&
                    Mathf.IsEqualApprox(m.AlbedoColor.R, 0.5f), "per-instance tint");
                root.Free();
            }
            Check(material.AlbedoColor == Colors.White, "shared asset changed");

            foreach (string bad in new[] { Data.Replace("random.color", "unknown.node"),
                Data.Replace("\"SrcId\":1,\"SrcName\":\"_result\"", "\"SrcId\":2,\"SrcName\":\"_result\"") })
            {
                var skipped = SboxScene.Parse(bad, _ => mesh);
                Check(skipped.Warnings.Exists(w => w.Contains("Skipped ActionGraph")), "missing unsupported graph warning");
                skipped.Root.Free();
            }
            GD.Print("IRON_GAMEPLAY_ACTIONGRAPH_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
