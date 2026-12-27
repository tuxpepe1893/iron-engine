using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task WorldReplay()
	{
		var s2 = P2.SpaceCreate();
		var b2 = P2.BodyCreate();
		var shape = P2.CircleShapeCreate();
		var s3 = Space();
		var b3 = Body(s3, Sphere());
		try
		{
			Require(!Box2D.SpaceStartRecording(default) && !Box3D.SpaceStartRecording(default) &&
				!Box2D.SpaceTryGetRecordingInfo(default, out _) && !Box3D.SpaceTryGetRecordingInfo(default, out _),
				"Invalid recording space accepted");
			P2.ShapeSetData(shape, 14f);
			P2.BodySetMode(b2, P2.BodyMode.Rigid);
			P2.BodyAddShape(b2, shape);
			P2.BodySetSpace(b2, s2);
			P3.BodySetMode(b3, P3.BodyMode.Rigid);
			var start2 = new Transform2D(.4f, new Vector2(270, 120));
			var start3 = new Transform3D(new Basis(Vector3.Up, .7f), new Vector3(5, 9, 2));
			P2.BodySetState(b2, P2.BodyState.Transform, start2);
			P3.BodySetState(b3, P3.BodyState.Transform, start3);
			P2.BodySetState(b2, P2.BodyState.LinearVelocity, Vector2.Right * 180);
			P3.BodySetState(b3, P3.BodyState.LinearVelocity, Vector3.Right * 6);
			P2.SpaceSetActive(s2, true);
			P3.SpaceSetActive(s3, true);
			// Compare poses with the exact native snapshot, including Box2D's deterministic angle conversion.
			Require(Box2D.BodyTryGetMotionState(b2, out var initial2), "Read initial Box2D pose");
			Require(Box2D.SpaceStartRecording(s2), "Box2D capture start");
			Require(Box3D.SpaceStartRecording(s3), "Box3D capture start");
			Require(!Box2D.SpaceStartRecording(s2) && !Box3D.SpaceStartRecording(s3) &&
				!Box2D.SpaceClearRecording(s2) && !Box3D.SpaceClearRecording(s3) &&
				!Box2D.SpaceReplayStep(s2) && !Box3D.SpaceReplayStep(s3), "Recording state transitions");
			await Frames(20);
			Require(Box2D.SpaceTryGetRecordingInfo(s2, out var c2) && c2.Recording &&
				Box3D.SpaceTryGetRecordingInfo(s3, out var c3) && c3.Recording, "Capture stopped early");
			P2.BodySetState(b2, P2.BodyState.LinearVelocity, Vector2.Right * 60);
			P3.BodySetState(b3, P3.BodyState.LinearVelocity, Vector3.Right * 3);
			await Frames(20);
			Require(Box2D.SpaceStopRecording(s2), "Box2D finalize");
			Require(Box3D.SpaceStopRecording(s3), "Box3D finalize");
			Require(Box2D.SpaceTryGetRecordingInfo(s2, out var info2) && !info2.Recording &&
				info2.Bytes > 0 && info2.Frames > 32 && info2.Frame == 0, $"Box2D capture {info2}");
			Require(Box3D.SpaceTryGetRecordingInfo(s3, out var info3) && !info3.Recording &&
				info3.Bytes > 0 && info3.Frames > 32 && info3.Frame == 0, $"Box3D capture {info3}");
			int index2 = -1, index3 = -1;
			for (int i = 0; i < info2.Bodies; i++)
				if (Box2D.SpaceTryGetReplayBodyTransform(s2, i, out var pose) && pose.IsEqualApprox(initial2.Transform)) index2 = i;
			for (int i = 0; i < info3.Bodies; i++)
				if (Box3D.SpaceTryGetReplayBodyTransform(s3, i, out var pose) && pose.IsEqualApprox(start3)) index3 = i;
			Require(index2 >= 0 && index3 >= 0, $"Missing initial pose {index2} {index3}");
			Require(!Box2D.SpaceTryGetReplayBodyTransform(s2, -1, out _) &&
				!Box3D.SpaceTryGetReplayBodyTransform(s3, info3.Bodies, out _) &&
				!Box2D.SpaceReplaySeek(s2, info2.Frames + 1) && !Box3D.SpaceReplaySeek(s3, -1), "Invalid replay input");
			Require(Box2D.BodyTryGetMotionState(b2, out var live2) && live2.Transform.Origin.X > start2.Origin.X, "Live 2D motion");
			Require(Box3D.BodyTryGetMotionState(b3, out var live3) && live3.Transform.Origin.X > start3.Origin.X, "Live 3D motion");
			// Retire live bodies before playback to catch accidental references into the original world.
			P2.BodySetSpace(b2, default);
			P3.BodySetSpace(b3, default);
			for (int run = 0; run < 2; ++run)
			{
				Require(Box2D.SpaceReplayStep(s2) && Box3D.SpaceReplayStep(s3), "Replay first step");
				Require(Box2D.SpaceReplaySeek(s2, info2.Frames) && Box3D.SpaceReplaySeek(s3, info3.Frames), "Seek to end");
				Require(Box2D.SpaceTryGetRecordingInfo(s2, out var end2) && end2.AtEnd && !end2.Diverged &&
					!Box2D.SpaceReplayStep(s2), $"Box2D playback {end2}");
				Require(Box3D.SpaceTryGetRecordingInfo(s3, out var end3) && end3.AtEnd && !end3.Diverged &&
					!Box3D.SpaceReplayStep(s3), $"Box3D playback {end3}");
				Require(Box2D.SpaceTryGetReplayBodyTransform(s2, index2, out var pose2) &&
					pose2.IsEqualApprox(live2.Transform), $"Final 2D pose {pose2} expected {live2.Transform}");
				Require(Box3D.SpaceTryGetReplayBodyTransform(s3, index3, out var pose3) &&
					pose3.IsEqualApprox(live3.Transform), $"Final 3D pose {pose3} expected {live3.Transform}");
				Require(Box2D.SpaceReplaySeek(s2, 18) && Box3D.SpaceReplaySeek(s3, 18) &&
					Box2D.SpaceReplayStep(s2) && Box3D.SpaceReplayStep(s3) &&
					Box2D.SpaceTryGetRecordingInfo(s2, out var mid2) && mid2.Frame == 19 && !mid2.Diverged &&
					Box3D.SpaceTryGetRecordingInfo(s3, out var mid3) && mid3.Frame == 19 && !mid3.Diverged,
					"Backward seek to an intermediate step");
				Require(Box2D.SpaceReplaySeek(s2, 2) && Box3D.SpaceReplaySeek(s3, 2) &&
					Box2D.SpaceReplayRestart(s2) && Box3D.SpaceReplayRestart(s3), "Rewind replay");
			}
			Require(Box2D.SpaceClearRecording(s2) && Box3D.SpaceClearRecording(s3) &&
				!Box2D.SpaceReplayRestart(s2) && !Box3D.SpaceReplayRestart(s3), "Discard replay");
			Require(Box2D.SpaceStartRecording(s2) && Box3D.SpaceStartRecording(s3), "Record again before teardown");
		}
		finally
		{
			P2.FreeRid(b2);
			P2.FreeRid(shape);
			P2.FreeRid(s2);
		}
	}
}
