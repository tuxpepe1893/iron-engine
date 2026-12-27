using Godot;
using System.Threading.Tasks;

public partial class Stability
{
	private async Task MoverQueries3D()
	{
		const ulong layer = 1UL << 50;
		var space = Space();
		var shape = Own(PhysicsServer3D.BoxShapeCreate());
		PhysicsServer3D.ShapeSetData(shape, Vector3.One * .5f);
		var start = new Transform3D(Basis.Identity, new Vector3(5, 0, 0));
		var end = new Transform3D(Basis.Identity, new Vector3(3, 0, 0));
		var body = Body(space, shape, start.Origin);
		Require(Box3D.ObjectSetCollisionFilter(body, new BoxCollisionFilter(layer, 0)), "mover target filter");
		await Frames(2);

		var mover = new Box3DMoverCapsule(Vector3.Zero, Vector3.Down * .3f, Vector3.Up * .3f, .25f);
		var travel = Vector3.Right * 10;
		var exclude = new Godot.Collections.Array<Rid> { body };
		Require(Box3D.SpaceTryCastMover(space, mover, travel, out var fraction, layer) &&
				Mathf.Abs(fraction - .425f) < .01f, "mover sweep with high category and zero reciprocal mask");
		Require(Box3D.SpaceTryCastMover(space, mover, travel, out var miss, 1) && miss == 1 &&
				Box3D.SpaceTryCastMover(space, mover, travel, out miss, layer, exclude) && miss == 1, "mover mask and exclusion");
		Require(!Box3D.SpaceTryCastMover(space, mover with { Radius = 0 }, travel, out _) &&
				!Box3D.SpaceTryCastMover(default, mover, travel, out _), "invalid mover or space accepted");
		Require(Box3D.BodyTryTimeOfImpactMover(body, mover, travel, start, end, out var hit, layer) &&
				hit.Collider == body && hit.ShapeIndex == 0 && hit.Normal.X < -.99f &&
				Mathf.Abs(hit.Fraction - 4.25f / 12) < .01f && Mathf.Abs(hit.Point.X - 3.792f) < .02f, "moving platform impact");
		Require(!Box3D.BodyTryTimeOfImpactMover(body, mover, travel, start, end, out _, 1), "masked moving platform");

		var touching = mover with { Origin = new Vector3(4.35f, 0, 0) };
		var planes = Box3D.SpaceCollideMover(space, touching, layer, maxResults: 1);
		Require(planes.Length == 1 && planes[0].Collider == body && planes[0].ShapeIndex == 0 &&
				planes[0].ShapeGeneration == Box3D.BodyGetShapeInstance(body, 0).Generation &&
				planes[0].Plane.Normal.X < -.99f && Mathf.Abs(planes[0].Plane.D - .1f) < .01f &&
				Mathf.Abs(planes[0].Point.X - 4.5f) < .01f, "world contact point and relative displacement plane");
		Require(Box3D.SpaceCollideMover(space, touching, layer, exclude).Length == 0 &&
				Box3D.SpaceCollideMover(space, touching, layer, maxResults: 0).Length == 0, "mover plane filters");
		var predicted = touching with { Origin = touching.Origin - Vector3.Right * 2 };
		var contacts = Box3D.BodyCollideMover(body, predicted, end, layer);
		Require(contacts.Length == 1 && Mathf.Abs(contacts[0].Point.X - 2.5f) < .01f &&
				Box3D.BodyCollideMover(body, predicted, start, layer).Length == 0 &&
				Box3D.SpaceCollideMover(space, predicted, layer).Length == 0, "hypothetical pose moved the live body");

		var delta = new Vector3(.25f, 0, .5f);
		var velocity = new Vector3(2, 0, 3);
		Require(Box3D.TrySolveMoverPlanes(delta, velocity, planes, out var rigid) && rigid.Iterations > 0 &&
				rigid.Pushes.Length == 1 && Mathf.Abs(rigid.Pushes[0] - .345f) < .01f &&
				rigid.Delta.DistanceTo(new Vector3(-.095f, 0, .5f)) < .01f &&
				rigid.Velocity.DistanceTo(new Vector3(0, 0, 3)) < .01f, "mover recovery and tangential sliding");
		planes[0] = planes[0] with { PushLimit = .05f, ClipVelocity = false };
		Require(Box3D.TrySolveMoverPlanes(delta, velocity, planes, out var soft) && soft.Velocity == velocity &&
				Mathf.Abs(soft.Delta.X - .2f) < .01f, "soft contact limit");
		planes[0] = planes[0] with { PushLimit = -1 };
		Require(!Box3D.TrySolveMoverPlanes(delta, velocity, planes, out _), "invalid mover push accepted");
		Require(Box3D.TrySolveMoverPlanes(delta, velocity, default, out var free) && free.Delta == delta &&
				free.Velocity == velocity && free.Pushes.Length == 0, "unconstrained motion");
		PhysicsServer3D.BodySetSpace(body, default);
		Require(Box3D.BodyCollideMover(body, touching, start).Length == 0 &&
				!Box3D.BodyTryTimeOfImpactMover(body, mover, travel, start, end, out _), "detached mover target");
	}
}
