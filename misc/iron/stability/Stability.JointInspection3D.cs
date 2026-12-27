using Godot;
using System;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task JointInspection3D()
	{
		var space = Space();
		var shape = Sphere(.25f);
		var a = Body(space, shape);
		var b = Body(space, shape, Vector3.Right * 5);
		P3.BodySetMode(b, P3.BodyMode.Rigid);
		var frame = Transform3D.Identity;
		var distance = Own(Box3D.DistanceJointCreate(a, Vector3.Right, b, Vector3.Zero, 3));
		var anchor = Own(Box3D.ParallelJointCreate(default, frame, b, frame));
		Require(Box3D.JointSetEventThresholds(distance, 12, 34), "Joint event thresholds");
		var ids = Box3D.BodyGetNativeJoints(b);
		Require(ids.Length == 2 && Array.IndexOf(ids, distance) >= 0 && Array.IndexOf(ids, anchor) >= 0 &&
			Box3D.BodyGetNativeJoints(a).Length == 1, "Native adjacency");
		Require(Box3D.JointTryGetNativeState(distance, out var state) &&
			state.Type == Box3DNativeJointType.Distance && state.BodyA == a && state.BodyB == b &&
			state.FrameA.Origin == Vector3.Right && state.FrameB.IsEqualApprox(frame) &&
			state.ForceThreshold == 12 && state.TorqueThreshold == 34 && !state.CollideConnected &&
			Mathf.IsEqualApprox(state.LinearSeparation, 1) && state.AngularSeparation == 0 &&
			state.Hertz >= 0 && state.DampingRatio >= 0, "Distance constraint diagnostics");
		Require(Box3D.JointTryGetNativeState(anchor, out state) && !state.BodyA.IsValid && state.BodyB == b &&
			state.Type == Box3DNativeJointType.Parallel, "Native world endpoint order");
		P3.JointDisableCollisionsBetweenBodies(distance, false);
		P3.BodySetState(b, P3.BodyState.Sleeping, true);
		Require(Box3D.JointTryGetNativeState(distance, out state) && !state.Awake && state.CollideConnected &&
			Box3D.JointWakeBodies(distance) && Box3D.JointTryGetNativeState(distance, out state) && state.Awake,
			"Sleep and wake through joint");
		Release(anchor);
		Require(Box3D.WheelJointMake(distance, a, frame, b, frame) &&
			Box3D.JointTryGetNativeState(distance, out state) && state.Type == Box3DNativeJointType.Wheel &&
			state.AngularSeparation is null && Box3D.BodyGetNativeJoints(b).Length == 1, "Wheel replacement");
		P3.BodySetSpace(b, default);
		await Frames(1);
		Require(!Box3D.JointTryGetNativeState(distance, out _) && !Box3D.JointWakeBodies(distance) &&
			Box3D.BodyGetNativeJoints(a).Length == 0 && Box3D.BodyGetNativeJoints(b).Length == 0, "Detached joint");
		P3.BodySetSpace(b, space);
		Require(Box3D.JointTryGetNativeState(distance, out _) && Box3D.BodyGetNativeJoints(a).Length == 1,
			"Recreated joint");
		P3.BodySetState(b, P3.BodyState.Transform, new Transform3D(Basis.Identity, Vector3.Back * 2));
		Require(Box3D.JointTryGetNativeState(distance, out state) && Mathf.IsEqualApprox(state.LinearSeparation, 2),
			"Wheel must measure displacement on both axes perpendicular to its suspension");
		var rotated = new Transform3D(new Basis(Vector3.Up, .7f), Vector3.Zero);
		P3.BodySetState(b, P3.BodyState.Transform, rotated);
		Require(Box3D.WeldJointMake(distance, a, rotated, b, frame) &&
			Box3D.JointTryGetNativeState(distance, out state) && state.AngularSeparation is < .0001f,
			"Weld with aligned world frames reported an angular error");
		P3.BodySetState(b, P3.BodyState.Transform, frame);
		Require(Box3D.JointTryGetNativeState(distance, out state) && state.AngularSeparation is > .699f and < .701f,
			"Weld ignored a rotated local frame");
		Release(distance);
		Require(Box3D.BodyGetNativeJoints(b).Length == 0, "Freed joint still listed");
	}
}
