using Godot;
using System;
using System.Threading.Tasks;

public partial class Stability
{
	private void Box2DMotionFilters()
	{
		var space = PhysicsServer2D.SpaceCreate();
		var shape = PhysicsServer2D.CircleShapeCreate();
		var mover = PhysicsServer2D.BodyCreate();
		var obstacle = PhysicsServer2D.BodyCreate();
		var area = PhysicsServer2D.AreaCreate();
		var owner = new Node2D();
		using var parameters = new PhysicsTestMotionParameters2D { Motion = new Vector2(60, 0), Margin = 0.08f, RecoveryAsCollision = true };
		using var result = new PhysicsTestMotionResult2D();
		try
		{
			PhysicsServer2D.ShapeSetData(shape, 5f);
			PhysicsServer2D.BodySetMode(mover, PhysicsServer2D.BodyMode.Kinematic);
			PhysicsServer2D.BodySetMode(obstacle, PhysicsServer2D.BodyMode.Static);
			foreach (var body in new[] { mover, obstacle }) { PhysicsServer2D.BodyAddShape(body, shape); PhysicsServer2D.BodySetSpace(body, space); }
			PhysicsServer2D.BodySetState(obstacle, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(30, 0)));
			PhysicsServer2D.BodyAttachObjectInstanceId(obstacle, owner.GetInstanceId());
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetColliderRid() == obstacle, "Character cast positive control missed its obstacle");
			parameters.ExcludeBodies = new Godot.Collections.Array<Rid> { obstacle };
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().DistanceTo(parameters.Motion) < 0.001f, "Character cast ignored excluded body RIDs");
			parameters.From = new Transform2D(0, new Vector2(24, 0));
			parameters.Motion = Vector2.Zero;
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "Overlap recovery pushed against an excluded body");
			parameters.ExcludeBodies = new Godot.Collections.Array<Rid>();
			Require(owner.GetInstanceId() > uint.MaxValue, "Object-exclusion test needs a full-width instance ID");
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong> { owner.GetInstanceId() };
			Require(parameters.ExcludeObjects.Count == 1 && parameters.ExcludeObjects[0] == owner.GetInstanceId(), "Typed object IDs did not round-trip in 2D");
			const ulong highId = (1UL << 63) + 123;
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong> { owner.GetInstanceId(), highId, owner.GetInstanceId() };
			var ids = parameters.ExcludeObjects;
			Require(ids.Count == 2 && ids.Contains(highId) && ids.Contains(owner.GetInstanceId()), "2D object IDs lost their high bit or failed to deduplicate");
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "Overlap recovery ignored excluded object IDs");
			parameters.From = Transform2D.Identity;
			parameters.Motion = new Vector2(60, 0);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Character cast ignored excluded object IDs");
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong>();
			PhysicsServer2D.BodyAddCollisionException(mover, obstacle);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Character cast ignored the mover's collision exception");
			PhysicsServer2D.BodyRemoveCollisionException(mover, obstacle);
			PhysicsServer2D.BodyAddCollisionException(obstacle, mover);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Character cast ignored the other body's collision exception");
			parameters.From = new Transform2D(0, new Vector2(24, 0)); parameters.Motion = Vector2.Zero;
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "Recovery ignored the other body's collision exception");
			PhysicsServer2D.BodyRemoveCollisionException(obstacle, mover);
			PhysicsServer2D.BodySetSpace(obstacle, default);
			PhysicsServer2D.AreaAttachObjectInstanceId(area, owner.GetInstanceId());
			PhysicsServer2D.AreaAttachCanvasInstanceId(area, highId);
			Require(PhysicsServer2D.AreaGetObjectInstanceId(area) == owner.GetInstanceId() && PhysicsServer2D.AreaGetCanvasInstanceId(area) == highId,
				"Area object and canvas IDs did not round-trip independently");
			PhysicsServer2D.AreaAddShape(area, shape);
			PhysicsServer2D.AreaSetTransform(area, new Transform2D(0, new Vector2(30, 0)));
			PhysicsServer2D.AreaSetSpace(area, space);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "Area sensor pushed character recovery");
			parameters.From = Transform2D.Identity; parameters.Motion = new Vector2(60, 0);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Area sensor blocked character motion");
			PhysicsServer2D.BodySetSpace(obstacle, space);
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetColliderRid() == obstacle, "Live removal of exclusions did not restore collision");
			PhysicsServer2D.BodySetCollisionMask(obstacle, 0);
			PhysicsServer2D.BodySetCollisionLayer(mover, 0);
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Character queries incorrectly required reciprocal collision masks");
			PhysicsServer2D.BodySetCollisionMask(mover, 0);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Character query ignored its own collision mask");
		}
		finally
		{
			PhysicsServer2D.FreeRid(area); PhysicsServer2D.FreeRid(obstacle); PhysicsServer2D.FreeRid(mover);
			PhysicsServer2D.FreeRid(shape); PhysicsServer2D.FreeRid(space);
			owner.Free();
		}
	}

	private void Box3DMotionFilters()
	{
		var space = Space(); var sphere = Sphere(0.5f);
		var mover = Body(space, sphere); var obstacle = Body(space, sphere, new Vector3(3, 0, 0));
		var area = Own(PhysicsServer3D.AreaCreate());
		var owner = new Node3D();
		using var parameters = new PhysicsTestMotionParameters3D { Motion = new Vector3(6, 0, 0), Margin = 0.001f, RecoveryAsCollision = true };
		using var result = new PhysicsTestMotionResult3D();
		try
		{
			PhysicsServer3D.BodySetMode(mover, PhysicsServer3D.BodyMode.Kinematic);
			PhysicsServer3D.BodyAttachObjectInstanceId(obstacle, owner.GetInstanceId());
			Require(PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetColliderRid() == obstacle, "3D character motion missed its positive control");
			Require(owner.GetInstanceId() > uint.MaxValue, "3D exclusion test needs a full-width object ID");
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong> { owner.GetInstanceId() };
			Require(parameters.ExcludeObjects.Count == 1 && parameters.ExcludeObjects[0] == owner.GetInstanceId(), "Typed object IDs did not round-trip in 3D");
			const ulong highId = (1UL << 63) + 123;
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong> { owner.GetInstanceId(), highId, owner.GetInstanceId() };
			var ids = parameters.ExcludeObjects;
			Require(ids.Count == 2 && ids.Contains(highId) && ids.Contains(owner.GetInstanceId()), "3D object IDs lost their high bit or failed to deduplicate");
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().DistanceTo(parameters.Motion) < 0.001f, "3D character cast ignored excluded object IDs");
			parameters.From = new Transform3D(Basis.Identity, new Vector3(2.4f, 0, 0)); parameters.Motion = Vector3.Zero;
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "3D overlap recovery ignored excluded object IDs");
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong>();
			parameters.ExcludeBodies = new Godot.Collections.Array<Rid> { obstacle };
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "3D overlap recovery ignored excluded body RIDs");
			parameters.From = Transform3D.Identity; parameters.Motion = new Vector3(6, 0, 0);
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result), "3D character cast ignored excluded body RIDs");
			parameters.ExcludeBodies = new Godot.Collections.Array<Rid>();
			PhysicsServer3D.BodyAddCollisionException(mover, obstacle);
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result), "3D character cast ignored its own exception");
			PhysicsServer3D.BodyRemoveCollisionException(mover, obstacle);
			PhysicsServer3D.BodyAddCollisionException(obstacle, mover);
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result), "3D character cast ignored the other body's exception");
			parameters.From = new Transform3D(Basis.Identity, new Vector3(2.4f, 0, 0)); parameters.Motion = Vector3.Zero;
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "3D recovery ignored the other body's exception");
			PhysicsServer3D.BodyRemoveCollisionException(obstacle, mover);
			PhysicsServer3D.BodySetSpace(obstacle, default);
			PhysicsServer3D.AreaAddShape(area, sphere);
			PhysicsServer3D.AreaSetTransform(area, new Transform3D(Basis.Identity, new Vector3(3, 0, 0)));
			PhysicsServer3D.AreaSetSpace(area, space);
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "3D area sensor pushed character recovery");
			parameters.From = Transform3D.Identity; parameters.Motion = new Vector3(6, 0, 0);
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result), "3D area sensor blocked character motion");
			PhysicsServer3D.BodySetSpace(obstacle, space);
			Require(PhysicsServer3D.BodyTestMotion(mover, parameters, result), "3D live exclusion removal did not restore collision");
			PhysicsServer3D.BodySetCollisionMask(obstacle, 0); PhysicsServer3D.BodySetCollisionLayer(mover, 0);
			Require(PhysicsServer3D.BodyTestMotion(mover, parameters, result), "3D motion incorrectly required reciprocal masks");
			PhysicsServer3D.BodySetCollisionMask(mover, 0);
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result), "3D motion ignored its own mask");
			PhysicsServer3D.BodySetCollisionMask(mover, 1);
			using var ray = new SeparationRayShape3D { Length = 3 };
			PhysicsServer3D.BodySetShape(mover, 0, ray.GetRid());
			PhysicsServer3D.BodySetState(obstacle, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(0, 0, 2)));
			parameters.Motion = Vector3.Zero;
			Require(PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Z < -1, "3D ray recovery missed its positive control");
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong> { owner.GetInstanceId() };
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "3D ray recovery ignored object exclusions");
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong>();
			parameters.ExcludeBodies = new Godot.Collections.Array<Rid> { obstacle };
			Require(!PhysicsServer3D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "3D ray recovery ignored body exclusions");
		}
		finally { Release(area); Release(obstacle); Release(mover); Release(sphere); Release(space); owner.Free(); }
	}

	private async Task Box2DOneWayMotion()
	{
		var space = PhysicsServer2D.SpaceCreate(); var mover = PhysicsServer2D.BodyCreate(); var floor = PhysicsServer2D.BodyCreate();
		var circle = PhysicsServer2D.CircleShapeCreate(); var rectangle = PhysicsServer2D.RectangleShapeCreate();
		using var parameters = new PhysicsTestMotionParameters2D { Motion = new Vector2(0, 40), Margin = 0.08f, RecoveryAsCollision = true };
		using var result = new PhysicsTestMotionResult2D();
		try
		{
			PhysicsServer2D.ShapeSetData(circle, 5f); PhysicsServer2D.ShapeSetData(rectangle, new Vector2(20, 2));
			PhysicsServer2D.BodySetMode(mover, PhysicsServer2D.BodyMode.Kinematic); PhysicsServer2D.BodySetMode(floor, PhysicsServer2D.BodyMode.Static);
			PhysicsServer2D.BodyAddShape(mover, circle); PhysicsServer2D.BodyAddShape(floor, rectangle);
			PhysicsServer2D.BodySetSpace(mover, space); PhysicsServer2D.BodySetSpace(floor, space);
			PhysicsServer2D.BodySetShapeAsOneWayCollision(floor, 0, true, 10);
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 20)));
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetCollisionNormal().Y < -0.99f, "One-way floor did not block from its solid side");
			parameters.From = new Transform2D(0, new Vector2(0, 40)); parameters.Motion = new Vector2(0, -40);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "One-way floor blocked travel from below");
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(Mathf.Pi / 2, new Vector2(20, 0)));
			parameters.From = new Transform2D(0, new Vector2(40, 0)); parameters.Motion = new Vector2(-40, 0);
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetCollisionNormal().X > 0.99f, "Rotated one-way platform lost its solid side");
			parameters.From = Transform2D.Identity; parameters.Motion = new Vector2(40, 0);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Rotated one-way platform blocked its pass-through side");
			parameters.From = new Transform2D(0, new Vector2(26, 0)); parameters.Motion = Vector2.Zero;
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().X > 0 && result.GetCollisionNormal().X > 0.99f, "Rotated one-way overlap recovery failed");
			PhysicsServer2D.BodySetMode(mover, PhysicsServer2D.BodyMode.Rigid);
			PhysicsServer2D.BodySetShapeAsOneWayCollision(floor, 0, true, 0);
			PhysicsServer2D.BodySetParam(mover, PhysicsServer2D.BodyParameter.GravityScale, 0f);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(40, 0)));
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(-60, 0));
			PhysicsServer2D.BodySetParam(mover, PhysicsServer2D.BodyParameter.LinearDampMode, (int)PhysicsServer2D.BodyDampMode.Replace);
			PhysicsServer2D.BodySetParam(mover, PhysicsServer2D.BodyParameter.LinearDamp, 0f);
			PhysicsServer2D.SpaceSetActive(space, true);
			await Frames(60);
			Require(PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin.X > 26.5f, "Rigid body crossed the solid side of a rotated one-way platform");
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.Transform, new Transform2D(0, Vector2.Zero));
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(60, 0));
			await Frames(60);
			Require(PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin.X > 40, "Rigid body could not cross the pass-through side of a rotated one-way platform");
			PhysicsServer2D.BodySetShape(floor, 0, circle);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(40, 0)));
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(-60, 0));
			await Frames(60);
			Require(PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin.X > 29.5f, "Circle contact ordering reversed the platform's solid side");
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.Transform, new Transform2D(0, Vector2.Zero));
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(60, 0));
			await Frames(60);
			Require(PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin.X > 40, "Circle contact ordering blocked the pass-through side");
			PhysicsServer2D.BodySetShape(mover, 0, rectangle);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(60, 0)));
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(-60, 0));
			await Frames(90);
			Require(PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin.X > 44.5f, "Polygon-circle contact ordering reversed the platform's solid side");
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(-20, 0)));
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(60, 0));
			await Frames(90);
			Require(PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin.X > 60, $"Polygon-circle contact ordering blocked the pass-through side: transform={PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform)}, velocity={PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.LinearVelocity)}");
			var afterPass = PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D();
			Require(Mathf.Abs(afterPass.Origin.Y) < 0.01f && Mathf.Abs(afterPass.Rotation) < 0.01f, "Pass-through overlap applied a deflection or torque");
			PhysicsServer2D.BodySetState(mover, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(-60, 0));
			await Frames(90);
			Require(PhysicsServer2D.BodyGetState(mover, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin.X > 44.5f, "One-way rejection persisted after separation and blocked re-entry from the solid side");
		}
		finally { PhysicsServer2D.FreeRid(mover); PhysicsServer2D.FreeRid(floor); PhysicsServer2D.FreeRid(circle); PhysicsServer2D.FreeRid(rectangle); PhysicsServer2D.FreeRid(space); }
	}

	private async Task Box3DWorldBoundary()
	{
		using var boundary = new WorldBoundaryShape3D { Plane = new Plane(Vector3.Up, 0) };
		using var sphere = new SphereShape3D { Radius = 1 };
		using var box = new BoxShape3D { Size = new Vector3(4, 2, 4) };
		var space = Space(); var floor = Body(space, boundary.GetRid());
		var state = PhysicsServer3D.SpaceGetDirectState(space);
		using var query = new PhysicsShapeQueryParameters3D { Shape = sphere, Margin = 0 };
		using var point = new PhysicsPointQueryParameters3D();
		foreach (float x in new[] { 0f, -20000f, 20000f })
		{
			point.Position = new Vector3(x, -20000, x);
			Require(state.IntersectPoint(point).Count == 1, "3D infinite boundary lost a distant interior point");
			point.Position = new Vector3(x, 1, x);
			Require(state.IntersectPoint(point).Count == 0, "3D boundary included its exterior");
			using var ray = PhysicsRayQueryParameters3D.Create(new Vector3(x, 10, x), new Vector3(x, -10, x));
			var hit = state.IntersectRay(ray);
			Require(hit.Count > 0 && Mathf.Abs(hit["position"].AsVector3().Y) < 0.01f && hit["normal"].AsVector3().Dot(Vector3.Up) > 0.99f, "3D boundary ray missed its infinite plane");
			ray.From = new Vector3(x, -10, x); ray.To = new Vector3(x, 10, x);
			Require(state.IntersectRay(ray).Count == 0, "3D boundary retained an inside ray without permission");
			ray.HitFromInside = true; hit = state.IntersectRay(ray);
			Require(hit.Count > 0 && hit["position"].AsVector3() == ray.From && hit["normal"].AsVector3() == Vector3.Zero, "3D boundary inside ray lost origin or zero normal");
			query.Transform = new Transform3D(Basis.Identity, new Vector3(x, 0.5f, x));
			Require(state.IntersectShape(query).Count == 1, "3D boundary overlap lost distant sphere");
			var contacts = state.CollideShape(query);
			Require(contacts.Count == 2 && Mathf.Abs(contacts[0].Y + 0.5f) < 0.01f && Mathf.Abs(contacts[1].Y) < 0.01f, "3D boundary contact witnesses are not on the sphere and plane");
			var rest = state.GetRestInfo(query);
			Require(rest.Count > 0 && Mathf.Abs(rest["point"].AsVector3().Y) < 0.01f && rest["normal"].AsVector3().Dot(Vector3.Up) > 0.99f, "3D boundary rest witness is incorrect");
			query.Transform = new Transform3D(Basis.Identity, new Vector3(x, 10, x)); query.Motion = Vector3.Down * 20;
			var fractions = state.CastMotion(query);
			Require(fractions.Length == 2 && Mathf.Abs(fractions[1] - 0.45f) < 0.01f, "3D boundary cast fraction is incorrect");
			query.Transform = new Transform3D(Basis.Identity, new Vector3(x, -10, x));
			Require(state.CastMotion(query)[0] == 1, "3D boundary cast retained initial overlap");
			query.Motion = Vector3.Zero;
		}
		query.Shape = box; query.Transform = new Transform3D(Basis.Identity, new Vector3(20000, 0.5f, -20000));
		var faceContacts = state.CollideShape(query);
		Require(faceContacts.Count == 8, "3D boundary did not preserve a four-point box contact patch");
		foreach (var contact in faceContacts) Require(contact.IsFinite(), "3D boundary produced a nonfinite contact");
		using var capsule = new CapsuleShape3D { Radius = 0.5f, Height = 3 };
		using var cylinder = new CylinderShape3D { Radius = 1, Height = 2 };
		using var hull = new ConvexPolygonShape3D();
		var vertices = new Vector3[128];
		for (int i = 0; i < 64; ++i) {
			float angle = Mathf.Tau * i / 64;
			vertices[2 * i] = new Vector3(2 * Mathf.Cos(angle), -1, 2 * Mathf.Sin(angle));
			vertices[2 * i + 1] = new Vector3(2 * Mathf.Cos(angle), 1, 2 * Mathf.Sin(angle));
		}
		hull.Points = vertices;
		foreach (var finite in new Shape3D[] { capsule, cylinder, hull }) {
			query.Shape = finite;
			Require(state.IntersectShape(query).Count == 1 && state.CollideShape(query).Count >= 2, "3D boundary lost a capsule, cylinder, or full convex hull");
			query.Transform = new Transform3D(Basis.Identity, new Vector3(20000, 10, -20000)); query.Motion = Vector3.Down * 20;
			float expected = finite == capsule ? 0.425f : 0.45f;
			Require(Mathf.Abs(state.CastMotion(query)[1] - expected) < 0.01f, "3D boundary cast lost finite-shape support");
			query.Transform = new Transform3D(Basis.Identity, new Vector3(20000, 0.5f, -20000)); query.Motion = Vector3.Zero;
		}
		query.Shape = box;
		PhysicsServer3D.BodySetShapeDisabled(floor, 0, true);
		Require(state.IntersectShape(query).Count == 0, "Disabled 3D boundary retained queries");
		PhysicsServer3D.BodySetShapeDisabled(floor, 0, false);
		query.Exclude = new Godot.Collections.Array<Rid> { floor };
		Require(state.IntersectShape(query).Count == 0, "3D boundary ignored exclusion");
		query.Exclude = new Godot.Collections.Array<Rid>(); PhysicsServer3D.BodySetCollisionLayer(floor, 2); query.CollisionMask = 1;
		Require(state.IntersectShape(query).Count == 0, "3D boundary ignored layer filtering");
		PhysicsServer3D.BodySetCollisionLayer(floor, 1); query.CollisionMask = uint.MaxValue;
		boundary.Plane = new Plane(Vector3.Up, 2);
		var shapeTransform = new Transform3D(new Basis(new Vector3(-2, 0, 0), new Vector3(0.6f, 0.5f, 0), new Vector3(0, 0.2f, 3)), new Vector3(7, 3, -4));
		var bodyTransform = new Transform3D(new Basis(Vector3.Forward, 0.4f) * new Basis(new Vector3(1.2f, 0, 0), new Vector3(0.3f, 2, 0), new Vector3(0, 0.2f, -1.5f)), new Vector3(20, -10, 30));
		PhysicsServer3D.BodySetShapeTransform(floor, 0, shapeTransform);
		PhysicsServer3D.BodySetState(floor, PhysicsServer3D.BodyState.Transform, bodyTransform);
		var combined = bodyTransform * shapeTransform;
		var normal = (combined.Basis.Inverse().Transposed() * Vector3.Up).Normalized();
		var onPlane = combined * (Vector3.Up * 2);
		point.Position = onPlane - normal * 100;
		Require(state.IntersectPoint(point).Count == 1, "Transformed 3D boundary lost its interior");
		point.Position = onPlane + normal * 100;
		Require(state.IntersectPoint(point).Count == 0, "Transformed 3D boundary included its exterior");
		query.Shape = sphere; query.Transform = new Transform3D(Basis.Identity, onPlane + normal * 0.5f);
		var affineRest = state.GetRestInfo(query);
		Require(affineRest.Count > 0 && affineRest["normal"].AsVector3().Dot(normal) > 0.99f && Mathf.Abs(normal.Dot(affineRest["point"].AsVector3() - onPlane)) < 0.01f, "Boundary contact and query transforms disagree");
		boundary.Plane = new Plane(Vector3.Up, 0);
		PhysicsServer3D.BodySetShapeTransform(floor, 0, Transform3D.Identity);
		PhysicsServer3D.BodySetState(floor, PhysicsServer3D.BodyState.Transform, Transform3D.Identity);
		var body = Body(space, sphere.GetRid(), new Vector3(20000, 10, -20000));
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Kinematic);
		using var motion = new PhysicsTestMotionParameters3D { From = new Transform3D(Basis.Identity, new Vector3(20000, 10, -20000)), Motion = Vector3.Down * 20, Margin = 0.01f, RecoveryAsCollision = true };
		using var result = new PhysicsTestMotionResult3D();
		Require(PhysicsServer3D.BodyTestMotion(body, motion, result) && result.GetColliderRid() == floor && result.GetCollisionNormal().Dot(Vector3.Up) > 0.99f, "3D character motion missed boundary");
		motion.From = new Transform3D(Basis.Identity, new Vector3(20000, -5, -20000)); motion.Motion = Vector3.Zero;
		Require(PhysicsServer3D.BodyTestMotion(body, motion, result) && result.GetTravel().Y > 5, "3D character did not recover from deep boundary penetration");
		using var separation = new SeparationRayShape3D { Length = 5 };
		query.Shape = separation; query.Transform = new Transform3D(new Basis(Vector3.Right, Mathf.Pi / 2), Vector3.Up * 2);
		Require(state.IntersectShape(query).Count == 0 && state.CollideShape(query).Count == 0 && state.GetRestInfo(query).Count == 0, "3D static boundary queries ignored the separation-ray exclusion");
		PhysicsServer3D.BodySetShape(body, 0, separation.GetRid());
		motion.From = query.Transform;
		Require(!PhysicsServer3D.BodyTestMotion(body, motion, result), "3D separation-ray recovery incorrectly collided with boundary");
		PhysicsServer3D.BodySetShape(body, 0, sphere.GetRid());
		// A boundary can also be the query input; preserve the reversed witnesses.
		PhysicsServer3D.BodySetShape(floor, 0, sphere.GetRid());
		PhysicsServer3D.BodySetState(floor, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, Vector3.Up * 0.5f));
		query.Shape = boundary; query.Transform = Transform3D.Identity; query.Margin = 0;
		Require(state.IntersectShape(query).Count == 1, "Source boundary failed to query a finite shape");
		var reverseContacts = state.CollideShape(query);
		Require(reverseContacts.Count == 2 && Mathf.Abs(reverseContacts[0].Y) < 0.01f && Mathf.Abs(reverseContacts[1].Y + 0.5f) < 0.01f, "Source boundary swapped its witnesses incorrectly");
		var reverseRest = state.GetRestInfo(query);
		Require(reverseRest.Count > 0 && reverseRest["normal"].AsVector3().Dot(Vector3.Down) > 0.99f, "Source boundary returned an inverted rest normal");
		PhysicsServer3D.BodySetState(floor, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, Vector3.Up * 10));
		query.Margin = 100;
		Require(state.IntersectShape(query).Count == 0, "Source boundary incorrectly applied its own margin");
		query.Margin = 0; query.Motion = Vector3.Up * 20;
		Require(Mathf.Abs(state.CastMotion(query)[1] - 0.45f) < 0.01f, "Moving source boundary lost its finite target");
		query.Motion = Vector3.Zero;
		PhysicsServer3D.BodySetShape(floor, 0, boundary.GetRid());
		PhysicsServer3D.BodySetState(floor, PhysicsServer3D.BodyState.Transform, Transform3D.Identity);
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		PhysicsServer3D.SpaceSetActive(space, true);
		await Frames(120);
		var pose = PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D();
		Require(Mathf.Abs(pose.Origin.Y - 1) < 0.05f && PhysicsServer3D.BodyGetDirectState(body).LinearVelocity.Length() < 0.1f, $"3D sphere did not settle on distant boundary: {pose.Origin}");
		PhysicsServer3D.SpaceSetActive(space, false);
		PhysicsServer3D.BodySetEnableContinuousCollisionDetection(body, true);
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(20000, 5, -20000)));
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.LinearVelocity, Vector3.Down * 1000);
		PhysicsServer3D.SpaceSetActive(space, true);
		await Frames(8);
		pose = PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D();
		Require(pose.Origin.Y > 0.9f, "3D CCD sphere tunneled through boundary");
		PhysicsServer3D.SpaceSetActive(space, false);
		// Global half-space sensors must contribute area gravity far from the origin.
		PhysicsServer3D.BodySetMode(floor, PhysicsServer3D.BodyMode.Static);
		PhysicsServer3D.BodySetShapeDisabled(floor, 0, true);
		var area = Own(PhysicsServer3D.AreaCreate());
		PhysicsServer3D.AreaAddShape(area, boundary.GetRid()); PhysicsServer3D.AreaSetSpace(area, space);
		PhysicsServer3D.AreaSetParam(area, PhysicsServer3D.AreaParameter.GravityOverrideMode, (int)PhysicsServer3D.AreaSpaceOverrideMode.Replace);
		PhysicsServer3D.AreaSetParam(area, PhysicsServer3D.AreaParameter.Gravity, 20f);
		PhysicsServer3D.AreaSetParam(area, PhysicsServer3D.AreaParameter.GravityVector, Vector3.Right);
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(20000, -100, -20000)));
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.LinearVelocity, Vector3.Zero);
		PhysicsServer3D.SpaceSetActive(space, true); await Frames(12);
		Require(PhysicsServer3D.BodyGetDirectState(body).LinearVelocity.X > 1, "Distant 3D boundary area did not apply gravity");
		PhysicsServer3D.SpaceSetActive(space, false);
		PhysicsServer3D.AreaSetShapeDisabled(area, 0, true);
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.LinearVelocity, Vector3.Zero);
		PhysicsServer3D.SpaceSetActive(space, true); await Frames(12);
		Require(Mathf.Abs(PhysicsServer3D.BodyGetDirectState(body).LinearVelocity.X) < 0.1f, "Disabled 3D boundary area retained gravity");
		PhysicsServer3D.SpaceSetActive(space, false);
	}

	private async Task Box2DWorldBoundary()
	{
		using var boundary = new WorldBoundaryShape2D { Normal = Vector2.Up, Distance = 0 };
		Require(boundary.GetRid().IsValid, "World boundary creation returned an invalid RID");
		Require(PhysicsServer2D.ShapeGetType(boundary.GetRid()) == PhysicsServer2D.ShapeType.WorldBoundary, "Boundary lost its shape type");
		var space = PhysicsServer2D.SpaceCreate(); var floor = PhysicsServer2D.BodyCreate(); var body = PhysicsServer2D.BodyCreate();
		using var circle = new CircleShape2D { Radius = 1 };
		using var rectangle = new RectangleShape2D { Size = new Vector2(4, 2) };
		using var hull = new ConvexPolygonShape2D();
		using var query = new PhysicsShapeQueryParameters2D { Shape = circle, Margin = 0 };
		using var point = new PhysicsPointQueryParameters2D();
		try
		{
			PhysicsServer2D.BodySetMode(floor, PhysicsServer2D.BodyMode.Static);
			PhysicsServer2D.BodyAddShape(floor, boundary.GetRid()); PhysicsServer2D.BodySetSpace(floor, space);
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			foreach (float x in new[] { 0f, -2000000f, 2000000f })
			{
				point.Position = new Vector2(x, 2000000);
				Require(state.IntersectPoint(point).Count == 1, "Infinite boundary lost distant interior point");
				point.Position = new Vector2(x, -1);
				Require(state.IntersectPoint(point).Count == 0, "Boundary included its exterior");
				using var ray = PhysicsRayQueryParameters2D.Create(new Vector2(x, -10), new Vector2(x, 10));
				var hit = state.IntersectRay(ray);
				Require(hit.Count > 0 && Mathf.Abs(hit["position"].AsVector2().Y) < 0.01f && hit["normal"].AsVector2().Dot(Vector2.Up) > 0.99f, "Infinite boundary ray lost its plane or normal");
				ray.From = new Vector2(x, 10); ray.To = new Vector2(x, -10);
				Require(state.IntersectRay(ray).Count == 0, "Boundary reported an inside ray without permission");
				ray.HitFromInside = true; hit = state.IntersectRay(ray);
				Require(hit.Count > 0 && hit["position"].AsVector2() == ray.From && hit["normal"].AsVector2() == Vector2.Zero, "Boundary inside ray lost origin or zero normal");
				query.Transform = new Transform2D(0, new Vector2(x, -0.5f));
				Require(state.IntersectShape(query).Count == 1, "Boundary overlap lost distant circle");
				var contacts = state.CollideShape(query);
				Require(contacts.Count == 2 && Mathf.Abs(contacts[0].DistanceTo(contacts[1]) - 0.5f) < 0.02f, "Boundary overlap contact depth is incorrect");
				var rest = state.GetRestInfo(query);
				Require(rest.Count > 0 && Mathf.Abs(rest["point"].AsVector2().Y) < 0.01f && rest["normal"].AsVector2().Dot(Vector2.Up) > 0.99f, "Boundary rest witness is not on plane");
				query.Transform = new Transform2D(0, new Vector2(x, -10)); query.Motion = new Vector2(0, 20);
				var fractions = state.CastMotion(query);
				Require(fractions.Length == 2 && Mathf.Abs(fractions[1] - 0.45f) < 0.01f, $"Boundary cast fraction is incorrect: {string.Join(",", fractions)}");
				query.Transform = new Transform2D(0, new Vector2(x, 10));
				Require(state.CastMotion(query)[0] == 1, "Boundary cast retained an initial overlap");
				query.Motion = Vector2.Zero;
			}
			var round = new Vector2[128];
			for (int i = 0; i < round.Length; ++i) round[i] = Vector2.FromAngle(Mathf.Tau * i / round.Length) * 10;
			hull.Points = round; query.Shape = hull; query.Transform = new Transform2D(0, new Vector2(0, -9));
			Require(state.IntersectShape(query).Count == 1, "Boundary query lost full convex hull or returned fan duplicates");
			Require(hull.Collide(query.Transform, boundary, Transform2D.Identity), "Boundary shape pair lost full convex hull");
			query.Transform = new Transform2D(0, new Vector2(0, -30)); query.Motion = Vector2.Down * 40;
			Require(Mathf.Abs(state.CastMotion(query)[1] - 0.5f) < 0.01f, "Full convex hull cast lost boundary");
			query.Shape = circle; query.Motion = Vector2.Zero;
			var near = new Transform2D(0, new Vector2(0, -0.5f));
			var ab = boundary.CollideAndGetContacts(Transform2D.Identity, rectangle, near);
			var ba = rectangle.CollideAndGetContacts(near, boundary, Transform2D.Identity);
			Require(ab.Length == 4 && ba.Length == 4 && ab[0].DistanceTo(ba[1]) < 0.001f && ab[1].DistanceTo(ba[0]) < 0.001f, "Boundary pair order changed its two support witnesses");
			Require(!boundary.CollideWithMotion(Transform2D.Identity, Vector2.Up * 100, circle, new Transform2D(0, Vector2.Up * 10), Vector2.Zero), "Boundary query incorrectly used its own motion");
			Require(circle.CollideWithMotion(new Transform2D(0, Vector2.Up * 10), Vector2.Down * 20, boundary, Transform2D.Identity, Vector2.Zero), "Boundary pair ignored finite endpoint motion");
			Require(!circle.CollideWithMotion(new Transform2D(0, Vector2.Down * 10), Vector2.Up * 20, boundary, Transform2D.Identity, Vector2.Zero), "Boundary pair used swept volume instead of the finite endpoint");
			using var separation = new SeparationRayShape2D { Length = 5 };
			Require(separation.Collide(new Transform2D(0, Vector2.Up * 2), boundary, Transform2D.Identity), "Boundary did not take precedence over separation-ray solver");
			Require(separation.Collide(new Transform2D(0, Vector2.Down * 2), boundary, Transform2D.Identity), "Boundary lost a fully contained separation ray");
			query.Shape = separation; query.Transform = new Transform2D(0, Vector2.Down * 2);
			Require(state.IntersectShape(query).Count == 1 && state.GetRestInfo(query)["normal"].AsVector2().Dot(Vector2.Up) > 0.99f, "Space boundary lost a fully contained separation ray");
			query.Transform = new Transform2D(0, Vector2.Up * 10); query.Motion = Vector2.Down * 10;
			Require(Mathf.Abs(state.CastMotion(query)[1] - 0.5f) < 0.01f, "Separation-ray boundary cast lost support endpoint");
			query.Transform = new Transform2D(0, Vector2.Down * 2); query.Motion = Vector2.Up * 20;
			Require(state.IntersectShape(query).Count == 0, "Separation-ray boundary overlap ignored finite endpoint motion");
			query.Shape = circle; query.Transform = near; query.Motion = Vector2.Zero;
			PhysicsServer2D.BodySetShapeDisabled(floor, 0, true);
			Require(state.IntersectShape(query).Count == 0, "Disabled boundary retained contacts");
			PhysicsServer2D.BodySetShapeDisabled(floor, 0, false);
			query.Exclude = new Godot.Collections.Array<Rid> { floor };
			Require(state.IntersectShape(query).Count == 0, "Boundary ignored query exclusion"); query.Exclude = new Godot.Collections.Array<Rid>();
			PhysicsServer2D.BodySetCollisionLayer(floor, 2);
			query.CollisionMask = 1;
			Require(state.IntersectShape(query).Count == 0, "Boundary ignored layer filter");
			query.CollisionMask = uint.MaxValue; PhysicsServer2D.BodySetCollisionLayer(floor, 1);
			Require(state.IntersectShape(query).Count == 1, "Boundary did not return after restoring query filters");
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(Mathf.Pi / 2, new Vector2(10, 0)));
			point.Position = new Vector2(9, 100000);
			Require(state.IntersectPoint(point).Count == 1, "Transformed boundary lost its normal or offset");
			point.Position = new Vector2(11, 0);
			Require(state.IntersectPoint(point).Count == 0, "Transformed boundary included its exterior");
			boundary.Normal = Vector2.Right; boundary.Distance = 2;
			Require(boundary.Normal == Vector2.Right && boundary.Distance == 2, "Boundary resource did not retain live normal/distance data");
			var shapeTransform = new Transform2D(new Vector2(-2, 0), new Vector2(0.3f, 0.5f), new Vector2(7, 3));
			var bodyTransform = new Transform2D(0.4f, new Vector2(20, -10));
			PhysicsServer2D.BodySetShapeTransform(floor, 0, shapeTransform);
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, bodyTransform);
			var combined = bodyTransform * shapeTransform;
			var normal = combined.BasisXform(boundary.Normal).Normalized();
			var onPlane = combined * (boundary.Normal * boundary.Distance);
			point.Position = onPlane - normal * 100;
			Require(state.IntersectPoint(point).Count == 1, "Mirrored/skewed boundary lost its interior after a live data update");
			point.Position = onPlane + normal * 100;
			Require(state.IntersectPoint(point).Count == 0, "Mirrored/skewed boundary included its exterior");
			query.Transform = new Transform2D(0, onPlane + normal * 0.5f);
			Require(state.IntersectShape(query).Count == 1 && boundary.Collide(combined, circle, query.Transform), "Boundary affine transform differs across shape and space queries");
			boundary.Normal = Vector2.Up; boundary.Distance = 0;
			PhysicsServer2D.BodySetShapeTransform(floor, 0, Transform2D.Identity);
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, near);
			PhysicsServer2D.BodySetShape(floor, 0, circle.GetRid());
			query.Shape = boundary; query.Transform = Transform2D.Identity;
			Require(state.IntersectShape(query).Count == 1, "Source boundary failed to query finite target");
			query.Motion = Vector2.Up * 100;
			Require(state.CastMotion(query)[0] == 1, "Source boundary cast incorrectly used boundary motion");
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(0, Vector2.Up * 10)); query.Margin = 100;
			Require(state.IntersectShape(query).Count == 0, "Source boundary incorrectly applied its own query margin");
			query.Shape = circle; query.Margin = 0; query.Motion = Vector2.Zero;
			PhysicsServer2D.BodySetShape(floor, 0, boundary.GetRid());
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(50, 30)));
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Kinematic);
			PhysicsServer2D.BodyAddShape(body, circle.GetRid()); PhysicsServer2D.BodySetSpace(body, space);
			using var motion = new PhysicsTestMotionParameters2D { From = new Transform2D(0, new Vector2(0, 20)), Motion = new Vector2(0, 20), Margin = 0.01f, RecoveryAsCollision = true };
			using var result = new PhysicsTestMotionResult2D();
			Require(PhysicsServer2D.BodyTestMotion(body, motion, result) && result.GetColliderRid() == floor && result.GetCollisionNormal().Dot(Vector2.Up) > 0.99f, "Character motion missed boundary");
			motion.From = new Transform2D(0, new Vector2(0, 30)); motion.Motion = Vector2.Zero;
			Require(PhysicsServer2D.BodyTestMotion(body, motion, result) && result.GetTravel().Y < -0.5f, "Character did not recover from boundary");
			PhysicsServer2D.BodySetShape(body, 0, separation.GetRid());
			motion.From = new Transform2D(0, new Vector2(0, 32)); motion.Motion = Vector2.Zero;
			Require(PhysicsServer2D.BodyTestMotion(body, motion, result) && result.GetTravel().Y < -6, "Character lost fully contained separation-ray recovery against boundary");
			PhysicsServer2D.BodySetShape(body, 0, circle.GetRid());
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Rigid);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.Gravity, 980f);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.GravityVector, Vector2.Down);
			PhysicsServer2D.SpaceSetActive(space, true);
			await Frames(90);
			var position = PhysicsServer2D.BodyGetState(body, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin;
			Require(Mathf.Abs(position.X) < 0.1f && position.Y > 28 && position.Y < 30 && PhysicsServer2D.BodyGetDirectState(body).LinearVelocity.Length() < 1, $"Circle failed to settle on boundary: {position}");
			PhysicsServer2D.BodyAttachObjectInstanceId(floor, GetInstanceId());
			Require(Box2D.BodyTryGetIgnoreSpeculativeContacts(body, out var ignore) && ignore, "Box2D must ignore speculative contacts by default");
			Require(Box2D.BodyTrySetIgnoreSpeculativeContacts(body, false) && Box2D.BodyTryGetIgnoreSpeculativeContacts(body, out ignore) && !ignore,
				"Box2D did not retain the per-body speculative contact filter");
			Require(!Box2D.BodyTrySetIgnoreSpeculativeContacts(space, false) && !Box2D.BodyTryGetIgnoreSpeculativeContacts(space, out _),
				"Speculative contact filtering accepted a space RID as a body");
			PhysicsServer2D.BodySetMaxContactsReported(body, 1);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(12, 0));
			var bodyContacts = PhysicsServer2D.BodyGetDirectState(body);
			Require(bodyContacts.GetContactCount() == 1 && bodyContacts.GetContactCollider(0) == floor && bodyContacts.GetContactColliderObject(0) == this,
				"Direct contact lookup lost its collider object");
			Require(bodyContacts.GetContactLocalNormal(0).Dot(Vector2.Up) > 0.99f, "Contact normal points into the floor");
			Require(bodyContacts.GetContactColliderPosition(0).DistanceTo(new Vector2(0, 30)) < 1, "Contact reported the floor origin instead of its contact point");
			Require(Mathf.Abs(bodyContacts.GetContactLocalVelocityAtPosition(0).X - 12) < 0.1f && bodyContacts.GetContactColliderVelocityAtPosition(0).Length() < 0.1f,
				"Direct contacts mixed up local and collider velocity");
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Zero);
			PhysicsServer2D.BodySetMaxContactsReported(body, 0);
			Require(bodyContacts.GetContactCount() == 0, "Disabling contact reporting retained cached points");
			Require(Box2D.BodyTrySetIgnoreSpeculativeContacts(body, true), "Could not restore the speculative contact filter");
			// Sleeping must not conceal unstable warm-start impulses on the full hull.
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.CanSleep, false);
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static);
			var vertices = new Vector2[67];
			for (int i = 0; i <= 64; ++i) vertices[i] = Vector2.FromAngle(Mathf.Pi + Mathf.Pi * i / 64) * 10;
			vertices[65] = new Vector2(10, 10); vertices[66] = new Vector2(-10, 10); hull.Points = vertices;
			PhysicsServer2D.BodySetShape(body, 0, hull.GetRid());
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, Transform2D.Identity);
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Rigid);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Zero);
			await Frames(90);
			position = PhysicsServer2D.BodyGetState(body, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin;
			var direct = PhysicsServer2D.BodyGetDirectState(body);
			Require(Mathf.Abs(position.X) < 1 && position.Y > 19 && position.Y < 21 && direct.LinearVelocity.Length() < 1 && Mathf.Abs(direct.AngularVelocity) < 0.1f, $"Large hull failed to settle on boundary: {position}; velocity={direct.LinearVelocity}");
			PhysicsServer2D.SpaceSetActive(space, false);
			PhysicsServer2D.BodySetShape(body, 0, circle.GetRid());
			PhysicsServer2D.BodySetContinuousCollisionDetectionMode(body, PhysicsServer2D.CcdMode.CastShape);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, -20)));
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Down * 6000);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Sleeping, false);
			PhysicsServer2D.SpaceSetActive(space, true); await Frames(10);
			position = PhysicsServer2D.BodyGetState(body, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin;
			Require(position.IsFinite() && position.Y > 28 && position.Y < 30, $"Continuous body tunneled through boundary: {position}");
			PhysicsServer2D.BodySetShapeDisabled(floor, 0, true);
			var area = PhysicsServer2D.AreaCreate();
			try
			{
				PhysicsServer2D.AreaAddShape(area, boundary.GetRid());
				PhysicsServer2D.AreaSetParam(area, PhysicsServer2D.AreaParameter.GravityOverrideMode, (int)PhysicsServer2D.AreaSpaceOverrideMode.Replace);
				PhysicsServer2D.AreaSetParam(area, PhysicsServer2D.AreaParameter.Gravity, 120f);
				PhysicsServer2D.AreaSetParam(area, PhysicsServer2D.AreaParameter.GravityVector, Vector2.Down);
				PhysicsServer2D.AreaSetSpace(area, space);
				PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Zero);
				PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(2000000, 100)));
				await Frames(5);
				Require(Mathf.Abs(direct.TotalGravity.Y - 120) < 0.1f, "Boundary sensor did not apply area gravity to distant interior body");
				PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(2000000, -100)));
				PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Zero);
				await Frames(5);
				Require(Mathf.Abs(direct.TotalGravity.Y - 980) < 0.1f, "Boundary sensor did not restore world gravity after exit");
			}
			finally { PhysicsServer2D.FreeRid(area); }

		}
		finally { PhysicsServer2D.FreeRid(body); PhysicsServer2D.FreeRid(floor); PhysicsServer2D.FreeRid(space); }
	}

	private async Task Box2DLargeConvex()
	{
		var space = PhysicsServer2D.SpaceCreate(); var body = PhysicsServer2D.BodyCreate(); var floor = PhysicsServer2D.BodyCreate();
		using var polygon = new ConvexPolygonShape2D();
		using var circle = new CircleShape2D { Radius = 1 };
		using var ground = new RectangleShape2D { Size = new Vector2(100, 10) };
		using var query = new PhysicsShapeQueryParameters2D { Shape = circle, Margin = 0 };
		using var point = new PhysicsPointQueryParameters2D();
		try
		{
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static);
			PhysicsServer2D.BodySetSpace(body, space);
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			foreach (int count in new[] { 9, 12, 33, 128 })
			{
				var vertices = new Vector2[count];
				for (int i = 0; i < count; ++i) vertices[i] = Vector2.FromAngle(Mathf.Tau * i / count) * 10;
				polygon.Points = vertices;
				if (PhysicsServer2D.BodyGetShapeCount(body) == 0) PhysicsServer2D.BodyAddShape(body, polygon.GetRid());
				Require(polygon.Collide(Transform2D.Identity, circle, Transform2D.Identity), $"{count}-vertex shape-pair query missed containment");
				Require(state.IntersectShape(query).Count == 1 && state.IntersectPoint(point).Count == 1, $"{count}-vertex fixtures lost containment or exposed duplicate engine shapes");
				float containmentDepth = 10 * Mathf.Cos(Mathf.Pi / count) + 1;
				var pair = polygon.CollideAndGetContacts(Transform2D.Identity, circle, Transform2D.Identity);
				Require(pair.Length == 2 && Mathf.Abs(pair[0].DistanceTo(pair[1]) - containmentDepth) < 0.02f, $"{count}-vertex shape-pair contacts came from internal partition edges");
				var surface = state.CollideShape(query);
				Require(surface.Count == 2 && Mathf.Abs(surface[0].DistanceTo(surface[1]) - containmentDepth) < 0.02f, $"{count}-vertex space contacts came from internal partition edges");
				Require(state.GetRestInfo(query)["point"].AsVector2().Length() > 9, $"{count}-vertex rest point lies inside the hull");
				PhysicsServer2D.BodySetShape(body, 0, circle.GetRid());
				query.Shape = polygon; query.Margin = 0.25f;
				var reverseSurface = state.CollideShape(query);
				Require(reverseSurface.Count == 2 && Mathf.Abs(reverseSurface[0].DistanceTo(reverseSurface[1]) - containmentDepth - 0.25f) < 0.02f, $"{count}-vertex query hull or margin used internal edges");
				PhysicsServer2D.BodySetShape(body, 0, polygon.GetRid());
				query.Shape = circle; query.Margin = 0;
				var movedHull = new Transform2D(0.7f, new Vector2(24, -17));
				PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, movedHull);
				query.Transform = new Transform2D(0, movedHull.Origin);
				var movedSurface = state.CollideShape(query);
				Require(movedSurface.Count == 2 && Mathf.Abs(movedSurface[0].DistanceTo(movedSurface[1]) - containmentDepth) < 0.02f, $"{count}-vertex body transform changed contact depth");
				Require(state.GetRestInfo(query)["point"].AsVector2().DistanceTo(movedHull.Origin) > 9, $"{count}-vertex transformed rest point is not on the hull boundary");
				PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, Transform2D.Identity);
				query.Shape = polygon; query.Transform = new Transform2D(0, new Vector2(-30, 0)); query.Motion = new Vector2(60, 0);
				var fractions = state.CastMotion(query);
				Require(fractions.Length == 2 && fractions[0] > 0 && fractions[1] < 0.3f, $"{count}-vertex convex cast missed its target");
				query.Shape = circle; query.Transform = new Transform2D(0, new Vector2(2, 1)); query.Motion = new Vector2(60, 0);
				Require(state.CastMotion(query)[0] == 1, $"{count}-vertex cast hit internal pieces of an initially overlapping hull");
				PhysicsServer2D.BodyAddShape(body, circle.GetRid(), new Transform2D(0, new Vector2(32, 1)));
				fractions = state.CastMotion(query);
				Require(Mathf.Abs(fractions[1] - 28f / 60) < 0.01f, $"{count}-vertex cast did not ignore only the initial engine shape while retaining a later compound shape");
				query.Shape = polygon; query.Transform = Transform2D.Identity;
				PhysicsServer2D.BodySetShapeTransform(body, 1, new Transform2D(0, new Vector2(30, 0)));
				fractions = state.CastMotion(query);
				Require(Mathf.Abs(fractions[1] - 19f / 60) < 0.01f, $"{count}-vertex query hull cast did not ignore its complete initial overlap");
				query.Margin = 0.5f;
				Require(Mathf.Abs(state.CastMotion(query)[1] - 18.5f / 60) < 0.01f, $"{count}-vertex query hull cast lost its margin after ignoring initial overlap");
				query.Margin = 0;
				PhysicsServer2D.BodyRemoveShape(body, 1);
				query.Shape = circle; query.Transform = Transform2D.Identity; query.Motion = Vector2.Zero;
				using var ray = PhysicsRayQueryParameters2D.Create(new Vector2(20, 0), Vector2.Zero);
				var hit = state.IntersectRay(ray);
				Require(hit.Count > 0 && hit["position"].AsVector2().DistanceTo(new Vector2(10, 0)) < 0.02f, $"{count}-vertex hull lost its outer vertex");
				using var separation = new SeparationRayShape2D { Length = 30 };
				var inside = new Transform2D(0, new Vector2(2, 1));
				Require(!separation.Collide(inside, polygon, Transform2D.Identity), $"{count}-vertex separation ray hit an internal partition from inside");
				query.Shape = separation; query.Transform = inside;
				Require(state.IntersectShape(query).Count == 0 && state.CollideShape(query).Count == 0, $"{count}-vertex space separation ray hit an internal partition from inside");
				using var insideRay = PhysicsRayQueryParameters2D.Create(inside.Origin, inside.Origin + Vector2.Down * 30);
				Require(state.IntersectRay(insideRay).Count == 0, $"{count}-vertex ordinary ray hit an internal partition from inside");
				insideRay.HitFromInside = true;
				var insideHit = state.IntersectRay(insideRay);
				Require(insideHit.Count > 0 && insideHit["position"].AsVector2() == inside.Origin && insideHit["normal"].AsVector2() == Vector2.Zero, $"{count}-vertex inside-ray result lost origin or zero normal");
				var outside = new Transform2D(0, new Vector2(2, -20));
				var outerPair = separation.CollideAndGetContacts(outside, polygon, Transform2D.Identity);
				Require(outerPair.Length == 2 && outerPair[0].DistanceTo(new Vector2(2, 10)) < 0.02f && outerPair[1].Y < -9, $"{count}-vertex separation ray missed the outer entry surface");
				query.Transform = outside;
				var outerContacts = state.CollideShape(query);
				Require(outerContacts.Count == 2 && outerContacts[0].DistanceTo(outerPair[0]) < 0.02f && outerContacts[1].DistanceTo(outerPair[1]) < 0.02f, $"{count}-vertex space ray exposed duplicate pieces or a different entry surface");
				var rayBody = PhysicsServer2D.BodyCreate();
				try
				{
					PhysicsServer2D.BodySetMode(rayBody, PhysicsServer2D.BodyMode.Kinematic);
					PhysicsServer2D.BodyAddShape(rayBody, separation.GetRid()); PhysicsServer2D.BodySetSpace(rayBody, space);
					using var motion = new PhysicsTestMotionParameters2D { From = inside, Motion = Vector2.Down * 20, CollideSeparationRay = true, RecoveryAsCollision = true, Margin = 0.001f };
					using var motionResult = new PhysicsTestMotionResult2D();
					Require(!PhysicsServer2D.BodyTestMotion(rayBody, motion, motionResult), $"{count}-vertex character ray recovered against an internal partition");
					motion.From = outside;
					Require(PhysicsServer2D.BodyTestMotion(rayBody, motion, motionResult), $"{count}-vertex character ray missed an external hull contact");
					PhysicsServer2D.BodySetShape(rayBody, 0, circle.GetRid());
					motion.From = inside; motion.Motion = Vector2.Zero;
					Require(PhysicsServer2D.BodyTestMotion(rayBody, motion, motionResult), $"{count}-vertex contained character did not report recovery");
					var recoveredCenter = inside.Origin + motionResult.GetTravel();
					Require(recoveredCenter.Length() > 9.5f && recoveredCenter.Length() < 12 && motionResult.GetCollisionPoint().Length() > 9 && motionResult.GetCollisionDepth() < 0.6f, $"{count}-vertex character recovery used internal partitions: center={recoveredCenter}, point={motionResult.GetCollisionPoint()}, depth={motionResult.GetCollisionDepth()}");
					PhysicsServer2D.BodySetShape(body, 0, circle.GetRid());
					PhysicsServer2D.BodySetShape(rayBody, 0, polygon.GetRid());
					Require(PhysicsServer2D.BodyTestMotion(rayBody, motion, motionResult), $"{count}-vertex query hull did not report recovery");
					recoveredCenter = inside.Origin + motionResult.GetTravel();
					Require(recoveredCenter.Length() > 9.5f && recoveredCenter.Length() < 12 && motionResult.GetCollisionDepth() < 0.6f, $"{count}-vertex query hull recovery depended on its native partitions: center={recoveredCenter}, depth={motionResult.GetCollisionDepth()}");
					var localHull = new Transform2D(new Vector2(-1, 0), new Vector2(0, 1), new Vector2(1, -2));
					PhysicsServer2D.BodySetShapeTransform(rayBody, 0, localHull);
					motion.From = new Transform2D(0.7f, inside.Origin);
					Require(PhysicsServer2D.BodyTestMotion(rayBody, motion, motionResult), $"{count}-vertex transformed query hull did not report recovery");
					recoveredCenter = (motion.From * localHull).Origin + motionResult.GetTravel();
					Require(recoveredCenter.Length() > 9.5f && recoveredCenter.Length() < 12 && motionResult.GetCollisionDepth() < 0.6f, $"{count}-vertex recovery lost the source's rotated/mirrored local transform: center={recoveredCenter}");
					PhysicsServer2D.BodySetShape(body, 0, polygon.GetRid());
				}
				finally { PhysicsServer2D.FreeRid(rayBody); }
				query.Shape = circle; query.Transform = Transform2D.Identity;
			}
			var affine = new Transform2D(new Vector2(-2, 0), new Vector2(0, 0.5f), new Vector2(10, 0));
			PhysicsServer2D.BodySetShapeTransform(body, 0, affine);
			query.Transform = new Transform2D(0, new Vector2(25, 0)); point.Position = new Vector2(25, 0);
			Require(state.IntersectShape(query).Count == 1 && state.IntersectPoint(point).Count == 1 && polygon.Collide(affine, circle, query.Transform), "Large convex affine or mirrored geometry changed across query paths");
			PhysicsServer2D.BodySetShapeTransform(body, 0, Transform2D.Identity);
			query.Transform = Transform2D.Identity; point.Position = Vector2.Zero;
			PhysicsServer2D.BodySetShapeDisabled(body, 0, true);
			Require(state.IntersectShape(query).Count == 0, "Disabling a large convex shape left fixtures behind");
			PhysicsServer2D.BodySetShapeDisabled(body, 0, false);
			PhysicsServer2D.BodySetMode(floor, PhysicsServer2D.BodyMode.Static); PhysicsServer2D.BodyAddShape(floor, ground.GetRid()); PhysicsServer2D.BodySetSpace(floor, space);
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 40)));
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Rigid);
			// Start on a horizontal edge instead of balancing on a single vertex.
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, new Transform2D(Mathf.Pi / 128, Vector2.Zero));
			Require(Mathf.Abs(PhysicsServer2D.BodyGetDirectState(body).InverseInertia - 0.02f) < 0.002f, "Large convex inertia was not normalized to the body's mass");
			Require(PhysicsServer2D.BodyGetDirectState(body).CenterOfMassLocal.Length() < 0.001f, $"Partitioned convex shape shifted its center of mass: {PhysicsServer2D.BodyGetDirectState(body).CenterOfMassLocal}");
			PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.Mass, 2f);
			Require(Mathf.Abs(PhysicsServer2D.BodyGetDirectState(body).InverseInertia - 0.01f) < 0.001f, "Live mass changes did not rescale automatic inertia");
			PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.Inertia, 50f);
			Require(Mathf.Abs(PhysicsServer2D.BodyGetDirectState(body).InverseInertia - 0.02f) < 0.0001f, "Explicit inertia lost engine distance units");
			PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.Inertia, 0f);
			PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.Mass, 1f);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.Gravity, 980f);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.GravityVector, Vector2.Down);
			PhysicsServer2D.SpaceSetActive(space, true);
			await Frames(90);
			var position = PhysicsServer2D.BodyGetState(body, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin;
			var direct = PhysicsServer2D.BodyGetDirectState(body);
			// An almost-circular hull can roll after impact, including as one native
			// polygon. Require retained floor contact and dissipated impact energy.
			Require(position.IsFinite() && position.Y > 20 && position.Y < 27 && Mathf.Abs(position.X) < 40 && direct.LinearVelocity.Length() < 20 && Mathf.Abs(direct.AngularVelocity) < 2, $"Large convex impact lost contact or gained energy: {position}; velocity={direct.LinearVelocity}; angular={direct.AngularVelocity}");
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static);
			var flatHull = new Vector2[67];
			for (int i = 0; i <= 64; ++i) flatHull[i] = Vector2.FromAngle(Mathf.Pi + Mathf.Pi * i / 64) * 10;
			flatHull[65] = new Vector2(10, 10); flatHull[66] = new Vector2(-10, 10);
			polygon.Points = flatHull;
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, Transform2D.Identity);
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Rigid);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Zero);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.AngularVelocity, 0f);
			await Frames(90);
			position = PhysicsServer2D.BodyGetState(body, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin;
			Require(position.IsFinite() && Mathf.Abs(position.X) < 1 && position.Y > 24 && position.Y < 27 && direct.LinearVelocity.Length() < 1 && Mathf.Abs(direct.AngularVelocity) < 0.1f, $"Flat-base large convex hull did not settle: {position}; velocity={direct.LinearVelocity}");
			PhysicsServer2D.SpaceSetActive(space, false);
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, Transform2D.Identity);
			PhysicsServer2D.ShapeSetData(polygon.GetRid(), new float[] { -10, -10, 0, -1, 10, -10, 1, 0, 10, 10, 0, 1, -10, 10, -1, 0 });
			Require(state.IntersectShape(query).Count == 1 && state.IntersectPoint(point).Count == 1, "Packed-float convex data did not create a valid fixture");
		}
		finally { PhysicsServer2D.FreeRid(floor); PhysicsServer2D.FreeRid(body); PhysicsServer2D.FreeRid(space); }
	}

	private async Task Box2DConvexSimulation()
	{
		foreach (int count in new[] { 9, 33, 128 })
		{
			var space = PhysicsServer2D.SpaceCreate(); var fixedBody = PhysicsServer2D.BodyCreate(); var moving = PhysicsServer2D.BodyCreate();
			using var hull = new ConvexPolygonShape2D();
			using var circle = new CircleShape2D { Radius = 1 };
			using var smallHull = new ConvexPolygonShape2D();
			try
			{
				var vertices = new Vector2[count];
				for (int i = 0; i < count; ++i) vertices[i] = Vector2.FromAngle(Mathf.Tau * i / count) * 10;
				hull.Points = vertices;
				var smallVertices = new Vector2[count];
				for (int i = 0; i < count; ++i) smallVertices[i] = vertices[i] * 0.1f;
				smallHull.Points = smallVertices;
				PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.Gravity, 0f);
				PhysicsServer2D.BodySetMode(fixedBody, PhysicsServer2D.BodyMode.Static); PhysicsServer2D.BodySetSpace(fixedBody, space);
				PhysicsServer2D.BodySetMode(moving, PhysicsServer2D.BodyMode.Rigid); PhysicsServer2D.BodySetSpace(moving, space);
				PhysicsServer2D.BodySetParam(moving, PhysicsServer2D.BodyParameter.LinearDamp, 5f);
				PhysicsServer2D.BodyAddShape(fixedBody, hull.GetRid()); PhysicsServer2D.BodyAddShape(moving, circle.GetRid());
				for (int mode = 0; mode < 4; ++mode)
				{
					bool movingHull = mode % 2 != 0;
					Rid smallShape = mode < 2 ? circle.GetRid() : smallHull.GetRid();
					PhysicsServer2D.SpaceSetActive(space, false);
					PhysicsServer2D.BodySetParam(moving, PhysicsServer2D.BodyParameter.LinearDamp, 5f);
					PhysicsServer2D.BodySetShape(fixedBody, 0, movingHull ? smallShape : hull.GetRid());
					PhysicsServer2D.BodySetShape(moving, 0, movingHull ? hull.GetRid() : smallShape);
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(2, 1)));
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Zero);
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.AngularVelocity, 0f);
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.Sleeping, false);
					PhysicsServer2D.SpaceSetActive(space, true);
					await Frames(90);
					var position = PhysicsServer2D.BodyGetState(moving, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin;
					Require(position.IsFinite() && position.Length() > 9.5f && position.Length() < 25, $"{count}-vertex rigid-body containment did not resolve against the outer hull (mode={mode}): {position}");
					PhysicsServer2D.SpaceSetActive(space, false);
					PhysicsServer2D.BodySetParam(moving, PhysicsServer2D.BodyParameter.LinearDamp, 0f);
					PhysicsServer2D.BodySetContinuousCollisionDetectionMode(moving, PhysicsServer2D.CcdMode.CastShape);
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(-25, 0)));
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(3000, 0));
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.AngularVelocity, 0f);
					PhysicsServer2D.BodySetState(moving, PhysicsServer2D.BodyState.Sleeping, false);
					PhysicsServer2D.SpaceSetActive(space, true);
					await Frames(10);
					position = PhysicsServer2D.BodyGetState(moving, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin;
					Require(position.IsFinite() && position.X < -9 && position.X > -30, $"{count}-vertex continuous collision crossed the outer hull (mode={mode}): {position}");
				}
			}
			finally { PhysicsServer2D.FreeRid(moving); PhysicsServer2D.FreeRid(fixedBody); PhysicsServer2D.FreeRid(space); }
		}
	}

	private void Box2DOverlapQueries()
	{
		var space = PhysicsServer2D.SpaceCreate(); var body = PhysicsServer2D.BodyCreate(); var area = PhysicsServer2D.AreaCreate();
		using var rectangle = new RectangleShape2D { Size = new Vector2(10, 10) };
		using var circle = new CircleShape2D { Radius = 5 };
		using var segments = new ConcavePolygonShape2D { Segments = new[] { new Vector2(-1, -10), new Vector2(-1, 10), new Vector2(1, -10), new Vector2(1, 10) } };
		using var query = new PhysicsShapeQueryParameters2D { Shape = rectangle, Margin = 0 };
		try
		{
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static); PhysicsServer2D.BodyAddShape(body, rectangle.GetRid()); PhysicsServer2D.BodySetSpace(body, space);
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			Require(state.IntersectShape(query).Count == 1, "IntersectShape missed coincident polygons with zero motion");
			query.Shape = circle;
			Require(state.IntersectShape(query).Count == 1, "IntersectShape missed a circle contained in a polygon");
			PhysicsServer2D.BodySetShape(body, 0, circle.GetRid());
			Require(state.IntersectShape(query).Count == 1, "IntersectShape missed concentric circles");
			PhysicsServer2D.BodyAddShape(body, circle.GetRid(), new Transform2D(0, new Vector2(30, 0)));
			query.Transform = new Transform2D(0, new Vector2(-20, 0)); query.Motion = new Vector2(70, 0);
			var hits = state.IntersectShape(query);
			Require(hits.Count == 2 && hits[0]["shape"].AsInt32() != hits[1]["shape"].AsInt32(), "Swept overlap lost compound shape indices");
			Require(state.IntersectShape(query, 1).Count == 1, "IntersectShape did not honor its result cap");
			PhysicsServer2D.BodySetShapeDisabled(body, 1, true);
			Require(state.IntersectShape(query).Count == 1, "Swept overlap included a disabled shape");
			query.Exclude = new Godot.Collections.Array<Rid> { body };
			Require(state.IntersectShape(query).Count == 0, "Swept overlap ignored excluded RIDs");
			query.Exclude = new Godot.Collections.Array<Rid>(); query.Transform = Transform2D.Identity; query.Motion = Vector2.Zero;
			PhysicsServer2D.BodySetShape(body, 0, segments.GetRid());
			Require(state.IntersectShape(query).Count == 1, "Concave collider pieces were reported as duplicate engine shapes");
			PhysicsServer2D.BodySetCollisionLayer(body, 2); query.CollisionMask = 1;
			Require(state.IntersectShape(query).Count == 0, "Overlap query ignored collision layers");
			PhysicsServer2D.AreaAddShape(area, circle.GetRid()); PhysicsServer2D.AreaSetSpace(area, space);
			query.CollideWithBodies = false; query.CollideWithAreas = true;
			hits = state.IntersectShape(query);
			Require(hits.Count == 1 && hits[0]["rid"].AsRid() == area, "Overlap query failed its area-only filter");
			query.CollideWithAreas = false;
			Require(state.IntersectShape(query).Count == 0, "Overlap query ignored disabled body and area categories");
		}
		finally { PhysicsServer2D.FreeRid(area); PhysicsServer2D.FreeRid(body); PhysicsServer2D.FreeRid(space); }
	}

	private void Box2DContactWitnesses()
	{
		var space = PhysicsServer2D.SpaceCreate(); var body = PhysicsServer2D.BodyCreate(); var other = PhysicsServer2D.BodyCreate();
		using var circle = new CircleShape2D { Radius = 5 };
		using var query = new PhysicsShapeQueryParameters2D { Shape = circle, Transform = new Transform2D(0, new Vector2(8, 0)), Margin = 0 };
		try
		{
			foreach (var rid in new[] { body, other }) { PhysicsServer2D.BodySetMode(rid, PhysicsServer2D.BodyMode.Static); PhysicsServer2D.BodyAddShape(rid, circle.GetRid()); PhysicsServer2D.BodySetSpace(rid, space); }
			PhysicsServer2D.BodySetState(other, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(100, 0)));
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			var contacts = state.CollideShape(query);
			Require(contacts.Count == 2 && contacts[0].DistanceTo(new Vector2(3, 0)) < 0.001f && contacts[1].DistanceTo(new Vector2(5, 0)) < 0.001f, "2D contact query did not return actual penetrating surface witnesses");
			query.Transform = new Transform2D(0, new Vector2(12, 0)); query.Margin = 3;
			contacts = state.CollideShape(query);
			Require(contacts.Count == 2 && Mathf.Abs(contacts[0].DistanceTo(contacts[1]) - 1) < 0.001f, "Contact witnesses ignored query inflation");
			query.Margin = 0; query.Transform = new Transform2D(0, new Vector2(-20, 0)); query.Motion = new Vector2(40, 0);
			Require(state.CollideShape(query).Count > 0 && state.GetRestInfo(query).Count > 0, "Swept contact query missed a body between its endpoints");
			query.Motion = Vector2.Zero; query.Transform = new Transform2D(0, new Vector2(8, 0));
			PhysicsServer2D.BodySetState(other, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(16.5f, 0)));
			Require(state.GetRestInfo(query)["rid"].AsRid() == body, "Rest query did not select the deepest overlap");
			query.Exclude = new Godot.Collections.Array<Rid> { body };
			Require(state.GetRestInfo(query)["rid"].AsRid() == other, "Rest witnesses ignored exclusions");
			Require(state.CollideShape(query, 1).Count <= 2, "Contact query exceeded its pair capacity");
			query.Exclude = new Godot.Collections.Array<Rid> { body, other };
			Require(state.CollideShape(query).Count == 0 && state.GetRestInfo(query).Count == 0, "Excluded contacts remained visible");
			query.Exclude = new Godot.Collections.Array<Rid>();
			PhysicsServer2D.BodySetState(other, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(100, 0)));
			query.Transform = new Transform2D(0, new Vector2(10, 0));
			Require(state.GetRestInfo(query).Count > 0, "Rest query omitted the baseline minimum margin at exact contact");
			query.Margin = 1; query.Transform = new Transform2D(0, new Vector2(10.99f, 0)); query.Motion = new Vector2(0, 0.2f);
			Require(state.CollideShape(query).Count > 0 && state.GetRestInfo(query).Count == 0, "Moving rest query accepted a contact below the baseline depth threshold");
			query.Motion = new Vector2(0, 0.001f);
			Require(state.GetRestInfo(query).Count > 0, "Rest query rejected a shallow contact at low speed");
			using var segments = new ConcavePolygonShape2D { Segments = new[] { new Vector2(4, -10), new Vector2(4, 10), new Vector2(-1, -10), new Vector2(-1, 10) } };
			query.Shape = segments; query.Transform = Transform2D.Identity; query.Motion = Vector2.Zero; query.Margin = 0;
			Require(state.CollideShape(query).Count == 4, "Concave query discarded contacts from a second segment against the same collider");
			Require(state.GetRestInfo(query)["point"].AsVector2().X < -4.9f, "Concave rest query discarded the deeper segment contact");
			contacts = state.CollideShape(query, 1);
			Require(contacts.Count == 2 && Mathf.Abs(contacts[0].DistanceTo(contacts[1]) - 4) < 0.001f, "Capped contact query kept the first shallow contact instead of the deepest pair");

			using var segment = new SegmentShape2D { A = new Vector2(0, -10), B = new Vector2(0, 10) };
			query.Shape = segment;
			query.Transform = new Transform2D(0, new Vector2(20, 0));
			query.Motion = new Vector2(-40, 0);
			Require(Mathf.Abs(state.CastMotion(query)[1] - 0.375f) < 0.02f, "Segment sweep missed the circle");
			query.Margin = 2;
			Require(Mathf.Abs(state.CastMotion(query)[1] - 0.325f) < 0.02f, "Segment sweep lost its margin");
			query.Shape = segments;
			query.Margin = 0;
			Require(Mathf.Abs(state.CastMotion(query)[1] - 0.35f) < 0.02f, "Concave sweep failed to select the nearer second segment");
			query.Transform = new Transform2D(0, new Vector2(5, 0));
			Require(state.CastMotion(query)[0] == 1, "Concave sweep hit a target already overlapping another segment");
			segments.Segments = new Vector2[] { new(0, -20), new(0, -10), new(0, 10), new(0, 20) };
			query.Transform = new Transform2D(0, new Vector2(20, 0));
			Require(state.CastMotion(query)[0] == 1, "Concave sweep filled the gap between disconnected segments");
		}
		finally { PhysicsServer2D.FreeRid(body); PhysicsServer2D.FreeRid(other); PhysicsServer2D.FreeRid(space); }
	}

	private void Box2DSeparationQueries()
	{
		var space = PhysicsServer2D.SpaceCreate(); var near = PhysicsServer2D.BodyCreate(); var far = PhysicsServer2D.BodyCreate(); var area = PhysicsServer2D.AreaCreate();
		using var circle = new CircleShape2D { Radius = 5 };
		using var ray = new SeparationRayShape2D { Length = 30 };
		using var slope = new SegmentShape2D { A = new Vector2(-20, 10), B = new Vector2(20, 30) };
		using var query = new PhysicsShapeQueryParameters2D { Shape = ray, Margin = 0 };
		try
		{
			foreach (var body in new[] { near, far }) { PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static); PhysicsServer2D.BodyAddShape(body, circle.GetRid()); PhysicsServer2D.BodySetSpace(body, space); }
			PhysicsServer2D.BodySetState(near, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 20)));
			PhysicsServer2D.BodySetState(far, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 50)));
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			Require(state.IntersectShape(query).Count == 1, "2D direct-space separation ray missed its initial overlap");
			var contacts = state.CollideShape(query);
			Require(contacts.Count == 2 && contacts[0].DistanceTo(new Vector2(0, 30)) < 0.001f && contacts[1].DistanceTo(new Vector2(0, 15)) < 0.001f, "Direct-space separation contacts lost the tip or surface witness");
			var rest = state.GetRestInfo(query);
			Require(rest.Count > 0 && rest["rid"].AsRid() == near && rest["point"].AsVector2().DistanceTo(new Vector2(0, 15)) < 0.001f && rest["normal"].AsVector2().Y < -0.99f, "Separation rest information missed the closest surface");
			ray.Length = 60;
			Require(state.IntersectShape(query).Count == 2 && state.IntersectShape(query, 1).Count == 1, "Separation query lost multiple hits or exceeded its result cap");
			Require(state.GetRestInfo(query)["rid"].AsRid() == near, "Separation rest query chose a shallower overlap");
			query.Exclude = new Godot.Collections.Array<Rid> { near };
			Require(state.IntersectShape(query).Count == 1 && state.GetRestInfo(query)["rid"].AsRid() == far, "Separation query ignored exclusions");
			query.Exclude = new Godot.Collections.Array<Rid>();
			ray.Length = 5; query.Motion = new Vector2(0, 20);
			var fractions = state.CastMotion(query);
			Require(fractions.Length == 2 && Mathf.Abs(fractions[0] - 0.5f) < 0.001f && Mathf.Abs(fractions[1] - 0.5f) < 0.001f, "Separation cast fractions did not measure the motion extension");
			contacts = state.CollideShape(query);
			Require(contacts.Count == 2 && contacts[0].DistanceTo(new Vector2(0, 25)) < 0.001f && contacts[1].DistanceTo(new Vector2(0, 15)) < 0.001f, "Swept separation witnesses ignored motion");
			Require(state.GetRestInfo(query).Count > 0, "Separation rest query ignored forward motion");
			query.Margin = 2;
			Require(Mathf.Abs(state.CastMotion(query)[1] - 0.4f) < 0.001f, "Separation cast ignored its requested margin");
			query.Margin = 0;
			ray.Length = 30;
			fractions = state.CastMotion(query);
			Require(fractions.Length == 2 && Mathf.Abs(fractions[1] - 0.75f) < 0.001f, "Separation cast did not ignore the initial overlap and find the later hit");
			ray.Length = 5; query.Motion = new Vector2(20, 0);
			Require(state.IntersectShape(query).Count == 0 && state.CastMotion(query)[0] == 1, "Lateral query motion extended a separation ray");
			query.Motion = Vector2.Zero; ray.Length = 30;
			PhysicsServer2D.AreaAddShape(area, circle.GetRid()); PhysicsServer2D.AreaSetTransform(area, new Transform2D(0, new Vector2(0, 25))); PhysicsServer2D.AreaSetSpace(area, space);
			query.CollideWithBodies = false; query.CollideWithAreas = true;
			var areaHits = state.IntersectShape(query);
			Require(areaHits.Count == 1 && areaHits[0]["rid"].AsRid() == area, "Separation query did not honor area/body filters");
			query.CollideWithBodies = true; query.CollideWithAreas = false;
			PhysicsServer2D.BodySetState(near, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(20, 0)));
			query.Transform = new Transform2D(-Mathf.Pi / 2, Vector2.Zero);
			Require(state.GetRestInfo(query)["normal"].AsVector2().X < -0.99f, "Rotated direct-space ray lost its normal");
			PhysicsServer2D.BodySetState(near, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 20)));
			ray.Length = 10; query.Transform = new Transform2D(new Vector2(2, 0), new Vector2(0, 3), Vector2.Zero);
			contacts = state.CollideShape(query);
			Require(contacts.Count == 2 && contacts[0].DistanceTo(new Vector2(0, 30)) < 0.001f, "Direct-space ray lost its nonuniform transform");
			PhysicsServer2D.BodySetShape(near, 0, slope.GetRid()); PhysicsServer2D.BodySetState(near, PhysicsServer2D.BodyState.Transform, Transform2D.Identity);
			ray.Length = 30; ray.SlideOnSlope = true; query.Transform = Transform2D.Identity;
			contacts = state.CollideShape(query);
			var expected = new Vector2(0, 30) + new Vector2(1, -2).Normalized() * 10;
			Require(contacts.Count == 2 && contacts[1].DistanceTo(expected) < 0.001f && state.GetRestInfo(query)["normal"].AsVector2().X > 0.4f, "Direct-space slope ray lost its separation witnesses");
			query.CollisionMask = 0;
			Require(state.IntersectShape(query).Count == 0 && state.GetRestInfo(query).Count == 0, "Separation query ignored a zero collision mask");
			query.CollisionMask = 1;
			PhysicsServer2D.BodySetShape(near, 0, circle.GetRid()); PhysicsServer2D.BodySetState(near, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 20)));
			ray.Length = 1; query.Transform = new Transform2D(0, new Vector2(0, 20));
			Require(state.IntersectShape(query).Count == 0 && state.CollideShape(query).Count == 0, "Contained separation ray produced a contact");
			ray.Length = 0; query.Transform = Transform2D.Identity;
			Require(state.IntersectShape(query).Count == 0 && state.CastMotion(query)[0] == 1, "Zero-length separation query produced a hit");
			query.Transform = new Transform2D(0, new Vector2(0, 14)); query.Margin = 2;
			Require(state.IntersectShape(query).Count == 1, "Requested margin did not extend a zero-length separation ray");
		}
		finally { PhysicsServer2D.FreeRid(area); PhysicsServer2D.FreeRid(near); PhysicsServer2D.FreeRid(far); PhysicsServer2D.FreeRid(space); }
	}

	private void Box2DSeparationMotion()
	{
		var space = PhysicsServer2D.SpaceCreate(); var mover = PhysicsServer2D.BodyCreate(); var floor = PhysicsServer2D.BodyCreate();
		using var ray = new SeparationRayShape2D { Length = 30 };
		using var rectangle = new RectangleShape2D { Size = new Vector2(100, 4) };
		using var circle = new CircleShape2D { Radius = 1 };
		using var slope = new SegmentShape2D { A = new Vector2(-50, 0), B = new Vector2(50, 50) };
		var owner = new Node2D();
		using var parameters = new PhysicsTestMotionParameters2D { RecoveryAsCollision = true, Margin = 0.08f };
		using var result = new PhysicsTestMotionResult2D();
		try
		{
			PhysicsServer2D.BodySetMode(mover, PhysicsServer2D.BodyMode.Kinematic);
			PhysicsServer2D.BodySetMode(floor, PhysicsServer2D.BodyMode.Static);
			PhysicsServer2D.BodyAddShape(mover, circle.GetRid(), Transform2D.Identity, true);
			PhysicsServer2D.BodyAddShape(mover, ray.GetRid());
			PhysicsServer2D.BodyAddShape(floor, circle.GetRid(), Transform2D.Identity, true);
			PhysicsServer2D.BodyAddShape(floor, rectangle.GetRid());
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 20)));
			PhysicsServer2D.BodyAttachObjectInstanceId(floor, owner.GetInstanceId());
			PhysicsServer2D.BodySetSpace(mover, space); PhysicsServer2D.BodySetSpace(floor, space);
			PhysicsServer2D.BodySetShapeTransform(mover, 0, new Transform2D(0, new Vector2(0, 15)));
			PhysicsServer2D.BodySetShapeDisabled(mover, 0, false);
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result), "2D separation ray did not recover from the floor");
			Require(result.GetTravel().Y < -11 && result.GetTravel().Y > -12.2f && result.GetCollisionNormal().Y < -0.99f, "2D separation recovery lost the ray length or normal");
			Require(result.GetCollisionLocalShape() == 1 && result.GetColliderShape() == 1 && result.GetColliderRid() == floor, "Separation recovery lost compound shape indices");
			PhysicsServer2D.BodySetShapeDisabled(mover, 0, true);
			parameters.RecoveryAsCollision = false;
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Y < -11, "RecoveryAsCollision changed separation travel");
			parameters.RecoveryAsCollision = true;
			PhysicsServer2D.BodySetShapeDisabled(mover, 1, true);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "Disabled separation ray still recovered");
			PhysicsServer2D.BodySetShapeDisabled(mover, 1, false);
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong> { owner.GetInstanceId() };
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Length() < 0.001f, "Ray recovery ignored object exclusions");
			parameters.ExcludeObjects = new Godot.Collections.Array<ulong>();
			parameters.From = new Transform2D(0, new Vector2(5, 3));
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Y < -14, "Ray recovery ignored the supplied body transform");
			parameters.From = Transform2D.Identity;
			PhysicsServer2D.BodySetShapeTransform(mover, 1, new Transform2D(-Mathf.Pi / 2, Vector2.Zero));
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(Mathf.Pi / 2, new Vector2(20, 0)));
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().X < -11 && result.GetCollisionNormal().X < -0.99f, "Rotated separation ray failed to recover");
			PhysicsServer2D.BodySetShapeTransform(mover, 1, Transform2D.Identity);
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(0, 20)));
			ray.Length = 10; parameters.Motion = new Vector2(0, 20); parameters.RecoveryAsCollision = false;
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel() == parameters.Motion, "Unrequested separation-ray cast blocked motion");
			parameters.CollideSeparationRay = true;
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Y > 7.8f && result.GetTravel().Y < 8.0f && result.GetCollisionNormal().Y < -0.99f, $"Requested separation-ray cast did not stop at the floor: travel={result.GetTravel()}, normal={result.GetCollisionNormal()}, fraction={result.GetCollisionUnsafeFraction()}");
			parameters.ExcludeBodies = new Godot.Collections.Array<Rid> { floor };
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Ray cast ignored body exclusions");
			parameters.ExcludeBodies = new Godot.Collections.Array<Rid>();
			PhysicsServer2D.BodyAddCollisionException(floor, mover);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Ray cast ignored reciprocal body exceptions");
			PhysicsServer2D.BodyRemoveCollisionException(floor, mover);
			ray.SlideOnSlope = true; parameters.CollideSeparationRay = false;
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Slope-sliding ray did not participate in motion");
			parameters.Motion = new Vector2(20, 0);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Lateral motion incorrectly extended a separation ray");
			parameters.Motion = new Vector2(0, -20);
			Require(!PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Backward motion incorrectly extended a separation ray");
			ray.SlideOnSlope = false; parameters.CollideSeparationRay = true;
			PhysicsServer2D.BodySetShapeAsOneWayCollision(floor, 1, true, 10);
			parameters.Motion = new Vector2(0, 20);
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result), "Ray cast missed a one-way floor's solid side");
			parameters.From = new Transform2D(Mathf.Pi, new Vector2(0, 40)); parameters.Motion = new Vector2(0, -20);
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetCollisionNormal().Y > 0.99f, "Separation rays incorrectly participated in one-way filtering");
			PhysicsServer2D.BodySetShapeAsOneWayCollision(floor, 1, true, 0);
			ray.Length = 30; parameters.Motion = Vector2.Zero; parameters.RecoveryAsCollision = true;
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().Y > 11, "Separation recovery incorrectly used one-way penetration limits");
			PhysicsServer2D.BodySetShapeAsOneWayCollision(floor, 1, false, 0);
			PhysicsServer2D.BodySetShape(floor, 1, slope.GetRid());
			PhysicsServer2D.BodySetState(floor, PhysicsServer2D.BodyState.Transform, Transform2D.Identity);
			parameters.From = Transform2D.Identity; parameters.Motion = Vector2.Zero; parameters.RecoveryAsCollision = true;
			ray.Length = 30;
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && Mathf.Abs(result.GetTravel().X) < 0.001f, "Axis separation drifted sideways on a slope");
			ray.SlideOnSlope = true;
			Require(PhysicsServer2D.BodyTestMotion(mover, parameters, result) && result.GetTravel().X > 1.8f && result.GetTravel().Y < -3.7f && result.GetCollisionNormal().X > 0.4f, "Slope separation did not recover along the surface normal");
		}
		finally { PhysicsServer2D.FreeRid(mover); PhysicsServer2D.FreeRid(floor); PhysicsServer2D.FreeRid(space); owner.Free(); }
	}

	private void Box2DSeparationPairs()
	{
		using var ray = new SeparationRayShape2D { Length = 30 };
		Require(PhysicsServer2D.ShapeGetType(ray.GetRid()) == PhysicsServer2D.ShapeType.SeparationRay, "Separation ray reports a segment type");
		using var circle = new CircleShape2D { Radius = 5 };
		using var capsule = new CapsuleShape2D { Radius = 5, Height = 20 };
		using var rectangle = new RectangleShape2D { Size = new Vector2(20, 20) };
		var target = new Transform2D(0, new Vector2(0, 20));
		foreach (var (shape, height) in new (Shape2D, float)[] { (circle, 15), (capsule, 10), (rectangle, 10) })
		{
			Require(ray.Collide(Transform2D.Identity, shape, target), $"Separation ray missed {shape.GetType().Name}");
			var contacts = ray.CollideAndGetContacts(Transform2D.Identity, shape, target);
			Require(contacts.Length == 2 && contacts[0].DistanceTo(new Vector2(0, 30)) < 0.001f && contacts[1].DistanceTo(new Vector2(0, height)) < 0.001f, "Separation contacts lost the ray tip or entry surface");
			var reversed = shape.CollideAndGetContacts(target, ray, Transform2D.Identity);
			Require(reversed.Length == 2 && reversed[0].DistanceTo(contacts[1]) < 0.001f && reversed[1].DistanceTo(contacts[0]) < 0.001f, "Reversing shape order did not reverse separation witnesses");
		}
		using var secondRay = new SeparationRayShape2D { Length = 30 };
		Require(!ray.Collide(Transform2D.Identity, secondRay, Transform2D.Identity), "Two separation rays produced a collision");
		Require(!ray.Collide(new Transform2D(Mathf.Pi, Vector2.Zero), circle, target), "A backwards ray hit a shape behind it");
		ray.Length = 2;
		Require(!ray.Collide(target, circle, target), "Contained ray produced a separation contact");
		ray.Length = 5;
		Require(!ray.Collide(Transform2D.Identity, rectangle, target), "Short ray unexpectedly reached the floor");
		Require(ray.CollideWithMotion(Transform2D.Identity, new Vector2(0, 10), rectangle, target, Vector2.Zero), "Forward motion did not extend the separation ray");
		Require(!ray.CollideWithMotion(Transform2D.Identity, new Vector2(100, 0), rectangle, target, Vector2.Zero), "Lateral motion extended a separation ray");
		Require(!ray.CollideWithMotion(Transform2D.Identity, new Vector2(0, -100), rectangle, target, Vector2.Zero), "Backward motion extended a separation ray");
		Require(!ray.CollideWithMotion(Transform2D.Identity, Vector2.Zero, rectangle, target, new Vector2(0, -20)), "Target motion changed separation-ray semantics");
		ray.Length = 30;
		using var slope = new SegmentShape2D { A = new Vector2(-20, 10), B = new Vector2(20, 30) };
		var slopeContacts = ray.CollideAndGetContacts(Transform2D.Identity, slope, Transform2D.Identity);
		Require(slopeContacts.Length == 2 && slopeContacts[1].DistanceTo(new Vector2(0, 20)) < 0.001f, "Slope ray did not hit the segment");
		ray.SlideOnSlope = true;
		slopeContacts = ray.CollideAndGetContacts(Transform2D.Identity, slope, Transform2D.Identity);
		var expected = new Vector2(0, 30) + new Vector2(1, -2).Normalized() * 10;
		Require(slopeContacts.Length == 2 && slopeContacts[1].DistanceTo(expected) < 0.001f, "Slope sliding did not separate along the surface normal");
		ray.Length = 100;
		var scaledSlope = new Transform2D(new Vector2(2, 0), new Vector2(0, 3), Vector2.Zero);
		slopeContacts = ray.CollideAndGetContacts(Transform2D.Identity, slope, scaledSlope);
		Require(slopeContacts.Length == 2 && slopeContacts[1].DistanceTo(new Vector2(24, 68)) < 0.001f, "Slope sliding did not transform its normal by the inverse transpose");
		ray.Length = 30;
		ray.SlideOnSlope = false;
		using var concave = new ConcavePolygonShape2D { Segments = new Vector2[] { new(-10, 20), new(10, 20), new(-10, 10), new(10, 10) } };
		var nearest = ray.CollideAndGetContacts(Transform2D.Identity, concave, Transform2D.Identity);
		Require(nearest.Length == 2 && nearest[1].DistanceTo(new Vector2(0, 10)) < 0.001f, "Concave ray did not choose the nearest segment");
		using var convex = new ConvexPolygonShape2D { Points = new Vector2[] { new(-10, 10), new(10, 10), new(0, 30) } };
		Require(ray.Collide(Transform2D.Identity, convex, Transform2D.Identity), "Separation ray missed a convex polygon");
		var stretched = new Transform2D(new Vector2(2, 0), new Vector2(0, 3), new Vector2(0, 20));
		var affine = ray.CollideAndGetContacts(Transform2D.Identity, circle, stretched);
		Require(affine.Length == 2 && affine[1].DistanceTo(new Vector2(0, 5)) < 0.001f, "Ray query lost the target's nonuniform scale");
		var rotated = ray.CollideAndGetContacts(new Transform2D(-Mathf.Pi / 2, Vector2.Zero), circle, new Transform2D(0, new Vector2(20, 0)));
		Require(rotated.Length == 2 && rotated[0].DistanceTo(new Vector2(30, 0)) < 0.001f && rotated[1].DistanceTo(new Vector2(15, 0)) < 0.001f, "Rotated ray contacts are not in world space");
		using var tinyRay = new SeparationRayShape2D { Length = 0.000004f };
		using var flatHull = new ConvexPolygonShape2D { Points = new Vector2[] { new(-1, 0), new(1, 0), new(1, 2), new(-1, 2) } };
		Require(!tinyRay.Collide(new Transform2D(0, new Vector2(0, -0.000002f)), flatHull, Transform2D.Identity), "Convex separation ray ignored the baseline directional tolerance");
		ray.Length = 0;
		Require(!ray.Collide(Transform2D.Identity, circle, target), "Zero-length separation ray produced a contact");
	}

	private async Task NativeBodyEvents()
	{
		var space2 = PhysicsServer2D.SpaceCreate();
		var otherSpace2 = PhysicsServer2D.SpaceCreate();
		var shape2 = PhysicsServer2D.CircleShapeCreate();
		var body2 = PhysicsServer2D.BodyCreate();
		var space3 = Space();
		var otherSpace3 = Space();
		var body3 = Body(space3, Sphere());
		try
		{
			PhysicsServer2D.ShapeSetData(shape2, 10f);
			PhysicsServer2D.BodySetMode(body2, PhysicsServer2D.BodyMode.Rigid);
			PhysicsServer2D.BodyAddShape(body2, shape2);
			PhysicsServer2D.BodySetParam(body2, PhysicsServer2D.BodyParameter.GravityScale, 0f);
			PhysicsServer2D.BodySetSpace(body2, space2);
			PhysicsServer2D.SpaceSetActive(space2, true);
			PhysicsServer3D.BodySetMode(body3, PhysicsServer3D.BodyMode.Rigid);
			PhysicsServer3D.BodySetParam(body3, PhysicsServer3D.BodyParameter.GravityScale, 0f);
			PhysicsServer3D.SpaceSetActive(space3, true);
			Box2D.BodySetUserData(body2, 123);
			Box3D.BodySetUserData(body3, 456);
			Require(Box2D.BodyGetUserData(body2).AsInt32() == 123 && Box3D.BodyGetUserData(body3).AsInt32() == 456, "Managed native body metadata did not round trip");
			PhysicsServer2D.BodySetState(body2, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(60, 0));
			PhysicsServer3D.BodySetState(body3, PhysicsServer3D.BodyState.LinearVelocity, new Vector3(3, 0, 0));
			await Frames(3);
			var events2 = Box2D.SpaceGetBodyMoveEvents(space2);
			var events3 = Box3D.SpaceGetBodyMoveEvents(space3);
			Require(events2.Length == 1 && events2[0].Body == body2 && !events2[0].FellAsleep, "2D movement events lost body identity or awake state");
			Require(events3.Length == 1 && events3[0].Body == body3 && !events3[0].FellAsleep, "3D movement events lost body identity or awake state");
			Require(events2[0].Transform.Origin.X > 1 && events2[0].Transform.Origin.DistanceTo(PhysicsServer2D.BodyGetState(body2, PhysicsServer2D.BodyState.Transform).AsTransform2D().Origin) < 0.001f, "2D movement events have incorrect engine units");
			Require(events3[0].Transform.Origin.X > 0.01f && events3[0].Transform.Origin.DistanceTo(PhysicsServer3D.BodyGetState(body3, PhysicsServer3D.BodyState.Transform).AsTransform3D().Origin) < 0.001f, "3D movement event transform differs from simulation");
			var saved2 = events2[0].Transform;
			var saved3 = events3[0].Transform;
			await Frames(3);
			Require(events2[0].Transform == saved2 && events3[0].Transform == saved3, "Retained event snapshots changed after another step");
			PhysicsServer2D.BodySetSpace(body2, otherSpace2);
			PhysicsServer3D.BodySetSpace(body3, otherSpace3);
			Require(Box2D.SpaceGetBodyMoveEvents(space2).Length == 0 && Box3D.SpaceGetBodyMoveEvents(space3).Length == 0, "Movement events exposed bodies transferred out of their world");
			PhysicsServer2D.BodySetSpace(body2, space2);
			PhysicsServer3D.BodySetSpace(body3, space3);
			await Frames(3);
			PhysicsServer2D.FreeRid(body2); body2 = default;
			Release(body3);
			Require(Box2D.SpaceGetBodyMoveEvents(space2).Length == 0 && Box3D.SpaceGetBodyMoveEvents(space3).Length == 0, "Movement events exposed freed bodies");
			using var legacy = PhysicsServer2D.Singleton.Call("space_get_body_move_events", space2).AsGodotArray();
			Require(legacy.Count == 0, "Legacy 2D movement events retained invalid entries");
			Require(events2[0].Transform == saved2 && events3[0].Transform == saved3, "Retained value snapshots were invalidated by body destruction");
		}
		finally
		{
			if (body2.IsValid) PhysicsServer2D.FreeRid(body2);
			PhysicsServer2D.FreeRid(shape2);
			PhysicsServer2D.FreeRid(space2);
			PhysicsServer2D.FreeRid(otherSpace2);
		}
	}

	private void Box3DQueryMargins()
	{
		var space = Space();
		var shape = Sphere();
		var state = PhysicsServer3D.SpaceGetDirectState(space);
		var query = new PhysicsShapeQueryParameters3D { ShapeRid = shape, Margin = 0, Motion = new Vector3(10, 0, 0) };
		var fractions = state.CastMotion(query);
		Require(fractions.Length == 2 && fractions[0] == 1 && fractions[1] == 1, "An unobstructed cast must return [1, 1]");
		var body = Body(space, shape, new Vector3(5, 0, 0));
		fractions = state.CastMotion(query);
		Require(fractions.Length == 2 && Math.Abs(fractions[1] - 0.3f) < 0.005f && fractions[0] <= fractions[1], "Uninflated sphere cast has the wrong collision fraction");
		query.Margin = 0.5f;
		fractions = state.CastMotion(query);
		Require(fractions.Length == 2 && Math.Abs(fractions[1] - 0.25f) < 0.005f, "Shape casting ignored the query margin");
		query.Exclude = new Godot.Collections.Array<Rid> { body };
		fractions = state.CastMotion(query);
		Require(fractions.Length == 2 && fractions[0] == 1 && fractions[1] == 1, "Excluded body obstructed a margin cast");
		query.Exclude = new Godot.Collections.Array<Rid>();
		query.Motion = Vector3.Zero;
		query.Transform = new Transform3D(Basis.Identity, new Vector3(2.75f, 0, 0));
		query.Margin = 0;
		Require(state.IntersectShape(query).Count == 0 && state.CollideShape(query).Count == 0, "Separated query spheres overlapped without a margin");
		query.Margin = 0.5f;
		Require(state.IntersectShape(query).Count == 1, "Shape overlap ignored the query margin");
		var contacts = state.CollideShape(query);
		Require(contacts.Count >= 2 && contacts.Count % 2 == 0, "Margin overlap produced no contact pairs");
		Require(state.GetRestInfo(query).Count > 0, "Margin overlap produced no rest information");
	}

	private async Task Box3DPicking()
	{
		var viewport = new SubViewport { Size = new Vector2I(128, 128), OwnWorld3D = true, PhysicsObjectPicking = true };
		AddChild(viewport);
		viewport.NotifyMouseEntered();
		var camera = new Camera3D { Position = new Vector3(0, 0, 5), Current = true };
		viewport.AddChild(camera);
		var body = new StaticBody3D { InputRayPickable = false };
		body.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 1 } });
		viewport.AddChild(body);
		var area = new Area3D { Position = new Vector3(0, 0, 2), InputRayPickable = false };
		area.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.5f } });
		viewport.AddChild(area);
		int bodyClicks = 0, areaClicks = 0;
		body.InputEvent += (_, input, _, _, _) => { if (input is InputEventMouseButton { Pressed: true }) ++bodyClicks; };
		area.InputEvent += (_, input, _, _, _) => { if (input is InputEventMouseButton { Pressed: true }) ++areaClicks; };
		async Task Click()
		{
			viewport.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(64, 64), GlobalPosition = new Vector2(64, 64) }, true);
			await Frames(3);
			viewport.PushInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = new Vector2(64, 64), GlobalPosition = new Vector2(64, 64) }, true);
			await Frames(2);
		}
		try
		{
			await Frames();
			area.InputRayPickable = true;
			await Click();
			Require(areaClicks == 1, "Picking test did not deliver input to its positive control");
			areaClicks = 0;
			area.InputRayPickable = false;
			var ray = PhysicsRayQueryParameters3D.Create(new Vector3(0, 0, 5), new Vector3(0, 0, -5));
			Require(viewport.FindWorld3D().DirectSpaceState.IntersectRay(ray).Count > 0, "Nonpickable body disappeared from ordinary physics queries");
			await Click();
			Require(bodyClicks == 0 && areaClicks == 0, "Nonpickable physics objects received mouse input");
			body.InputRayPickable = true;
			await Click();
			Require(bodyClicks == 1 && areaClicks == 0, "Pickable body was hidden by a nonpickable area");
			area.InputRayPickable = true;
			await Click();
			Require(areaClicks == 1 && bodyClicks == 1, "Nearest pickable area did not receive mouse input");
			body.InputRayPickable = false;
			area.InputRayPickable = false;
			await Click();
			Require(areaClicks == 1 && bodyClicks == 1, "Live pickability changes were ignored");
		}
		finally
		{
			viewport.QueueFree();
			await Frames(2);
		}
	}

	private async Task PhysicsActiveCounts()
	{
		var space2 = PhysicsServer2D.SpaceCreate();
		var space3 = PhysicsServer3D.SpaceCreate();
		var body2 = PhysicsServer2D.BodyCreate();
		var body3 = PhysicsServer3D.BodyCreate();
		try
		{
			PhysicsServer2D.SpaceSetActive(space2, true);
			PhysicsServer3D.SpaceSetActive(space3, true);
			int baseline2 = PhysicsServer2D.GetProcessInfo(PhysicsServer2D.ProcessInfo.ActiveObjects);
			int baseline3 = PhysicsServer3D.GetProcessInfo(PhysicsServer3D.ProcessInfo.ActiveObjects);
			PhysicsServer2D.BodySetMode(body2, PhysicsServer2D.BodyMode.Static);
			PhysicsServer3D.BodySetMode(body3, PhysicsServer3D.BodyMode.Static);
			PhysicsServer2D.BodySetSpace(body2, space2);
			PhysicsServer3D.BodySetSpace(body3, space3);
			Require(PhysicsServer2D.GetProcessInfo(PhysicsServer2D.ProcessInfo.ActiveObjects) == baseline2, "2D static body counted as active");
			Require(PhysicsServer3D.GetProcessInfo(PhysicsServer3D.ProcessInfo.ActiveObjects) == baseline3, "3D static body counted as active");
			PhysicsServer2D.BodySetMode(body2, PhysicsServer2D.BodyMode.Rigid);
			PhysicsServer3D.BodySetMode(body3, PhysicsServer3D.BodyMode.Rigid);
			PhysicsServer2D.BodySetState(body2, PhysicsServer2D.BodyState.Sleeping, false);
			PhysicsServer3D.BodySetState(body3, PhysicsServer3D.BodyState.Sleeping, false);
			await Frames(2);
			Require(PhysicsServer2D.GetProcessInfo(PhysicsServer2D.ProcessInfo.ActiveObjects) == baseline2 + 1, "2D awake body missing from process statistics");
			Require(PhysicsServer3D.GetProcessInfo(PhysicsServer3D.ProcessInfo.ActiveObjects) == baseline3 + 1, "3D awake body missing from process statistics");
			PhysicsServer2D.BodySetState(body2, PhysicsServer2D.BodyState.Sleeping, true);
			PhysicsServer3D.BodySetState(body3, PhysicsServer3D.BodyState.Sleeping, true);
			Require(PhysicsServer2D.GetProcessInfo(PhysicsServer2D.ProcessInfo.ActiveObjects) == baseline2, "2D sleeping body counted as active");
			Require(PhysicsServer3D.GetProcessInfo(PhysicsServer3D.ProcessInfo.ActiveObjects) == baseline3, "3D sleeping body counted as active");
		}
		finally
		{
			PhysicsServer2D.FreeRid(body2); PhysicsServer2D.FreeRid(space2);
			PhysicsServer3D.FreeRid(body3); PhysicsServer3D.FreeRid(space3);
		}
	}

	private void Box2DShapePairs()
	{
		using var a = new CircleShape2D { Radius = 10 };
		using var b = new CircleShape2D { Radius = 10 };
		var near = new Transform2D(0, new Vector2(15, 0));
		var far = new Transform2D(0, new Vector2(50, 0));
		Require(a.Collide(Transform2D.Identity, b, near), "Shape2D.Collide missed overlapping circles");
		Require(!a.Collide(Transform2D.Identity, b, far), "Shape2D.Collide accepted separated circles");
		var contacts = a.CollideAndGetContacts(Transform2D.Identity, b, near);
		Require(contacts.Length == 2, "Circle query did not return a contact pair");
		Require(contacts[0].DistanceTo(new Vector2(10, 0)) < 0.001f && contacts[1].DistanceTo(new Vector2(5, 0)) < 0.001f, "Contact pair is not in world-space engine units");
		Require(a.CollideWithMotion(Transform2D.Identity, new Vector2(100, 0), b, far, new Vector2(100, 0)), "Shape2D motion used simultaneous trajectories instead of swept shapes");
		Require(!a.CollideWithMotion(Transform2D.Identity, new Vector2(-100, 0), b, far, new Vector2(100, 0)), "Separated swept volumes collided");
		using var rectangle = new RectangleShape2D { Size = new Vector2(20, 20) };
		contacts = rectangle.CollideAndGetContacts(Transform2D.Identity, rectangle, near);
		Require(contacts.Length == 4, "Rectangle face query did not return two contact pairs");
		using var concave = new ConcavePolygonShape2D
		{
			Segments = new Vector2[] { new(-100, 0), new(-50, 0), new(50, 0), new(100, 0) },
		};
		Require(!concave.Collide(Transform2D.Identity, a, Transform2D.Identity), "Shape pair connected unrelated concave segments");
		Require(concave.Collide(Transform2D.Identity, a, new Transform2D(0, new Vector2(75, 0))), "Shape pair missed a concave segment");
	}

	private void Box2DQueryExclusions()
	{
		var space = PhysicsServer2D.SpaceCreate();
		var shape = PhysicsServer2D.CircleShapeCreate();
		var near = PhysicsServer2D.BodyCreate();
		var far = PhysicsServer2D.BodyCreate();
		try
		{
			PhysicsServer2D.ShapeSetData(shape, 10f);
			foreach (var body in new[] { near, far })
			{
				PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static);
				PhysicsServer2D.BodyAddShape(body, shape);
				PhysicsServer2D.BodySetSpace(body, space);
			}
			PhysicsServer2D.BodySetState(far, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(60, 0)));
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			var ray = PhysicsRayQueryParameters2D.Create(new Vector2(-30, 0), new Vector2(90, 0));
			Require(state.IntersectRay(ray)["rid"].AsRid() == near, "Ray baseline missed the near body");
			ray.Exclude = new Godot.Collections.Array<Rid> { near };
			Require(state.IntersectRay(ray)["rid"].AsRid() == far, "Ray ignored its exclusion list");
			ray.From = Vector2.Zero;
			ray.HitFromInside = true;
			Require(state.IntersectRay(ray)["rid"].AsRid() == far, "Inside-hit ray returned an excluded body");

			var query = new PhysicsShapeQueryParameters2D
			{
				ShapeRid = shape,
				Transform = new Transform2D(0, new Vector2(-30, 0)),
				Motion = new Vector2(120, 0),
				Exclude = new Godot.Collections.Array<Rid> { near },
				Margin = 0,
			};
			var fractions = state.CastMotion(query);
			Require(fractions.Length == 2 && fractions[0] > 0.5f && fractions[0] < 0.65f, "Motion cast stopped at an excluded body");
			var intersections = state.IntersectShape(query);
			Require(intersections.Count > 0, "Shape intersection missed the nonexcluded body");
			foreach (var hit in intersections)
				Require(hit["rid"].AsRid() == far, "Shape intersection returned an excluded body");
			var nativeHit = state.Call("cast_shape", query).AsGodotDictionary();
			Require(nativeHit["rid"].AsRid() == far, "Native shape cast lost array-filter exclusions");
			Require(Math.Abs(nativeHit["normal"].AsVector2().Length() - 1) < 0.001f, "Shape cast scaled a unit normal by pixels per meter");

			query.Transform = new Transform2D(0, new Vector2(5, 0));
			query.Motion = Vector2.Zero;
			Require(state.GetRestInfo(query).Count == 0, "Rest query returned an excluded overlap");
			Require(state.CollideShape(query).Count == 0, "Contact query returned an excluded overlap");
		}
		finally
		{
			PhysicsServer2D.FreeRid(near); PhysicsServer2D.FreeRid(far);
			PhysicsServer2D.FreeRid(shape); PhysicsServer2D.FreeRid(space);
		}
	}

	private void Box2DConcaveSegments()
	{
		var space = PhysicsServer2D.SpaceCreate();
		var shape = PhysicsServer2D.ConcavePolygonShapeCreate();
		var body = PhysicsServer2D.BodyCreate();
		try
		{
			PhysicsServer2D.ShapeSetData(shape, new Vector2[]
			{
				new(-100, 0), new(-50, 0), new(50, 0), new(100, 0),
			});
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static);
			PhysicsServer2D.BodyAddShape(body, shape);
			PhysicsServer2D.BodySetSpace(body, space);
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			foreach (float x in new[] { -75f, 75f })
			{
				var query = PhysicsRayQueryParameters2D.Create(new Vector2(x, -30), new Vector2(x, 30));
				Require(state.IntersectRay(query).Count > 0, "A declared concave segment is missing");
			}
			var gap = PhysicsRayQueryParameters2D.Create(new Vector2(0, -30), new Vector2(0, 30));
			Require(state.IntersectRay(gap).Count == 0, "Concave segments were incorrectly connected across a gap");
		}
		finally
		{
			PhysicsServer2D.FreeRid(body); PhysicsServer2D.FreeRid(shape); PhysicsServer2D.FreeRid(space);
		}
	}
}
