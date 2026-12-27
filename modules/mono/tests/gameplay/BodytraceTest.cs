using Godot;
using Iron.Gameplay;
using System;

public partial class BodytraceTest : Node
{
    private PlayerController _player;
    private StaticBody3D _lintel, _wall;
    private int _tick;

    private static StaticBody3D Barrier(Node parent, float x, float y, uint layer)
    {
        var obstacle = new StaticBody3D { Position = new Vector3(x, y, 0), CollisionLayer = layer };
        obstacle.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.4f, 1, 2) } });
        parent.AddChild(obstacle);
        return obstacle;
    }

    public override void _Ready()
    {
        var body = new CharacterBody3D { CollisionLayer = 2, CollisionMask = 2 };
        body.AddChild(new CollisionShape3D
        {
            Position = new Vector3(0.1f, 0.9f, 0),
            Shape = new CapsuleShape3D { Height = 1.8f, Radius = 0.3f }
        });
        AddChild(body);
        _player = body.AddComponent<PlayerController>();
        _player.UseInputControls = _player.UseLookControls = false;
        Barrier(body, 1, 0.5f, 2);
        Barrier(this, 2, 0.5f, 1);
        _lintel = Barrier(this, 3, 1.8f, 2);
        _wall = Barrier(this, 6, 0.5f, 2);
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (++_tick != 3) return;
        try
        {
            var start = Vector3.Zero;
            var end = Vector3.Right * 8;
            var original = _player.Body.GlobalTransform;
            var bounds = _player.BodyBox(0.5f, 0.5f);
            Check(bounds.Position.IsEqualApprox(new Vector3(-0.05f, 0, -0.15f)) &&
                bounds.Size.IsEqualApprox(new Vector3(0.3f, 0.9f, 0.3f)), "Scale keeps the capsule base and offset");

            var standing = _player.TraceBody(start, end);
            Check(standing.Hit && !standing.StartedSolid && standing.GameObject == _lintel,
                "Ignore the player, descendants and obstacles outside the mask");
            Check(Mathf.Abs(standing.EndPosition.X - 2.4f) < 0.05f && Mathf.Abs(standing.HitPosition.X - 2.8f) < 0.05f,
                "Sweep distinguishes the body origin from the contact point");
            var shortBox = _player.TraceBody(start, end, heightScale: 0.5f);
            Check(shortBox.GameObject == _wall && Mathf.Abs(shortBox.Distance - 5.4f) < 0.05f, "Pass under lintel");
            var narrow = _player.TraceBody(start, end, scale: 0.5f);
            Check(Mathf.Abs(narrow.Distance - 2.55f) < 0.05f, "Horizontal scale affects sweep extent");
            var under = Vector3.Right * 3;
            Check(_player.TraceBody(under, under).StartedSolid, "Detect initial overlap without motion");
            Check(!_player.TraceBody(under, under, heightScale: 0.5f).Hit, "Short hull clears lintel");
            var clear = _player.TraceBody(start, Vector3.Left * 2);
            Check(!clear.Hit && clear.EndPosition == Vector3.Left * 2, "Unobstructed sweep");
            bool rejected = false;
            try { _player.BodyBox(float.NaN); }
            catch (ArgumentOutOfRangeException) { rejected = true; }
            Check(rejected && _player.Body.GlobalTransform == original && !_player.IsDucking,
                "Validation and probes leave the player untouched");
            GD.Print("IRON_GAMEPLAY_BODYTRACE_PASS");
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError(ex.ToString());
            GetTree().Quit(1);
        }
    }
}
