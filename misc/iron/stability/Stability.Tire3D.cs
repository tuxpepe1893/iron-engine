using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Tire3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		P3.AreaSetParam(space, P3.AreaParameter.Gravity, 10f);
		P3.AreaSetParam(space, P3.AreaParameter.GravityVector, Vector3.Down);
		var chassis = Body(space, Sphere(.5f), Vector3.Up * .6f);
		P3.BodySetMode(chassis, P3.BodyMode.RigidLinear);
		P3.BodySetParam(chassis, P3.BodyParameter.Mass, 1f);
		P3.BodySetParam(chassis, P3.BodyParameter.LinearDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(chassis, P3.BodyParameter.LinearDamp, 0f);
		P3.BodySetState(chassis, P3.BodyState.CanSleep, false);
		var mount = new Transform3D(new Basis(Vector3.Back, Mathf.Pi * .5f), Vector3.Zero);
		var settings = new Box3DTireSettings
		{
			RestLength = .2f,
			MaxSuspensionLength = .3f,
			SuspensionHertz = 4,
			SuspensionDampingRatio = 1,
			BumpDampingRatio = 1,
			MaxSuspensionForce = 100,
			RollingResistance = 0
		};

		Require(!Box3D.TireJointCreate(chassis, default, Vector3.Up, chassis, mount).IsValid &&
			!Box3D.TireJointCreate(default, default, Vector3.Up, chassis, mount, settings with { HalfWidth = 1 }).IsValid,
			"Tire accepted identical bodies or impossible geometry");
		var joint = Own(Box3D.TireJointCreate(default, default, Vector3.Up, chassis, mount, settings));
		Box3DTireState Read()
		{
			Require(Box3D.TireJointTryGetState(joint, out var state), "Missing tire state");
			return state;
		}
		Require(joint.IsValid && Read().Live && Read().Settings == settings &&
			Mathf.Abs(Read().SuspensionLength - .1f) < .001f, "Unexpected tire setup or mount orientation");
		Require(!Box3D.TireJointSetContact(joint, default, Vector3.Zero) &&
			!Box3D.TireJointSetBrakeForce(joint, -1) &&
			!Box3D.TireJointSetMount(joint, mount.Scaled(Vector3.One * 2)) &&
			!Box3D.TireJointMake(joint, default, default, Vector3.Up, chassis, mount, settings with { Radius = float.NaN }) &&
			Read().Settings == settings, "Invalid tire input changed the binding");

		await Frames(60);
		var resting = Read();
		Require(Mathf.Abs(resting.NormalForce - 10) < .1f && Mathf.Abs(resting.SuspensionLength - .184f) < .005f &&
			resting.Impulses.X > 0 && resting.Impulses.Y == 0 &&
			Box3D.JointTryGetReaction(joint, out var reaction) && reaction.Force.DistanceTo(Vector3.Up * 10) < .1f,
			$"Tire did not support the chassis: {resting}");

		P3.BodySetState(chassis, P3.BodyState.LinearVelocity, new Vector3(4, 0, 2));
		await Frames(4);
		var sliding = Read();
		Require(sliding.Saturated && Mathf.Abs(sliding.LateralForce + 8) < .1f && sliding.RollingForce == 0 &&
			sliding.Impulses.Z < 0, $"Tire grip did not saturate laterally: {sliding}");
		await Frames(25);
		var velocity = P3.BodyGetDirectState(chassis).LinearVelocity;
		Require(velocity.DistanceTo(Vector3.Right * 4) < .05f, $"Free rolling was impeded: {velocity}");
		Require(Box3D.TireJointSetBrakeForce(joint, 100), "Could not apply brakes");
		await Frames(6);
		var braking = Read();
		Require(braking.Settings.BrakeForce == 100 && Mathf.Abs(braking.RollingForce + 8) < .1f &&
			braking.Impulses.W < 0 && P3.BodyGetDirectState(chassis).LinearVelocity.X < 3.5f, $"Tire braking failed: {braking}");

		P3.BodySetSpace(chassis, default);
		Require(!Read().Live && Read().Settings.BrakeForce == 100 && Read().Impulses == Vector4.Zero &&
			Box3D.TireJointSetBrakeForce(joint, 0) && Box3D.TireJointSetContact(joint, Vector3.Down * 2, Vector3.Up),
			"Detached tire lost its settings");
		P3.BodySetSpace(chassis, space);
		await Frames(3);
		var airborne = Read();
		Require(airborne.Live && airborne.Settings == settings && airborne.SuspensionLength > 2 &&
			airborne.NormalForce == 0 && airborne.RollingForce == 0 && !airborne.Saturated,
			$"Tire retained grip while airborne: {airborne}");

		var road = Body(space, Sphere(.1f), Vector3.Down * 5);
		Require(Box3D.TireJointMake(joint, road, Vector3.Up * 5, Vector3.Up, chassis, mount, settings, braking.Impulses) &&
			Read().Impulses == braking.Impulses && Read().SuspensionLength < .3f, "Tire warm start or local support failed");
		mount.Origin = Vector3.Up * .1f;
		var length = Read().SuspensionLength;
		Require(Box3D.TireJointSetMount(joint, mount) && Mathf.Abs(Read().SuspensionLength - length - .1f) < .001f,
			"Tire mount did not move the suspension");
		Release(road);
		Require(!Box3D.TireJointTryGetState(joint, out _), "Freed road retained a tire contact");
	}
}
