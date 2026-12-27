using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Wheel3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var chassis = Body(space, Sphere(.1f));
		var wheel = Body(space, Sphere(.4f), Vector3.Right * .2f);
		P3.BodySetMode(wheel, P3.BodyMode.Rigid);
		P3.BodySetParam(wheel, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetState(wheel, P3.BodyState.CanSleep, false);
		var frame = Transform3D.Identity;
		Require(!Box3D.WheelJointCreate(chassis, frame, chassis, frame).IsValid, "Wheel accepted identical endpoints");
		Require(!Box3D.WheelJointCreate(chassis, frame.Scaled(Vector3.One * 2), wheel, frame).IsValid, "Wheel accepted a scaled frame");
		var joint = Own(Box3D.WheelJointCreate(chassis, frame, wheel, frame));
		Box3DWheelState Read()
		{
			Require(Box3D.WheelJointTryGetState(joint, out var state), "Missing wheel state");
			return state;
		}
		Require(joint.IsValid && Read().Live && Read().EnableSuspensionSpring, "Wheel did not attach with native defaults");
		Require(Box3D.WheelJointSetSuspension(joint, true, 4, .8f)
			&& Box3D.WheelJointSetSuspensionLimits(joint, true, -.25f, .25f)
			&& Box3D.WheelJointSetSteering(joint, true, .25f, 5, .9f, 60)
			&& Box3D.WheelJointSetSteeringLimits(joint, true, -.35f, .35f)
			&& Box3D.WheelJointSetSpinMotor(joint, true, 8, 30), "Wheel setup failed");
		Require(!Box3D.WheelJointSetSpinMotor(joint, true, float.NaN, 10)
			&& !Box3D.WheelJointSetSteeringLimits(joint, true, .3f, -.3f)
			&& !Box3D.WheelJointSetSuspension(joint, true, -1, .5f)
			&& !Box3D.SliderJointSetLimits(joint, true, 0, 1), "Wheel accepted invalid controls");
		await Frames(35);
		var state = Read();
		Require(Mathf.Abs(state.ActualSpinSpeed - 8) < .2f && Mathf.Abs(state.SteeringAngle - .25f) < .04f,
			$"Wrong wheel spin or steering: {state}");
		Require(P3.BodyGetState(wheel, P3.BodyState.Transform).AsTransform3D().Origin.Length() < .04f, "Suspension did not return to rest");
		P3.BodySetSpace(wheel, default);
		Require(!Read().Live && Box3D.WheelJointSetSpinMotor(joint, true, -5, 25)
			&& Box3D.WheelJointSetSteering(joint, true, -.6f, 5, .9f, 20)
			&& Box3D.WheelJointSetSuspension(joint, false, 3, .6f), "Detached wheel did not retain configuration");
		P3.BodySetSpace(wheel, space);
		P3.BodySetState(wheel, P3.BodyState.LinearVelocity, Vector3.Right * 2);
		await Frames(35);
		state = Read();
		Require(state.Live && !state.EnableSuspensionSpring && state.EnableSuspensionLimit && state.EnableSteeringLimit
			&& state.MaxSpinTorque == 25 && Mathf.Abs(state.ActualSpinSpeed + 5) < .2f
			&& Mathf.Abs(state.SteeringAngle + .35f) < .05f, $"Wrong rebuilt wheel state: {state}");
		var travel = P3.BodyGetState(wheel, P3.BodyState.Transform).AsTransform3D().Origin.X;
		Require(travel > .15f && travel < .28f, $"Suspension travel escaped its limits: {travel}");
		Require(!Box3D.WheelJointMake(joint, chassis, frame, chassis, frame) && Read().SpinSpeed == -5,
			"Invalid wheel replacement destroyed the previous joint");
		Require(Box3D.WheelJointMake(joint, chassis, frame, wheel, frame) && Read().Live && !Read().EnableSpinMotor,
			"Wheel replacement did not reset the native drive");
		Release(wheel);
		Require(!Box3D.WheelJointTryGetState(joint, out _), "Freed wheel left a live joint");
	}
}
