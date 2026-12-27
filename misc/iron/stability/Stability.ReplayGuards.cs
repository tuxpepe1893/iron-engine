using Godot;
using System.Threading.Tasks;
using P2 = Godot.PhysicsServer2D;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task ReplayGuards()
	{
		var s2 = P2.SpaceCreate();
		var circle = P2.CircleShapeCreate();
		var boundary2 = P2.WorldBoundaryShapeCreate();
		var body2 = P2.BodyCreate();
		var s3 = Space();
		var boundary3 = Own(P3.WorldBoundaryShapeCreate());
		var body3 = Body(s3, Sphere());
		try
		{
			P2.ShapeSetData(circle, 10f);
			using var plane = new Godot.Collections.Array { Vector2.Up, 0f };
			P2.ShapeSetData(boundary2, plane);
			P2.BodySetMode(body2, P2.BodyMode.Static);
			P2.BodyAddShape(body2, circle);
			P2.BodySetSpace(body2, s2);
			P3.ShapeSetData(boundary3, new Plane(Vector3.Up, 0));

			// Keep both spaces inactive during worker checks. The thread guard must
			// reject otherwise valid requests even when no simulation step holds a lock.
			await Task.Run(() =>
			{
				Require(!Box2D.SpaceStartRecording(s2) && !Box3D.SpaceStartRecording(s3), "Worker started recording");
			});
			Require(Box2D.SpaceStartRecording(s2) && Box3D.SpaceStartRecording(s3), "Start guarded captures");
			await Task.Run(() =>
			{
				Require(!Box2D.SpaceStopRecording(s2) && !Box3D.SpaceStopRecording(s3), "Worker stopped recording");
				Require(!Box2D.SpaceTryGetRecordingInfo(s2, out _) && !Box3D.SpaceTryGetRecordingInfo(s3, out _),
					"Worker inspected active capture");
			});
			P2.SpaceSetActive(s2, true);
			P3.SpaceSetActive(s3, true);
			await Frames(4);
			P2.SpaceSetActive(s2, false);
			P3.SpaceSetActive(s3, false);

			// Half-spaces aren't in the native recording format. Finalize the
			// supported prefix before the new shape can enter the recorded world.
			P2.BodyAddShape(body2, boundary2);
			P3.BodyAddShape(body3, boundary3);
			Require(Box2D.SpaceTryGetRecordingInfo(s2, out var prefix2) && !prefix2.Recording &&
				prefix2.Frames > 0 && prefix2.Bodies > 0 && prefix2.Frame == 0, $"2D boundary guard {prefix2}");
			Require(Box3D.SpaceTryGetRecordingInfo(s3, out var prefix3) && !prefix3.Recording &&
				prefix3.Frames > 0 && prefix3.Bodies > 0 && prefix3.Frame == 0, $"3D boundary guard {prefix3}");
			Require(!Box2D.SpaceStartRecording(s2) && !Box3D.SpaceStartRecording(s3), "Existing boundary accepted");
			await Task.Run(() =>
			{
				Require(!Box2D.SpaceReplayStep(s2) && !Box3D.SpaceReplayStep(s3), "Worker stepped replay");
				Require(!Box2D.SpaceReplaySeek(s2, 1) && !Box3D.SpaceReplaySeek(s3, 1), "Worker sought replay");
				Require(!Box2D.SpaceReplayRestart(s2) && !Box3D.SpaceReplayRestart(s3), "Worker restarted replay");
				Require(!Box2D.SpaceTryGetReplayBodyTransform(s2, 0, out _) &&
					!Box3D.SpaceTryGetReplayBodyTransform(s3, 0, out _), "Worker inspected replay body");
				Require(!Box2D.SpaceClearRecording(s2) && !Box3D.SpaceClearRecording(s3), "Worker cleared replay");
			});
			Require(Box2D.SpaceTryGetRecordingInfo(s2, out var saved2) && saved2 == prefix2 &&
				Box3D.SpaceTryGetRecordingInfo(s3, out var saved3) && saved3 == prefix3, "Rejected calls disturbed replay");
			Require(Box2D.SpaceReplaySeek(s2, prefix2.Frames) && Box2D.SpaceTryGetRecordingInfo(s2, out var end2) &&
				end2.AtEnd && !end2.Diverged, "Unplayable 2D prefix");
			Require(Box3D.SpaceReplaySeek(s3, prefix3.Frames) && Box3D.SpaceTryGetRecordingInfo(s3, out var end3) &&
				end3.AtEnd && !end3.Diverged, "Unplayable 3D prefix");
			Require(Box2D.SpaceClearRecording(s2) && Box3D.SpaceClearRecording(s3), "Cannot release guarded replay");
			P2.BodyRemoveShape(body2, 1);
			P3.BodyRemoveShape(body3, 1);

			// One-way contacts need the adapter's pre-solve callback. Material pair
			// edits change host-owned state outside the 3D operation stream.
			P2.BodySetShapeAsOneWayCollision(body2, 0, true, 1);
			Require(!Box2D.SpaceStartRecording(s2), "One-way capture accepted");
			P2.BodySetShapeAsOneWayCollision(body2, 0, false, 0);
			Require(Box2D.SpaceStartRecording(s2) && Box3D.SpaceStartRecording(s3), "Restart after removing boundaries");
			P2.SpaceSetActive(s2, true);
			P3.SpaceSetActive(s3, true);
			await Frames(4);
			P2.BodySetShapeAsOneWayCollision(body2, 0, true, 1);
			Require(Box3D.SpaceTrySetMaterialPair(s3, 1, 2, new Box3DMaterialPair(.5f, .25f)), "Edit material pair");
			await Frames(2);
			Require(Box2D.SpaceTryGetRecordingInfo(s2, out var filtered) && !filtered.Recording &&
				filtered.Frames > 0 && Box2D.SpaceReplayStep(s2), $"Pre-solve transition {filtered}");
			Require(Box3D.SpaceTryGetRecordingInfo(s3, out var materials) && !materials.Recording &&
				materials.Frames > 0 && Box3D.SpaceReplayStep(s3), $"Material transition {materials}");
			Require(Box2D.SpaceClearRecording(s2) && Box3D.SpaceClearRecording(s3), "Release second capture");
			P2.BodySetShapeAsOneWayCollision(body2, 0, false, 0);
			Require(Box2D.SpaceStartRecording(s2), "Capture after one-way shape disabled");
			await Frames(3);
			Require(Box2D.SpaceTrySetMaterialPair(s2, 1, 2, new Box2DMaterialPair(.5f, .25f)) &&
				Box2D.SpaceTryGetRecordingInfo(s2, out var edited) && !edited.Recording &&
				Box2D.SpaceReplayStep(s2) && Box2D.SpaceClearRecording(s2), "2D pair change corrupted clip");
		}
		finally
		{
			P2.FreeRid(body2);
			P2.FreeRid(boundary2);
			P2.FreeRid(circle);
			P2.FreeRid(s2);
		}
	}
}
