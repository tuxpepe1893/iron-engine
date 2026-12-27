using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task DistanceTuning2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var body = P2.BodyCreate();
		var joint = P2.JointCreate();
		var anchor = new Vector2(100, 0);
		Box2DDistanceDrive Read()
		{
			Require(Box2D.DistanceJointTryGetDrive(joint, out var drive), "Distance drive unavailable");
			return drive;
		}
		float Param(P2.DampedSpringParam param) => P2.DampedSpringJointGetParam(joint, param);

		try
		{
			P2.SpaceSetActive(space, true);
			Box2D.SpaceSetSubsteps(space, 4);
			P2.ShapeSetData(shape, 10f);
			P2.BodySetMode(body, P2.BodyMode.Rigid);
			P2.BodyAddShape(body, shape);
			P2.BodySetParam(body, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetParam(body, P2.BodyParameter.Mass, 1f);
			P2.BodySetState(body, P2.BodyState.Transform, new Transform2D(0, anchor));
			P2.BodySetSpace(body, space);
			P2.BodySetState(body, P2.BodyState.CanSleep, false);
			await Frames(2);

			P2.JointMakeDampedSpring(joint, Vector2.Zero, anchor, default, body);
			Require(Box2D.DistanceJointSetLength(joint, float.MaxValue) &&
				Mathf.IsEqualApprox(Read().RestLength, Param(P2.DampedSpringParam.RestLength)) &&
				Read().RestLength < float.MaxValue, "Clamped length not reflected by standard API");
			Require(Box2D.DistanceJointSetLength(joint, 60) &&
				Box2D.DistanceJointSetSpring(joint, true, 4, 1), "Direct distance tuning");
			var configured = Read();
			Require(!Box2D.DistanceJointSetLength(joint, 0) && !Box2D.DistanceJointSetLength(joint, float.NaN) &&
				!Box2D.DistanceJointSetSpring(joint, false, 7, -1) &&
				!Box2D.DistanceJointSetSpring(joint, false, float.PositiveInfinity, 2) && Read() == configured,
				"Rejected tuning mutated the distance joint");

			float omega = 4 * Mathf.Tau;
			Require(Mathf.IsEqualApprox(Param(P2.DampedSpringParam.Stiffness), omega * omega) &&
				Mathf.IsEqualApprox(Param(P2.DampedSpringParam.RestLength), 60) &&
				Mathf.IsEqualApprox(Param(P2.DampedSpringParam.Damping), 1), "Standard parameter readback");
			P2.BodySetParam(body, P2.BodyParameter.Mass, 4);
			Require(Mathf.IsEqualApprox(Read().SpringHertz, 4) &&
				Mathf.IsEqualApprox(Param(P2.DampedSpringParam.Stiffness), 4 * omega * omega),
				"Direct frequency changed after mass update");
			await Frames(36);
			Require(Mathf.Abs(Read().Length - 60) < 0.2f, $"Spring failed to settle: {Read()}");

			P2.DampedSpringJointSetParam(joint, P2.DampedSpringParam.Stiffness, omega * omega);
			Require(Mathf.IsEqualApprox(Read().SpringHertz, 2), "Fixed stiffness did not replace direct frequency");
			P2.BodySetParam(body, P2.BodyParameter.Mass, 1);
			Require(Mathf.IsEqualApprox(Read().SpringHertz, 4), "Fixed stiffness used the previous mass");

			Require(Box2D.DistanceJointSetSpring(joint, true, 0, 1) &&
				Box2D.DistanceJointSetMotor(joint, true, 60, 6000), "Motor-only setup");
			await Frames(12);
			Require(Read().Length > 68 && Read().SpringForce == 0, $"Zero-hertz motor: {Read()}");
			Require(Box2D.DistanceJointSetSpring(joint, false, 3, 0.75f), "Rigid setup");
			await Frames(12);
			var rigid = Read();
			Require(!rigid.SpringEnabled && rigid.SpringHertz == 3 && rigid.SpringDampingRatio == 0.75f &&
				Mathf.Abs(rigid.Length - 60) < 0.2f, $"Rigid rest length: {rigid}");

			P2.JointMakePin(joint, anchor, body);
			Require(!Box2D.DistanceJointSetSpring(joint, true, 4, 1) &&
				!Box2D.DistanceJointSetLength(joint, 10), "Non-distance joint accepted distance controls");
		}
		finally
		{
			P2.FreeRid(joint);
			P2.FreeRid(body);
			P2.FreeRid(shape);
			P2.FreeRid(space);
		}
	}
}
