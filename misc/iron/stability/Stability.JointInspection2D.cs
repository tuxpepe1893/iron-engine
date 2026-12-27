using Godot;
using System;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;

public partial class Stability
{
	private async Task JointInspection2D()
	{
		var space = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var a = P2.BodyCreate();
		var b = P2.BodyCreate();
		var joint = P2.JointCreate();
		var pin = P2.JointCreate();
		var pivot = new Vector2(100, 50);
		var position = new Vector2(150, 50);
		try
		{
			P2.ShapeSetData(circle, 10f);
			P2.BodySetMode(a, P2.BodyMode.Static);
			P2.BodySetMode(b, P2.BodyMode.Rigid);
			P2.BodyAddShape(a, circle);
			P2.BodyAddShape(b, circle);
			P2.BodySetState(b, P2.BodyState.Transform, new Transform2D(0, position));
			P2.BodySetSpace(a, space);
			P2.BodySetSpace(b, space);
			P2.BodySetState(b, P2.BodyState.CanSleep, true);
			P2.SpaceSetActive(space, true);
			Require(!Box2D.JointTryGetNativeState(joint, out _) && !Box2D.JointWakeBodies(joint), "Empty joint inspected");
			Require(Box2D.JointMakeWeld(joint, pivot, a, b) && Box2D.JointSetEventThresholds(joint, 75, 125) &&
					Box2D.JointSetConstraintTuning(joint, 16, .75f), "Weld setup");
			P2.JointMakePin(pin, position, b);
			var ids = Box2D.BodyGetNativeJoints(b);
			Require(ids.Length == 2 && Array.IndexOf(ids, joint) >= 0 && Array.IndexOf(ids, pin) >= 0 &&
					Box2D.BodyGetNativeJoints(a).Length == 1, "Native joint adjacency");
			Require(Box2D.JointTryGetNativeState(joint, out var state) &&
					state.Type == Box2DNativeJointType.Weld && state.BodyA == a && state.BodyB == b &&
					state.FrameA.Origin.DistanceTo(pivot) < .001f && state.FrameB.Origin.DistanceTo(pivot - position) < .001f &&
					Mathf.IsEqualApprox(state.ForceThreshold, 75) && Mathf.IsEqualApprox(state.TorqueThreshold, 125) &&
					!state.CollideConnected && state.LinearSeparation < .001f && state.AngularSeparation == 0 &&
					state.Hertz == 16 && state.DampingRatio == .75f, "Weld frames, thresholds or tuning");
			Require(Box2D.JointTryGetNativeState(pin, out state) && state.Type == Box2DNativeJointType.Revolute &&
					!state.BodyA.IsValid && state.BodyB == b && state.FrameA.Origin.DistanceTo(position) < .001f &&
					state.FrameB.Origin.Length() < .001f, "World pin endpoint order");
			P2.JointDisableCollisionsBetweenBodies(joint, false);
			P2.BodySetState(b, P2.BodyState.Sleeping, true);
			Require(Box2D.JointTryGetNativeState(joint, out state) && !state.Awake && state.CollideConnected &&
					Box2D.JointWakeBodies(pin) && Box2D.JointTryGetNativeState(joint, out state) && state.Awake,
					"Joint sleep and wake");
			P2.JointClear(pin);
			Require(!Box2D.JointTryGetNativeState(pin, out _) && !Box2D.JointWakeBodies(pin) &&
					Box2D.BodyGetNativeJoints(b).Length == 1, "Cleared pin still listed");
			P2.JointMakePin(joint, position, b);
			Require(Box2D.JointTryGetNativeState(joint, out state) && state.Type == Box2DNativeJointType.Revolute &&
					Box2D.BodyGetNativeJoints(a).Length == 0 && Box2D.BodyGetNativeJoints(b).Length == 1, "Replaced joint");
			P2.BodySetSpace(b, default);
			await Frames(1);
			Require(!Box2D.JointTryGetNativeState(joint, out _) && !Box2D.JointWakeBodies(joint) &&
					Box2D.BodyGetNativeJoints(b).Length == 0, "Detached joint");
		}
		finally
		{
			P2.FreeRid(pin);
			P2.FreeRid(joint);
			P2.FreeRid(b);
			P2.FreeRid(a);
			P2.FreeRid(circle);
			P2.FreeRid(space);
		}
	}
}
