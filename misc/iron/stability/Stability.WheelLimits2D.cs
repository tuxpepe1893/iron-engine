using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task WheelLimits2D()
	{
		var space = P2.SpaceCreate();
		var shape = P2.CircleShapeCreate();
		var chassis = P2.BodyCreate();
		var wheel = P2.BodyCreate();
		var joint = P2.JointCreate();
		try
		{
			P2.SpaceSetActive(space, true);
			P2.ShapeSetData(shape, 8.0f);
			P2.BodySetMode(chassis, P2.BodyMode.Static);
			P2.BodySetSpace(chassis, space);
			P2.BodySetMode(wheel, P2.BodyMode.Rigid);
			P2.BodyAddShape(wheel, shape);
			P2.BodySetParam(wheel, P2.BodyParameter.GravityScale, 0f);
			P2.BodySetState(wheel, P2.BodyState.Transform, new Transform2D(0, Vector2.Right * 40));
			P2.BodySetSpace(wheel, space);
			P2.JointMakeGroove(joint, Vector2.Zero, Vector2.Right * 100, Vector2.Right * 40, chassis, wheel);
			float Travel() => P2.BodyGetState(wheel, P2.BodyState.Transform).AsTransform2D().Origin.X;
			void Push(float speed) => P2.BodySetState(wheel, P2.BodyState.LinearVelocity, Vector2.Right * speed);
			Require(Box2D.GrooveJointTryGetLimits(joint, out var limits) && limits.Enabled &&
				limits.Lower == 0 && Mathf.IsEqualApprox(limits.Upper, 100), "Original groove travel");
			Require(Box2D.GrooveJointSetLimits(joint, true, -10, 60) &&
				!Box2D.GrooveJointSetLimits(joint, false, 20, 10) &&
				!Box2D.GrooveJointSetLimits(joint, true, float.NaN, 60) &&
				Box2D.GrooveJointTryGetLimits(joint, out limits) && limits.Enabled &&
				Mathf.IsEqualApprox(limits.Lower, -10) && Mathf.IsEqualApprox(limits.Upper, 60), "Signed wheel stops");
			Push(300);
			await Frames(12);
			Require(Mathf.Abs(Travel() - 60) < 1, $"Upper wheel stop at {Travel()}");
			Push(-300);
			await Frames(24);
			Require(Mathf.Abs(Travel() + 10) < 1, $"Lower wheel stop at {Travel()}");
			Require(Box2D.GrooveJointSetLimits(joint, false, -10, 60) &&
				Box2D.GrooveJointTryGetLimits(joint, out limits) && !limits.Enabled &&
				Mathf.IsEqualApprox(limits.Upper, 60), "Disabled stops lost settings");
			Push(-300);
			await Frames(10);
			Require(Travel() < -25, "Disabled lower stop constrained travel");
			P2.JointMakePin(joint, Vector2.Right * Travel(), chassis, wheel);
			Require(!Box2D.GrooveJointSetLimits(joint, true, 0, 5) &&
				!Box2D.GrooveJointTryGetLimits(joint, out _), "Replaced wheel retained stops");
		}
		finally
		{
			foreach (var rid in new[] { joint, wheel, chassis, shape, space }) P2.FreeRid(rid);
		}
	}
}
