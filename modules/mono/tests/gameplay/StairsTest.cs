using Godot;
using Iron.Gameplay;
using System;

public partial class StairsTest : Node
{
    private partial class Listener : Component, PlayerController.IEvents
    {
        public int Up, Down;
        public void OnStep(float height)
        {
            if (height > 0) Up++;
            if (height < 0) Down++;
        }
    }

    private int _tick;
    private readonly PlayerController[] _players = new PlayerController[7];
    private readonly Listener[] _steps = new Listener[7];
    private bool _lostFloor;
    private CharacterBody3D _probe;
    private CapsuleShape3D _hull;

    private void Box(Vector3 center, Vector3 size, float angle = 0)
    {
        var body = new StaticBody3D { Position = center, RotationDegrees = Vector3.Right * angle };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
        AddChild(body);
    }

    public override void _Ready()
    {
        // Probe one wall and one descendant independently, away from the stair lanes.
        _probe = new CharacterBody3D { Position = Vector3.Right * 30 };
        _hull = new CapsuleShape3D { Height = 1.8f, Radius = 0.3f };
        _probe.AddChild(new CollisionShape3D { Shape = _hull });
        var child = new StaticBody3D { Position = Vector3.Forward, CollisionLayer = 4, CollisionMask = 0 };
        child.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One * 0.2f } });
        _probe.AddChild(child);
        AddChild(_probe);
        Box(_probe.Position + Vector3.Forward * 2, Vector3.One);
        Box(new Vector3(9, -0.5f, 0), new Vector3(24, 1, 24));
        for (int i = 0; i < _players.Length; i++)
        {
            float x = i * 3;
            var body = new CharacterBody3D { Position = new Vector3(x, 0.04f, 0), FloorSnapLength = 0.05f };
            body.AddChild(new CollisionShape3D
            {
                Shape = new CapsuleShape3D { Height = 1.8f, Radius = 0.3f }, Position = Vector3.Up * 0.9f
            });
            AddChild(body);
            var player = _players[i] = body.AddComponent<PlayerController>();
            player.UseInputControls = false;
            _steps[i] = body.AddComponent<Listener>();
            var walk = body.AddComponent<MoveModeWalk>();
            walk.StepUpHeight = 0.35f;
            walk.StepDownHeight = 0.4f;
            if (i is 4 or 5)
            {
                walk.GroundAngle = i == 4 ? 35 : 15;
                var offset = new Vector3(0, -0.1f, -2.5f).Rotated(Vector3.Right, Mathf.DegToRad(25));
                Box(new Vector3(x, 0, -1) + offset, new Vector3(2, 0.2f, 5), 25);
                continue;
            }

            float height = i == 1 ? 0.52f : 0.32f;
            Box(new Vector3(x, height / 2, -1.9f), new Vector3(2, height, 1.8f));
            if (i == 2) Box(new Vector3(x, 2.1f, -1), new Vector3(2, 0.3f, 2));
            if (i == 3) Box(new Vector3(x, 2.1f, -1.6f), new Vector3(2, 0.3f, 1));
            if (i == 6) Box(new Vector3(x, 0.32f, -3.7f), new Vector3(2, 0.64f, 1.8f));
        }
    }

    private void CheckProbe()
    {
        var start = _probe.GlobalPosition;
        var end = start + Vector3.Forward * 3;
        float Probe(Vector3 from, Vector3 to, uint mask) => PhysicsServer3D.Singleton.Call(
            "body_probe_step_wall", _probe.GetRid(), _hull.GetRid(), from, to, mask, 0.7f).AsSingle();
        var trace = _probe.GetWorld3D().Trace.IgnoreGameObjectHierarchy(_probe).Shape(_hull, start, end).WithMask(1).Run();
        Check(0, trace.Hit && !trace.StartedSolid && Mathf.IsEqualApprox(Probe(start, end, 1), trace.Fraction),
            "Probe wall fraction agrees with scene trace");
        Check(0, Probe(start, start + Vector3.Back, 1) == -1 && Probe(start, end, 2) == -1,
            "Clear path, including own capsule and masked obstacles");
        Check(0, Probe(start + Vector3.Forward * 2, end, 1) == -1, "Initial overlap suppresses lift");
        Check(0, Probe(start + Vector3.Up * 3 + Vector3.Forward * 2, start + Vector3.Forward * 2, 1) == -1,
            "A walkable surface does not need lift");
        Check(0, Probe(start, end, 5) == -2 && Probe(start + Vector3.Forward, end, 5) == -2,
            "Use hierarchy trace for child casts and overlaps");
    }

    private void Check(int lane, bool condition, string reason)
    {
        if (condition) return;
        var p = _players[lane];
        throw new Exception($"{reason}: {p.Body.Position}, normal {p.GroundNormal}, steps {_steps[lane].Up}/{_steps[lane].Down}");
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            _tick++;
            if (_tick == 3) CheckProbe();
            if (_tick is > 16 and <= 102 && !_players[0].IsOnGround) _lostFloor = true;
            if (_tick == 14)
                foreach (var player in _players) player.WishVelocity = Vector3.Forward * 2.8f;
            if (_tick == 57)
            {
                Check(0, _players[0].Body.Position.Y > 0.3f && _steps[0].Up == 1, "Climb a reachable step once");
                Check(0, _players[0].Body.Position.Z > -2.03f, "No bonus forward displacement");
                Check(0, Mathf.IsEqualApprox(_players[0].Body.FloorSnapLength, 0.05f), "Keep authored settings");
                Check(4, _players[4].Body.Position.Y > 0.22f && _players[4].GroundNormal.Y is > 0.85f and < 0.96f &&
                    _steps[4].Up == 0, "Follow a permitted slope without step events");
            }
            if (_tick == 102)
            {
                for (int i = 1; i <= 3; i++)
                    Check(i, _players[i].Body.Position.Z > -0.8f && _steps[i].Up == 0, "Reject high step or blocked route");
                Check(0, !_lostFloor && _steps[0].Down == 1 && _players[0].Body.Position.Y < 0.05f, "Snap down without falling");
                Check(5, _players[5].Body.Position.Z > -1.2f && _steps[5].Up == 0, "Reject over-limit slope");
                Check(6, _players[6].Body.Position.Y > 0.6f && _steps[6].Up == 2, "Climb consecutive steps");
                Check(0, _players[0].TryJump(), "Jump after snap");
            }
            if (_tick == 108)
            {
                Check(0, _players[0].IsAirborne && _players[0].Body.Position.Y > 0.2f, "Never snap a jump");
                GD.Print("IRON_GAMEPLAY_STAIRS_PASS");
                GetTree().Quit();
            }
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
