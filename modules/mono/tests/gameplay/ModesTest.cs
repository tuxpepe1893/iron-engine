using Godot;
using System;
using P2 = Godot.PhysicsServer2D;
using P3 = Godot.PhysicsServer3D;

public partial class ModesTest : Node
{
    private int _ticks;
    private readonly RigidBody2D _frozen2 = new() { Freeze = true, FreezeMode = RigidBody2D.FreezeModeEnum.Kinematic };
    private readonly RigidBody3D _frozen3 = new() { Freeze = true };
    private readonly Rid _body2 = P2.BodyCreate();
    private readonly Rid _body3 = P3.BodyCreate();
    private readonly Rid _area2 = P2.AreaCreate();
    private readonly Rid _area3 = P3.AreaCreate();

    public override void _Ready()
    {
        var circle = new CircleShape2D { Radius = 10 };
        var sphere = new SphereShape3D { Radius = 1 };
        _frozen2.AddChild(new CollisionShape2D { Shape = circle });
        _frozen3.AddChild(new CollisionShape3D { Shape = sphere });
        AddChild(_frozen2);
        AddChild(_frozen3);

        var world2 = GetViewport().World2D;
        var world3 = GetViewport().World3D;
        P2.BodySetMode(_body2, P2.BodyMode.Static);
        P2.BodyAddShape(_body2, circle.GetRid());
        P2.BodySetState(_body2, P2.BodyState.Transform, new Transform2D(0, Vector2.Right * 50));
        P2.BodySetSpace(_body2, world2.Space);
        P3.BodySetMode(_body3, P3.BodyMode.RigidLinear);
        P3.BodySetParam(_body3, P3.BodyParameter.GravityScale, 0f);
        P3.BodyAddShape(_body3, sphere.GetRid());
        P3.BodySetState(_body3, P3.BodyState.Transform, new Transform3D(Basis.Identity, Vector3.Right * 5));
        P3.BodySetSpace(_body3, world3.Space);

        P2.AreaAddShape(_area2, circle.GetRid());
        P2.AreaSetTransform(_area2, new Transform2D(0, Vector2.Right * 100));
        P2.AreaSetSpace(_area2, world2.Space);
        P3.AreaAddShape(_area3, sphere.GetRid());
        P3.AreaSetTransform(_area3, new Transform3D(Basis.Identity, Vector3.Right * 10));
        P3.AreaSetSpace(_area3, world3.Space);
    }

    public override void _ExitTree()
    {
        P2.FreeRid(_area2);
        P2.FreeRid(_body2);
        P3.FreeRid(_area3);
        P3.FreeRid(_body3);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (++_ticks != 3) return;
        try
        {
            var ray2 = GetViewport().World2D.Trace.Ray(Vector2.Zero, Vector2.Right * 150);
            var ray3 = GetViewport().World3D.Trace.Ray(Vector3.Zero, Vector3.Right * 15);
            if (ray2.IgnoreDynamic().Run().GameObject != _frozen2 || ray3.IgnoreDynamic().Run().GameObject != _frozen3)
                throw new InvalidOperationException("Frozen body overlap treated as dynamic.");
            var after2 = ray2.IgnoreKeyframed();
            var after3 = ray3.IgnoreStatic();
            if (after2.Run().Collider != _body2 || after3.Run().Collider != _body3)
                throw new InvalidOperationException("Body mode filter missed a server-only collider.");
            if (after2.IgnoreStatic().Run().Hit || after3.IgnoreDynamic().Run().Hit)
                throw new InvalidOperationException("Server-only static or rigid-linear body bypassed mode filter.");
            var trigger2 = after2.IgnoreStatic().IgnoreDynamic().HitTriggers().Run();
            var trigger3 = after3.IgnoreDynamic().IgnoreKeyframed().HitTriggers().Run();
            if (!trigger2.IsTrigger || !trigger3.IsTrigger || trigger2.Collider != _area2 || trigger3.Collider != _area3)
                throw new InvalidOperationException("Area incorrectly filtered as a physics body.");

            var bounds = new Aabb(new Vector3(1, -0.5f, -0.5f), Vector3.One);
            var offset = GetViewport().World3D.Trace.Box(bounds, Vector3.Zero, Vector3.Right * 15).IgnoreStatic();
            var shifted = offset.Run();
            if (shifted.Collider != _body3 || Math.Abs(shifted.Distance - 2) > 0.05f ||
                Math.Abs(shifted.HitPosition.X - 4) > 0.05f ||
                !after3.Size(bounds.Position, bounds.End).Run().EndPosition.IsEqualApprox(shifted.EndPosition))
                throw new InvalidOperationException("Local box bounds changed the reported trace origin or contact point.");
            var pivot = new Vector3(5, -1.5f, 0);
            var rotated = offset.FromTo(pivot, pivot).Rotated(new Quaternion(Vector3.Back, Mathf.Pi / 2)).Run();
            if (!rotated.StartedSolid || rotated.Collider != _body3 || rotated.EndPosition != pivot)
                throw new InvalidOperationException("Offset box did not rotate around the trace origin.");

            GD.Print("IRON_GAMEPLAY_MODES_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
