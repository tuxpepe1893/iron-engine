using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

// Runs the same scene in two worlds. The main world has a FloatingOrigin that rebases it while a rolling ball,
// a body created directly on the physics server and a rider on a moving kinematic platform simulate. The control
// world (a SubViewport with its own World3D) never shifts. Shifted positions plus the accumulated offset must
// match the control, so a shift is invisible to the simulation.
public partial class Runtime : Node
{
    private const int Frames = 480;
    private const float Step = 1f / 60f;
    private const float Tolerance = 0.02f;

    private sealed class World
    {
        public RigidBody3D Ball, Rider;
        public AnimatableBody3D Platform;
        public StaticBody3D Floor;
        public Rid Raw, RawShape;
    }

    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    private async Task PhysicsFrames(int count) { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame); }
    private async Task ProcessFrames(int count) { for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    private static World Populate(Node3D parent)
    {
        var world = new World();
        world.Floor = new StaticBody3D { Name = "Floor", Position = new Vector3(0, -0.5f, 0) };
        world.Floor.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(4000, 1, 4000) } });
        parent.AddChild(world.Floor);

        var bouncy = new PhysicsMaterial { Bounce = 0.4f, Friction = 0.3f };
        world.Ball = new RigidBody3D { Name = "Ball", Position = new Vector3(0, 3, 0), LinearVelocity = new Vector3(12, 0, 2), PhysicsMaterialOverride = bouncy };
        world.Ball.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.5f } });
        parent.AddChild(world.Ball);

        world.Platform = new AnimatableBody3D { Name = "Platform", Position = new Vector3(0, 1, 15), SyncToPhysics = true, PhysicsMaterialOverride = new PhysicsMaterial { Friction = 1 } };
        world.Platform.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(6, 0.5f, 6) } });
        parent.AddChild(world.Platform);
        world.Rider = new RigidBody3D { Name = "Rider", Position = new Vector3(0, 1.8f, 15), PhysicsMaterialOverride = new PhysicsMaterial { Friction = 1 } };
        world.Rider.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.6f, 0.6f, 0.6f) } });
        parent.AddChild(world.Rider);

        // A body that exists only on the physics server, so no node can carry it through the shift.
        world.Raw = PhysicsServer3D.BodyCreate();
        PhysicsServer3D.BodySetMode(world.Raw, PhysicsServer3D.BodyMode.Rigid);
        // The world the nodes actually live in; a SubViewport's World3D property can name a different one.
        PhysicsServer3D.BodySetSpace(world.Raw, parent.GetWorld3D().Space);
        world.RawShape = PhysicsServer3D.SphereShapeCreate();
        PhysicsServer3D.ShapeSetData(world.RawShape, 0.5f);
        PhysicsServer3D.BodyAddShape(world.Raw, world.RawShape);
        PhysicsServer3D.BodySetState(world.Raw, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(0, 6, -5)));
        PhysicsServer3D.BodySetState(world.Raw, PhysicsServer3D.BodyState.LinearVelocity, new Vector3(10, 0, -3));
        return world;
    }

    private static Vector3 PlatformPath(float t) => new Vector3(3 * t, 1, 15);

    public override async void _Ready()
    {
        try
        {
            Check(PhysicsServer3D.Singleton.GetClass() == "Box3DPhysicsServer3D", "Wrong 3D backend");
            await TestShiftedSimulation();
            await TestWorldScape();
            GD.Print("IRON_FLOATING_ORIGIN_PASS");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private async Task TestShiftedSimulation()
    {
        var content = new Node3D { Name = "ShiftedWorld" };
        AddChild(content);
        var main = Populate(content);

        var controlViewport = new SubViewport { OwnWorld3D = true, World3D = new World3D(), RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Size = new Vector2I(64, 64) };
        AddChild(controlViewport);
        var controlRoot = new Node3D { Name = "ControlWorld" };
        controlViewport.AddChild(controlRoot);
        var control = Populate(controlRoot);

        var origin = new FloatingOrigin { Threshold = 20, Snap = 8 };
        AddChild(origin);
        origin.Target = main.Ball.GetPath();
        origin.AddPhysicsBody(main.Raw);
        var shifts = new List<Vector3>();
        origin.OriginShifted += shift => shifts.Add(shift);

        float ballError = 0, velocityError = 0, rawError = 0, riderError = 0, platformError = 0, controlRange = 0, riderTravel = 0;
        float farthest = 0;
        for (int frame = 0; frame < Frames; frame++)
        {
            // Both platforms follow the same path in absolute coordinates; this runs before the physics step.
            float t = frame * Step;
            main.Platform.GlobalPosition = PlatformPath(t) - origin.GetTotalOffset();
            control.Platform.GlobalPosition = PlatformPath(t);
            await PhysicsFrames(1);

            var offset = origin.GetTotalOffset();
            ballError = MathF.Max(ballError, (main.Ball.GlobalPosition + offset - control.Ball.GlobalPosition).Length());
            velocityError = MathF.Max(velocityError, (main.Ball.LinearVelocity - control.Ball.LinearVelocity).Length());
            riderError = MathF.Max(riderError, (main.Rider.GlobalPosition + offset - control.Rider.GlobalPosition).Length());
            platformError = MathF.Max(platformError, (main.Platform.GlobalPosition + offset - control.Platform.GlobalPosition).Length());
            var mainRaw = ((Transform3D)PhysicsServer3D.BodyGetState(main.Raw, PhysicsServer3D.BodyState.Transform)).Origin;
            var controlRaw = ((Transform3D)PhysicsServer3D.BodyGetState(control.Raw, PhysicsServer3D.BodyState.Transform)).Origin;
            rawError = MathF.Max(rawError, (mainRaw + offset - controlRaw).Length());
            // The rebased ball stays within the threshold plus one frame of travel; the control ball does not.
            farthest = MathF.Max(farthest, new Vector2(main.Ball.GlobalPosition.X, main.Ball.GlobalPosition.Z).Length());
            controlRange = MathF.Max(controlRange, control.Ball.GlobalPosition.X);
            riderTravel = MathF.Max(riderTravel, control.Rider.GlobalPosition.X);
        }

        var total = shifts.Aggregate(Vector3.Zero, (sum, shift) => sum + shift);
        GD.Print(string.Create(CultureInfo.InvariantCulture, $"IRON_FLOATING_ORIGIN_SIM shifts={shifts.Count} offset=({total.X},{total.Y},{total.Z}) ball={ballError:E2} velocity={velocityError:E2} raw={rawError:E2} rider={riderError:E2} platform={platformError:E2} farthest={farthest:F1} control_x={controlRange:F1}"));
        Check(shifts.Count >= 2, $"Expected at least two shifts, got {shifts.Count}");
        Check(origin.GetShiftCount() == shifts.Count, "Shift counter and signal count disagree");
        Check(total.IsEqualApprox(origin.GetTotalOffset()), "Signalled shifts do not add up to the total offset");
        Check(shifts.All(s => s.Y == 0 && MathF.Abs(s.X % 8) < 1e-4f && MathF.Abs(s.Z % 8) < 1e-4f), "Shifts are not snapped to 8 m or move vertically");
        Check(controlRange > 40, $"Control ball only reached x={controlRange}; the scene never needed rebasing");
        Check(farthest < 20 + 12 * 0.2f, $"Rebased ball strayed {farthest} m from the origin");
        Check(riderTravel > 10, $"Rider on the platform only travelled to x={riderTravel}");
        Check(main.Floor.GlobalPosition.IsEqualApprox(new Vector3(0, -0.5f, 0) - new Vector3(total.X, 0, total.Z)), "Static floor was not shifted with the world");
        Check(origin.ToAbsolute(main.Ball.GlobalPosition).DistanceTo(control.Ball.GlobalPosition) < Tolerance, $"ToAbsolute {origin.ToAbsolute(main.Ball.GlobalPosition)} vs control {control.Ball.GlobalPosition}");
        Check(ballError < Tolerance, $"Ball diverged from the unshifted simulation by {ballError} m");
        Check(velocityError < 0.05f, $"Ball velocity diverged by {velocityError} m/s");
        Check(rawError < Tolerance, $"Server-only body diverged by {rawError} m");
        Check(riderError < Tolerance, $"Rider on the kinematic platform diverged by {riderError} m");
        Check(platformError < Tolerance, $"Kinematic platform diverged by {platformError} m");

        origin.QueueFree(); content.QueueFree(); controlViewport.QueueFree();
        foreach (var rid in new[] { main.Raw, control.Raw, main.RawShape, control.RawShape }) PhysicsServer3D.FreeRid(rid);
        await PhysicsFrames(2);
    }

    private async Task TestWorldScape()
    {
        var root = new Node3D { Name = "TerrainWorld" };
        AddChild(root);
        root.AddChild(new Camera3D { Current = true, Position = new Vector3(0, 50, 0) });
        var terrain = new WorldScape3D();
        root.AddChild(terrain);
        await ProcessFrames(2);
        var data = terrain.Data;
        Check(data != null, "WorldScape3D has no data");
        var extent = terrain.GetOriginShiftAlignment();
        Check(extent.X == 512 && extent.Z == 512 && extent.Y == 0, $"Unexpected shift alignment {extent}");

        data.AddRegionBlank(new Vector2I(0, 0), false);
        data.AddRegionBlank(new Vector2I(3, 0), true);
        var near = new Vector3(10, 0, 10);
        var far = new Vector3(3 * 512 + 20, 0, 7);
        data.SetHeight(near, 25f);
        data.SetHeight(far, 40f);
        Check(data.GetHeight(near) == 25f && data.GetHeight(far) == 40f, "Test heights were not stored");

        // A marker beyond the threshold makes the origin rebase on its own, in whole 512 m regions.
        var marker = new Node3D { Name = "Marker", Position = new Vector3(700, 0, 0) };
        root.AddChild(marker);
        var origin = new FloatingOrigin { Threshold = 100, Snap = 8, Target = marker.GetPath() };
        AddChild(origin);
        var shifts = new List<Vector3>();
        origin.OriginShifted += shift => shifts.Add(shift);
        await ProcessFrames(3);
        Check(shifts.Count == 1 && shifts[0].IsEqualApprox(new Vector3(512, 0, 0)), $"Expected one 512 m shift, got [{string.Join(", ", shifts)}]");
        Check(marker.GlobalPosition.IsEqualApprox(new Vector3(188, 0, 0)), $"Marker at {marker.GlobalPosition}");
        Check(data.GetOriginRegionOffset() == new Vector2I(1, 0), $"Region offset {data.GetOriginRegionOffset()}");
        Check(data.GetRegionCount() == 2, "Regions were lost by the shift");
        Check(data.GetHeight(near - new Vector3(512, 0, 0)) == 25f, "Height under the first region moved with the shift");
        Check(data.GetHeight(far - new Vector3(512, 0, 0)) == 40f, "Height under the second region moved with the shift");
        Check(float.IsNaN(data.GetHeight(near)), "The old location still has terrain");

        // A region far to one side leaves the 32 x 32 region map and comes back when the shift is undone.
        var edge = new Vector3(-16 * 512 + 5, 0, 5);
        data.AddRegionBlank(new Vector2I(-16, 0), true);
        data.SetHeight(edge, 7f);
        Check(data.GetRegionCount() == 3 && data.GetHeight(edge) == 7f, "Edge region was not created");
        Check(origin.ShiftOrigin(new Vector3(512, 0, 0)), "Manual shift refused");
        Check(data.GetRegionCount() == 2, $"Region outside the map should go dormant, {data.GetRegionCount()} active");
        Check(origin.ShiftOrigin(new Vector3(-512, 0, 0)), "Manual reverse shift refused");
        Check(data.GetRegionCount() == 3 && data.GetHeight(edge) == 7f, "Dormant region did not return with its data");
        Check(data.GetOriginRegionOffset() == new Vector2I(1, 0), "Offset did not return");

        // Files keep the coordinates they were created with, whatever the origin has shifted by since.
        var directory = Path.Combine(Path.GetTempPath(), "iron-floating-origin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        data.SaveDirectory(directory);
        var names = Directory.GetFiles(directory, "terrain*.res").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Directory.Delete(directory, true);
        Check(names.SequenceEqual(new[] { "terrain-15_00.res", "terrain_00_00.res", "terrain_03_00.res" }), $"Saved region files {string.Join(", ", names)}");

        GD.Print($"IRON_FLOATING_ORIGIN_TERRAIN shifts={origin.GetShiftCount()} offset={origin.GetTotalOffset()} regions={data.GetRegionCount()} files={string.Join(",", names)}");
        origin.QueueFree(); root.QueueFree();
        await PhysicsFrames(2);
    }
}
