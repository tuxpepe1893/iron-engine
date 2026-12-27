using Godot;
using System;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task CheckSceneJoints()
	{
		var anchor = new Vector2(100, -100);
		var body = new RigidBody2D { Name = "Load", Position = anchor, CanSleep = false };
		body.AddChild(new CollisionShape2D { Shape = new CircleShape2D { Radius = 10 } });
		AddChild(body);
		var pin = new PinJoint2D { NodeA = "../Load", Position = anchor, MotorEnabled = true, MotorTargetVelocity = 2 };
		AddChild(pin);
		await Frames(15);
		Require(Box2D.PinJointTryGetDrive(pin.GetRid(), out var state) && state.MotorEnabled &&
			body.Position.DistanceTo(anchor) < 1 && body.Rotation > 0.25f, $"Scene pin failed: {body.Position}, {state}");
		body.ProcessMode = ProcessModeEnum.Disabled;
		Require(!Box2D.PinJointTryGetDrive(pin.GetRid(), out _), "Disabled body retained joint");
		body.ProcessMode = ProcessModeEnum.Inherit;
		Require(Box2D.PinJointTryGetDrive(pin.GetRid(), out _), "Re-enabled body lost joint");
		var other = new RigidBody2D { Name = "Other", Position = anchor, ProcessMode = ProcessModeEnum.Disabled };
		AddChild(other);
		pin.NodeB = "../Other";
		Require(!Box2D.PinJointTryGetDrive(pin.GetRid(), out _), "Disabled endpoint left a stale world joint");
		other.ProcessMode = ProcessModeEnum.Inherit;
		Require(Box2D.PinJointTryGetDrive(pin.GetRid(), out _), "Failed to attach second endpoint");
		other.ProcessMode = ProcessModeEnum.Disabled;
		pin.NodeB = "../Missing";
		other.Free();
		Require(!Box2D.PinJointTryGetDrive(pin.GetRid(), out _), "Missing path created a world attachment");
		pin.NodeA = "";
		pin.NodeB = "../Load";
		Require(Box2D.PinJointTryGetDrive(pin.GetRid(), out _), "Reversed world pin did not bind");
		body.QueueFree();
		await Frames(2);
		Require(!Box2D.PinJointTryGetDrive(pin.GetRid(), out _), "Deleted node retained world pin");
		pin.QueueFree();

		var load = new RigidBody2D { Name = "Weight", Position = anchor, GravityScale = 0 };
		load.AddChild(new CollisionShape2D { Shape = new CircleShape2D { Radius = 10 } });
		AddChild(load);
		var spring = new DampedSpringJoint2D { Position = anchor, NodeA = "../Weight", Length = 70 };
		AddChild(spring);
		Require(Box2D.DistanceJointTryGetDrive(spring.GetRid(), out var drive) &&
			Math.Abs(drive.RestLength - 70) < 0.01f, "Scene spring rest length");
		spring.Free();
		var groove = new GrooveJoint2D { Position = anchor, NodeB = "../Weight", Length = 80 };
		AddChild(groove);
		Require(Box2D.GrooveJointTryGetDrive(groove.GetRid(), out _), "Scene world groove did not bind");
		groove.Free();
		load.Free();
	}

	private async Task WorldJoints2D()
	{
		await CheckSceneJoints();
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var joint = P2.JointCreate();
		var pivot = new Vector2(75, 160);
		Transform2D Pose() => P2.BodyGetState(body, P2.BodyState.Transform).AsTransform2D();
		void Place(Vector2 position)
		{
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(0, position));
			P2.BodySetState(body, P2.BodyState.AngularVelocity, 0f);
			P2.BodySetState(body, P2.BodyState.LinearVelocity, Vector2.Zero);
		}
		try
		{
			P2.SpaceSetActive(space, true);
			P2.ShapeSetData(shape, 10f);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodyAddShape(body, shape);
			Place(pivot);
			P2.BodySetSpace(body, space);
			P2.BodySetState(body, P2.BodyState.CanSleep, false);
			P2.JointMakePin(joint, pivot, body);
			Require(Box2D.JointTryGetConstraintState(joint, out var original), "Missing world pin");
			P2.PinJointSetParam(joint, P2.PinJointParam.Softness, 3f);
			Require(P2.PinJointGetParam(joint, P2.PinJointParam.Softness) == 3f &&
				Box2D.JointTryGetConstraintState(joint, out var soft) && soft.Hertz == original.Hertz / 4,
				"Pin softness did not adjust native frequency");
			P2.PinJointSetParam(joint, P2.PinJointParam.Softness, 0f);
			Require(Box2D.JointTryGetConstraintState(joint, out var reset) && reset.Hertz == original.Hertz,
				"Pin softness did not restore previous tuning");
			Require(Box2D.PinJointSetMotor(joint, true, 3, 80000) &&
				!Box2D.PinJointSetMotor(joint, true, float.NaN, 1) &&
				P2.PinJointGetFlag(joint, P2.PinJointFlag.MotorEnabled), "Motor flag and speed validation");
			await Frames(15);
			Require(Box2D.PinJointTryGetDrive(joint, out var drive) && drive.MotorEnabled &&
				Mathf.IsEqualApprox(drive.MaxMotorTorque, 80000) && Math.Abs(drive.Speed - 3) < 0.3f &&
				Pose().Origin.DistanceTo(pivot) < 1 && Pose().Rotation > 0.4f, $"Pin lost its anchor or speed: {drive}, {Pose()}");
			Require(Box2D.PinJointSetMotor(joint, false, 0, 0) &&
				Box2D.PinJointSetSpring(joint, true, -0.35f, 5, 1) &&
				!Box2D.PinJointSetSpring(joint, false, 0, -1, 1), "Pin spring setup");
			await Frames(45);
			Require(Box2D.PinJointTryGetDrive(joint, out drive) && drive.SpringEnabled &&
				drive.MaxSpringTorque == float.MaxValue && Math.Abs(drive.Angle + 0.35f) < 0.03f,
				$"Pin spring did not converge: {drive}");

			Require(Box2D.PinJointSetSpring(joint, false, 0, 5, 1), "Disable pin spring");
			P2.PinJointSetParam(joint, P2.PinJointParam.LimitLower, -.05f);
			P2.PinJointSetParam(joint, P2.PinJointParam.LimitUpper, .05f);
			P2.BodySetState(body, P2.BodyState.CanSleep, true);
			P2.BodySetState(body, P2.BodyState.Sleeping, true);
			await Frames(2);
			Require(P2.BodyGetState(body, P2.BodyState.Sleeping).AsBool() && Pose().Rotation < -.25f,
				"Pin must start asleep outside its disabled limits");
			P2.PinJointSetFlag(joint, P2.PinJointFlag.AngularLimitEnabled, true);
			await Frames(12);
			Require(Math.Abs(Pose().Rotation) < .1f, $"Enabling pin limits failed to wake the body: {Pose()}");
			P2.BodySetState(body, P2.BodyState.CanSleep, false);
			P2.JointClear(joint);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			Place(pivot + Vector2.Right * 40);
			P2.JointMakeDampedSpring(joint, Pose().Origin, pivot, body);
			Require(Mathf.IsEqualApprox(P2.DampedSpringJointGetParam(joint, P2.DampedSpringParam.RestLength), 40),
				"Initial rest length should match the two anchors in pixels");
			P2.DampedSpringJointSetParam(joint, P2.DampedSpringParam.RestLength, 50);
			Require(Mathf.IsEqualApprox(P2.DampedSpringJointGetParam(joint, P2.DampedSpringParam.RestLength), 50),
				"Spring rest length must round trip in pixels");
			Require(Box2D.DistanceJointSetSpringForceRange(joint, -10, 15) &&
				!Box2D.DistanceJointSetSpringForceRange(joint, 15, -10) &&
				Box2D.DistanceJointSetLimits(joint, true, 20, 65) &&
				!Box2D.DistanceJointSetLimits(joint, true, 80, 65) &&
				!Box2D.DistanceJointSetLimits(joint, true, 65, 65) &&
				!Box2D.DistanceJointSetLimits(joint, true, 0, .001f) &&
				Box2D.DistanceJointTryGetDrive(joint, out var preserved) && preserved.LimitsEnabled &&
				Mathf.IsEqualApprox(preserved.LowerLimit, 20) && Mathf.IsEqualApprox(preserved.UpperLimit, 65) &&
				Box2D.DistanceJointSetMotor(joint, true, 90, 10000) &&
				!Box2D.PinJointSetMotor(joint, true, 1, 1), "Distance drive setup or type validation");
			await Frames(35);
			Require(Box2D.DistanceJointTryGetDrive(joint, out var distance) &&
				distance.MotorEnabled && distance.LimitsEnabled && distance.SpringEnabled &&
				Mathf.IsEqualApprox(distance.LowerSpringForce, -10) && Mathf.IsEqualApprox(distance.UpperSpringForce, 15) &&
				Math.Abs(distance.Length - 65) < 1.5f && Math.Abs(distance.RestLength - 50) < 0.01f,
				$"Linear motor or upper limit failed: {distance}");
			Require(Box2D.DistanceJointEnableSpring(joint, false), "Disable spring");
			await Frames(15);
			Require(Box2D.DistanceJointTryGetDrive(joint, out distance) && !distance.SpringEnabled &&
				Math.Abs(distance.Length - 50) < 1, $"Rigid distance constraint: {distance}");
			P2.JointClear(joint);
			Place(pivot + Vector2.Down * 30);
			P2.JointMakeGroove(joint, pivot, pivot + Vector2.Down * 80, Pose().Origin, default, body);
			P2.BodySetConstantForce(body, Vector2.Right * 200);
			await Frames(20);
			Require(Math.Abs(Pose().Origin.X - pivot.X) < 1, $"World groove lost its axis: {Pose()}");
			P2.BodySetSpace(body, default);
			Require(!Box2D.GrooveJointTryGetDrive(joint, out _), "Detached joint retained native drive");
		}
		finally
		{
			foreach (var rid in new[] { joint, body, shape, space }) P2.FreeRid(rid);
		}
	}
}
