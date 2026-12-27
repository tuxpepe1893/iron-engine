using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Box3DContactDepth()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		P3.AreaSetParam(space, P3.AreaParameter.Gravity, 10f);
		P3.AreaSetParam(space, P3.AreaParameter.GravityVector, Vector3.Down);
		var floor = Body(space, Sphere(), Vector3.Down);
		var ball = Body(space, Sphere(), Vector3.Up);
		P3.BodySetMode(ball, P3.BodyMode.Rigid);
		P3.BodySetState(ball, P3.BodyState.CanSleep, false);
		P3.BodySetMaxContactsReported(ball, 1);

		float Get(Rid body) => Box3D.BodyGetContactsReportedDepthThreshold(body);
		void Set(float value) => Box3D.BodySetContactsReportedDepthThreshold(ball, value);
		Require(Get(ball) == 0, "Contact filtering must default to disabled");
		await Frames(15);
		var state = P3.BodyGetDirectState(ball);
		Require(state.GetContactCount() == 1 && state.GetContactCollider(0) == floor, "Expected a resting sphere contact");
		Set(.1f);
		Require(Get(ball) == .1f && Get(floor) == 0, "Depth threshold must be per body");
		await Frames(15);
		Require(state.GetContactCount() == 0, "Shallow contact passed the depth threshold");
		Require(Mathf.Abs(state.Transform.Origin.Y - 1) < .05f, "Reporting threshold disabled collision response");
		Set(0);
		await Frames(3);
		Require(state.GetContactCount() == 1 && state.GetContactCollider(0) == floor, "Resetting the threshold lost the contact");
	}
}
