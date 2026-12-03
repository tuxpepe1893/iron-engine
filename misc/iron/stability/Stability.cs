using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public partial class Stability : Node
{
	private readonly List<Rid> _owned = new();
	private string _case;
	private Rid Own(Rid rid) { _owned.Add(rid); return rid; }
	private void Release(Rid rid) { PhysicsServer3D.FreeRid(rid); _owned.Remove(rid); }
	private static void Require(bool condition, string message)
	{
		if (!condition) throw new Exception(message);
	}
	private Rid Space() => Own(PhysicsServer3D.SpaceCreate());
	private Rid Sphere(float radius = 1)
	{
		var rid = Own(PhysicsServer3D.SphereShapeCreate());
		PhysicsServer3D.ShapeSetData(rid, radius);
		return rid;
	}
	private Rid Body(Rid space, Rid shape, Vector3 position = default)
	{
		var rid = Own(PhysicsServer3D.BodyCreate());
		PhysicsServer3D.BodySetMode(rid, PhysicsServer3D.BodyMode.Static);
		PhysicsServer3D.BodyAddShape(rid, shape);
		PhysicsServer3D.BodySetState(rid, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, position));
		PhysicsServer3D.BodySetSpace(rid, space);
		return rid;
	}
	private Godot.Collections.Dictionary Ray(Rid space, Vector3 from, Vector3 to, bool inside = false)
	{
		var query = PhysicsRayQueryParameters3D.Create(from, to);
		query.HitFromInside = inside;
		return PhysicsServer3D.SpaceGetDirectState(space).IntersectRay(query);
	}
	public override async void _Ready()
	{
		_case = OS.GetCmdlineUserArgs()[0];
		try
		{
			Require(!ClassDB.ClassExists("GDScript") && ClassDB.ClassExists("CSharpScript"), "Incorrect scripting configuration");
			Require(PhysicsServer2D.Singleton.GetClass() == "Box2DPhysicsServer2D", "Wrong 2D backend");
			Require(PhysicsServer3D.Singleton.GetClass() == "Box3DPhysicsServer3D", "Wrong physics backend");
			switch (_case)
			{
				case "native-body-events": await NativeBodyEvents(); break;
				case "box3d-query-margins": Box3DQueryMargins(); break;
				case "box3d-picking": await Box3DPicking(); break;
				case "physics-active-counts": await PhysicsActiveCounts(); break;
				case "box2d-contact-witnesses": Box2DContactWitnesses(); break;
				case "box2d-overlap-queries": Box2DOverlapQueries(); break;
				case "box3d-world-boundary": await Box3DWorldBoundary(); break;
				case "box2d-world-boundary": await Box2DWorldBoundary(); break;
				case "box2d-large-convex": await Box2DLargeConvex(); break;
				case "box2d-convex-simulation": await Box2DConvexSimulation(); break;
				case "box2d-shape-pairs": Box2DShapePairs(); break;
				case "box2d-separation-queries": Box2DSeparationQueries(); break;
				case "box2d-separation-motion": Box2DSeparationMotion(); break;
				case "box2d-separation-pairs": Box2DSeparationPairs(); break;
				case "box3d-motion-filters": Box3DMotionFilters(); break;
				case "box2d-motion-filters": Box2DMotionFilters(); break;
				case "box2d-one-way-motion": await Box2DOneWayMotion(); break;
				case "box2d-query-exclusions": Box2DQueryExclusions(); break;
				case "box2d-concave-segments": Box2DConcaveSegments(); break;
				case "native-explosions": await NativeExplosions(); break;
				case "box2d-custom-integrator": await Box2DCustomIntegrator(); break;
				case "box2d-area-gravity": await Box2DAreaGravity(); break;
				case "6dof-target": await SixDofTarget(); break;
				case "softbody-shrink": await SoftBodyShrink(); break;
				case "softbody-node": await SoftBodyNode(); break;
				case "pin-clamp": await PinClamp(); break;
				case "wide-cone": await WideCone(); break;
				case "softbody-drop": await SoftBody(false); break;
				case "softbody-pin": await SoftBody(true); break;
				case "separation-ray": SeparationRay(); break;
				case "concave-area": await ConcaveArea(); break;
				case "dense-mesh-contacts": DenseMeshContacts(); break;
				case "contact-depth": ContactDepth(); break;
				case "penetration-recovery": PenetrationRecovery(); break;
				case "6dof-lock": await SixDof("lock"); break;
				case "6dof-free": await SixDof("free"); break;
				case "6dof-motor": await SixDof("motor"); break;
				case "6dof-spring": await SixDof("spring"); break;
				case "affine-shapes": AffineShapes(); break;
				case "heightmap-transform": HeightmapTransform(); break;
				case "shape-index": ShapeIndex(); break;
				case "shape-update": ShapeUpdate(); break;
				case "shape-free": ShapeFree(); break;
				case "space-free": SpaceFree(); break;
				case "motion": Motion(); break;
				case "box3d-character-slide": await Box3DCharacterSlide(); break;
				case "ray-inside": RayInside(); break;
				case "joint-lifecycle": JointLifecycle(); break;
				case "live-filter": LiveFilter(); break;
				case "area-lifecycle": await AreaLifecycle(); break;
				case "joint-simulation": await JointSimulation(); break;
				case "cone-swing": await ConeTwist(false); break;
				case "cone-twist": await ConeTwist(true); break;
				case "pin-rotation": await PinRotation(); break;
				case "callback-free": await CallbackFree(); break;
				case "space-callback-free": await SpaceCallbackFree(); break;
				case "box2d-lifecycle": Box2DLifecycle(); break;
				default: throw new Exception("Unknown case: " + _case);
			}
			for (int i = _owned.Count - 1; i >= 0; --i) PhysicsServer3D.FreeRid(_owned[i]);
			_owned.Clear();
			GD.Print("IRON_STABILITY_PASS: " + _case);
			GetTree().Quit();
		}
		catch (Exception error)
		{
			GD.PrintErr("IRON_STABILITY_FAIL: " + _case + ": " + error);
			GetTree().Quit(1);
		}
	}
	private async Task Frames(int count = 6)
	{
		for (int i = 0; i < count; ++i) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
	}
	private async Task SixDofTarget()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var fixedBody = Body(space, Sphere(.1f), new Vector3(0, 10, 0));
		var body = Body(space, Sphere(.1f), new Vector3(0, 10, 0));
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		PhysicsServer3D.BodySetParam(body, PhysicsServer3D.BodyParameter.GravityScale, 0);
		var joint = Own(PhysicsServer3D.JointCreate());
		var frame = new Transform3D(new Basis(Vector3.Up, .3f), Vector3.Zero);
		PhysicsServer3D.JointMakeGeneric6Dof(joint, fixedBody, frame, body, frame);
		PhysicsServer3D.JointDisableCollisionsBetweenBodies(joint, true);
		foreach (var axis in new[] { Vector3.Axis.X, Vector3.Axis.Y, Vector3.Axis.Z })
		{
			PhysicsServer3D.Generic6DofJointSetFlag(joint, axis, PhysicsServer3D.G6DofJointAxisFlag.EnableAngularLimit, false);
			PhysicsServer3D.Generic6DofJointSetFlag(joint, axis, PhysicsServer3D.G6DofJointAxisFlag.EnableAngularSpring, true);
			PhysicsServer3D.Generic6DofJointSetParam(joint, axis, PhysicsServer3D.G6DofJointAxisParam.AngularSpringStiffness, 4);
			PhysicsServer3D.Generic6DofJointSetParam(joint, axis, PhysicsServer3D.G6DofJointAxisParam.AngularSpringDamping, 1);
			PhysicsServer3D.Generic6DofJointSetParam(joint, axis, PhysicsServer3D.G6DofJointAxisParam.AngularSpringEquilibriumPoint, -.2f);
		}
		var target = new Quaternion(new Vector3(1, 2, 3).Normalized(), .5f);
		PhysicsServer3D.Generic6DofJointSetAngularTargetRotation(joint, target);
		Require(PhysicsServer3D.Generic6DofJointGetAngularTargetRotation(joint).AngleTo(target) < .001f, "Quaternion target API failed round trip");
		await Frames(180);
		var actual = PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D().Basis.GetRotationQuaternion();
		Require(actual.AngleTo(target) < .05f, "Body-space angular target ignored frames or retained Euler equilibrium: " + actual.AngleTo(target));
		foreach (var axis in new[] { Vector3.Axis.X, Vector3.Axis.Y, Vector3.Axis.Z })
			PhysicsServer3D.Generic6DofJointSetParam(joint, axis, PhysicsServer3D.G6DofJointAxisParam.AngularSpringEquilibriumPoint, 0);
		await Frames(180);
		actual = PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D().Basis.GetRotationQuaternion();
		Require(actual.GetAngle() < .05f, "Euler equilibrium did not clear quaternion target");
	}
	private async Task SoftBodyShrink()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		PhysicsServer3D.AreaSetParam(space, PhysicsServer3D.AreaParameter.Gravity, 0);
		using var mesh = new PlaneMesh { Size = new Vector2(2, 2), SubdivideWidth = 2, SubdivideDepth = 2 };
		var soft = Own(PhysicsServer3D.SoftBodyCreate());
		PhysicsServer3D.SoftBodySetMesh(soft, mesh.GetRid());
		PhysicsServer3D.SoftBodySetSpace(soft, space);
		PhysicsServer3D.SoftBodySetShrinkingFactor(soft, .5f);
		Require(Mathf.IsEqualApprox(PhysicsServer3D.SoftBodyGetShrinkingFactor(soft), .5f), "Shrinking factor API failed");
		await Frames(120);
		var bounds = PhysicsServer3D.SoftBodyGetBounds(soft);
		Require(bounds.Size.X > .8f && bounds.Size.X < 1.2f && bounds.Size.Z > .8f && bounds.Size.Z < 1.2f, "Soft body did not shrink: " + bounds);
		PhysicsServer3D.SoftBodySetMesh(soft, default);
		Require(PhysicsServer3D.SoftBodyGetBounds(soft).Size == Vector3.Zero, "Clearing the mesh retained particles");
		PhysicsServer3D.SoftBodySetMesh(soft, mesh.GetRid());
		await Frames();
		Require(PhysicsServer3D.SoftBodyGetBounds(soft).Size.IsFinite(), "Live mesh replacement diverged");
	}
	private async Task SoftBodyNode()
	{
		using var mesh = new PlaneMesh { Size = new Vector2(2, 2), SubdivideWidth = 3, SubdivideDepth = 3 };
		var node = new SoftBody3D { Mesh = mesh, Position = new Vector3(0, 3, 0) };
		AddChild(node);
		node.SetPointPinned(0, true);
		await Frames(90);
		Require(PhysicsServer3D.SoftBodyIsPointPinned(node.GetPhysicsRid(), 0), "Scene soft body did not pin");
		var bounds = PhysicsServer3D.SoftBodyGetBounds(node.GetPhysicsRid());
		Require(bounds.Size.IsFinite() && bounds.Size.Y > .1f, "Scene soft body did not deform");
		node.QueueFree();
		await Frames();
	}
	private async Task PinClamp()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere(.5f)); PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		PhysicsServer3D.BodySetParam(body, PhysicsServer3D.BodyParameter.GravityScale, 0);
		var joint = Own(PhysicsServer3D.JointCreate()); PhysicsServer3D.JointMakePin(joint, body, Vector3.Zero, default, Vector3.Zero);
		PhysicsServer3D.PinJointSetParam(joint, PhysicsServer3D.PinJointParam.ImpulseClamp, .0001f);
		PhysicsServer3D.BodyApplyCentralImpulse(body, new Vector3(1, 0, 0));
		await Frames(60);
		Require(PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D().Origin.X > .5f, "Pin ignored its finite impulse clamp");
	}
	private async Task WideCone()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere(.5f)); PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		PhysicsServer3D.BodySetParam(body, PhysicsServer3D.BodyParameter.GravityScale, 0);
		var initial = new Basis(Vector3.Forward, Mathf.DegToRad(100));
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.Transform, new Transform3D(initial, Vector3.Zero));
		var joint = Own(PhysicsServer3D.JointCreate());
		PhysicsServer3D.JointMakeConeTwist(joint, body, Transform3D.Identity, default, Transform3D.Identity);
		PhysicsServer3D.ConeTwistJointSetParam(joint, PhysicsServer3D.ConeTwistJointParam.SwingSpan, Mathf.DegToRad(120));
		await Frames(60);
		var rotation = PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D().Basis.GetRotationQuaternion();
		Require(rotation.AngleTo(initial.GetRotationQuaternion()) < .03f, "Cone was clamped to 90 degrees");
	}
	private async Task SoftBody(bool pinned)
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var floor = Own(PhysicsServer3D.BoxShapeCreate()); PhysicsServer3D.ShapeSetData(floor, new Vector3(10, 1, 10));
		Body(space, floor, new Vector3(0, -1, 0));
		var mesh = new ArrayMesh(); var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
		arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[] { new(-1, 0, -1), new(1, 0, -1), new(0, 0, 1) };
		arrays[(int)Mesh.ArrayType.Index] = new int[] { 0, 1, 2 };
		mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
		var soft = Own(PhysicsServer3D.SoftBodyCreate());
		if (pinned) PhysicsServer3D.SoftBodyPinPoint(soft, 0, true);
		PhysicsServer3D.SoftBodySetMesh(soft, mesh.GetRid());
		PhysicsServer3D.SoftBodySetTransform(soft, new Transform3D(Basis.Identity, new Vector3(0, 2, 0)));
		PhysicsServer3D.SoftBodySetSpace(soft, space);
		PhysicsServer3D.SoftBodySetTotalMass(soft, 2);
		PhysicsServer3D.SoftBodySetSimulationPrecision(soft, 8);
		await Frames(120);
		var a = PhysicsServer3D.SoftBodyGetPointGlobalPosition(soft, 0);
		var b = PhysicsServer3D.SoftBodyGetPointGlobalPosition(soft, 1);
		Require(a.IsFinite() && b.IsFinite(), "Soft body diverged");
		if (pinned)
		{
			Require(a.DistanceTo(new Vector3(-1, 2, -1)) < 0.01f, "Pinned soft-body vertex moved");
			Require(b.DistanceTo(new Vector3(1, 2, -1)) > .1f && b.Y >= -0.03f, "Unpinned vertex did not deform or passed through floor: " + a + " / " + b);
			Require(Mathf.Abs(a.DistanceTo(b) - 2) < .2f, "Soft-body edge constraint lost its rest length");
			PhysicsServer3D.SoftBodyRemoveAllPinnedPoints(soft);
			Require(!PhysicsServer3D.SoftBodyIsPointPinned(soft, 0), "Soft body failed to unpin");
		}
		else Require(a.Y >= -0.03f && a.Y < .1f && b.Y >= -.03f && b.Y < .1f, "Soft-body particles failed floor contact: " + a + " / " + b);
		Require(PhysicsServer3D.SoftBodyGetBounds(soft).HasPoint(a), "Soft-body bounds omit a particle");
		Release(space); Require(!PhysicsServer3D.SoftBodyGetSpace(soft).IsValid, "Soft-body space teardown left a dangling world");
		Release(soft); mesh.Dispose();
	}
	private void SeparationRay()
	{
		var space = Space(); var floorShape = Own(PhysicsServer3D.BoxShapeCreate());
		PhysicsServer3D.ShapeSetData(floorShape, new Vector3(10, 1, 10)); Body(space, floorShape, new Vector3(0, -1, 0));
		var ray = Own(PhysicsServer3D.SeparationRayShapeCreate());
		PhysicsServer3D.ShapeSetData(ray, new Godot.Collections.Dictionary { ["length"] = 2f, ["slide_on_slope"] = false });
		var body = Body(space, ray);
		PhysicsServer3D.BodySetShapeTransform(body, 0, new Transform3D(new Basis(Vector3.Right, Mathf.Pi / 2), Vector3.Zero));
		var query = new PhysicsTestMotionParameters3D { From = new Transform3D(Basis.Identity, Vector3.Up), Motion = Vector3.Zero, RecoveryAsCollision = true };
		var result = new PhysicsTestMotionResult3D();
		Require(PhysicsServer3D.BodyTestMotion(body, query, result), "Separation ray did not recover from the floor");
		Require(Mathf.Abs(result.GetTravel().Y - 1) < 0.02f, "Separation ray did not preserve its full length");
		Require(result.GetCollisionNormal().Y > 0.99f, "Separation ray normal is not aligned with its axis");
	}
	private async Task ConcaveArea()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var mesh = Own(PhysicsServer3D.ConcavePolygonShapeCreate());
		PhysicsServer3D.ShapeSetData(mesh, new Godot.Collections.Dictionary { ["faces"] = new Vector3[] { new(-3, 0, -3), new(3, 0, -3), new(0, 0, 3) }, ["backface_collision"] = false });
		var body = Body(space, mesh);
		var area = Own(PhysicsServer3D.AreaCreate()); PhysicsServer3D.AreaAddShape(area, Sphere());
		PhysicsServer3D.AreaSetTransform(area, new Transform3D(Basis.Identity, new Vector3(0, .5f, 0)));
		var events = new List<int>();
		PhysicsServer3D.AreaSetMonitorCallback(area, Callable.From<int, Rid, ulong, int, int>((status, rid, id, other, local) => events.Add(status)));
		PhysicsServer3D.AreaSetSpace(area, space);
		await Frames(); Require(events.Contains(0), "Area failed to detect a concave visitor");
		events.Clear(); PhysicsServer3D.BodySetSpace(body, default);
		await Frames(); Require(events.Contains(1), "Concave visitor detach lost its exit event");
		// Positive groups override category masks, including category zero, which
		// the native tree's category filter normally excludes.
		PhysicsServer3D.Singleton.Call("object_set_collision_filter", body, 0UL, 0UL, 7);
		PhysicsServer3D.Singleton.Call("object_set_collision_filter", area, 0UL, 0UL, 7);
		events.Clear(); PhysicsServer3D.BodySetSpace(body, space);
		await Frames(); Require(events.Contains(0), "Grouped category-zero concave visitor was filtered out");
		events.Clear(); PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(100, 0, 0)));
		await Frames(); Require(events.Contains(1), "Moving concave visitor lost its exit event");
	}
	private void DenseMeshContacts()
	{
		var space = Space(); var mesh = Own(PhysicsServer3D.ConcavePolygonShapeCreate());
		var faces = new List<Vector3>();
		for (int z = 0; z < 64; z++) for (int x = 0; x < 64; x++)
		{
			faces.AddRange(new Vector3[] { new(x, 0, z), new(x + 1, 0, z), new(x, 0, z + 1),
				new(x + 1, 0, z), new(x + 1, 0, z + 1), new(x, 0, z + 1) });
		}
		PhysicsServer3D.ShapeSetData(mesh, new Godot.Collections.Dictionary { ["faces"] = faces.ToArray(), ["backface_collision"] = false });
		var body = Body(space, mesh);
		var pose = new Transform3D(new Basis(Vector3.Right, .31f).Scaled(new Vector3(2, 1, 3)), new Vector3(10, 4, -20));
		PhysicsServer3D.BodySetShapeTransform(body, 0, pose);
		var normal = pose.Basis.Inverse().Transposed() * Vector3.Up;
		normal = normal.Normalized();
		var sphere = Sphere();
		foreach (var local in new Vector3[] { new(.2f, 0, .2f), new(31.2f, 0, 32.3f), new(63.7f, 0, 63.7f) })
		{
			var point = pose * local;
			var query = new PhysicsShapeQueryParameters3D { ShapeRid = sphere, Transform = new Transform3D(Basis.Identity, point + normal * .5f) };
			var contacts = PhysicsServer3D.SpaceGetDirectState(space).CollideShape(query);
			Require(contacts.Count >= 2, "Dense transformed mesh lost local contacts at " + local);
			float deepest = 0;
			for (int i = 0; i + 1 < contacts.Count; i += 2) deepest = Mathf.Max(deepest, contacts[i].DistanceTo(contacts[i + 1]));
			Require(deepest > .2f, "Dense mesh contacts lost penetration depth");
			query.Transform = new Transform3D(Basis.Identity, point + normal * 3);
			Require(PhysicsServer3D.SpaceGetDirectState(space).CollideShape(query).Count == 0, "Dense mesh returned a distant contact");
		}
	}
	private void ContactDepth()
	{
		var space = Space(); var shape = Sphere(); Body(space, shape);
		var query = new PhysicsShapeQueryParameters3D { ShapeRid = shape, Transform = new Transform3D(Basis.Identity, new Vector3(0, 1.5f, 0)) };
		var contacts = PhysicsServer3D.SpaceGetDirectState(space).CollideShape(query);
		Require(contacts.Count >= 2, "Missing contact pair");
		Require(Mathf.Abs(contacts[0].DistanceTo(contacts[1]) - 0.5f) < 0.01f, "Contact pair has no penetration depth");
		Require(contacts[0].Y < contacts[1].Y, "Contact witnesses have reversed ownership");
	}
	private void PenetrationRecovery()
	{
		var space = Space(); var floorShape = Own(PhysicsServer3D.BoxShapeCreate());
		PhysicsServer3D.ShapeSetData(floorShape, new Vector3(10, 1, 10));
		var floor = Body(space, floorShape, new Vector3(0, -1, 0));
		PhysicsServer3D.BodySetState(floor, PhysicsServer3D.BodyState.LinearVelocity, new Vector3(3, 0, 0));
		var body = Body(space, Sphere(), new Vector3(0, 0.75f, 0));
		var query = new PhysicsTestMotionParameters3D { From = new Transform3D(Basis.Identity, new Vector3(0, 0.75f, 0)), Motion = Vector3.Zero, RecoveryAsCollision = true, Margin = 0.001f };
		var result = new PhysicsTestMotionResult3D();
		Require(PhysicsServer3D.BodyTestMotion(body, query, result), "Initial penetration was ignored");
		Require(result.GetTravel().Y >= 0.249f && result.GetTravel().Y < 0.27f, "Recovery does not separate the shapes: " + result.GetTravel());
		Require(result.GetCollisionNormal().Y > 0.99f && result.GetCollisionDepth() > 0.24f, "Recovery normal/depth is wrong");
		Require(Mathf.Abs(result.GetColliderVelocity().X - 3) < 0.01f, "Platform velocity lost in recovery contact");
		query.From = new Transform3D(Basis.Identity, query.From.Origin + result.GetTravel());
		query.Motion = new Vector3(2, 0, 0); query.RecoveryAsCollision = false;
		Require(!PhysicsServer3D.BodyTestMotion(body, query, result), "Resting contact blocked tangential motion");
		Require(Mathf.Abs(result.GetTravel().X - 2) < 0.01f, "Tangential travel was truncated");
	}
	private async Task SixDof(string mode)
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere(0.5f));
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		PhysicsServer3D.BodySetParam(body, PhysicsServer3D.BodyParameter.GravityScale, 0);
		var joint = Own(PhysicsServer3D.JointCreate());
		PhysicsServer3D.JointMakeGeneric6Dof(joint, body, Transform3D.Identity, default, Transform3D.Identity);
		Require(PhysicsServer3D.JointGetType(joint) == PhysicsServer3D.JointType.Type6Dof, "Missing 6DOF joint type");
		if (mode == "lock")
		{
			PhysicsServer3D.BodyApplyCentralImpulse(body, new Vector3(2, 3, 4));
			PhysicsServer3D.BodyApplyTorqueImpulse(body, new Vector3(1, 2, 3));
		}
		else
		{
			PhysicsServer3D.Generic6DofJointSetFlag(joint, Vector3.Axis.X, PhysicsServer3D.G6DofJointAxisFlag.EnableLinearLimit, false);
			if (mode == "free") PhysicsServer3D.BodyApplyCentralImpulse(body, new Vector3(2, 3, 4));
			if (mode == "motor")
			{
				PhysicsServer3D.Generic6DofJointSetFlag(joint, Vector3.Axis.X, PhysicsServer3D.G6DofJointAxisFlag.EnableLinearMotor, true);
				PhysicsServer3D.Generic6DofJointSetParam(joint, Vector3.Axis.X, PhysicsServer3D.G6DofJointAxisParam.LinearMotorTargetVelocity, 2);
				PhysicsServer3D.Generic6DofJointSetParam(joint, Vector3.Axis.X, PhysicsServer3D.G6DofJointAxisParam.LinearDriveForceLimit, 20);
			}
			if (mode == "spring")
			{
				PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(2, 0, 0)));
				PhysicsServer3D.Generic6DofJointSetFlag(joint, Vector3.Axis.X, PhysicsServer3D.G6DofJointAxisFlag.EnableLinearSpring, true);
				PhysicsServer3D.Generic6DofJointSetParam(joint, Vector3.Axis.X, PhysicsServer3D.G6DofJointAxisParam.LinearSpringStiffness, 80);
				PhysicsServer3D.Generic6DofJointSetParam(joint, Vector3.Axis.X, PhysicsServer3D.G6DofJointAxisParam.LinearSpringDamping, 15);
			}
		}
		await Frames(90);
		var pose = PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D();
		Require(Mathf.Abs(pose.Origin.Y) < 0.05f && Mathf.Abs(pose.Origin.Z) < 0.05f, "6DOF leaked motion onto locked axes: " + pose.Origin);
		if (mode == "lock" || mode == "spring") Require(pose.Origin.Length() < 0.1f, "6DOF failed to constrain position: " + pose.Origin);
		else Require(Mathf.Abs(pose.Origin.X) > 1, "6DOF free/motor axis did not move: " + pose.Origin);
		Require(pose.Basis.GetRotationQuaternion().GetAngle() < 0.1f, "6DOF angular lock failed");
	}
	private void AffineShapes()
	{
		var space = Space();
		var shape = Own(PhysicsServer3D.BoxShapeCreate());
		PhysicsServer3D.ShapeSetData(shape, Vector3.One);
		var body = Body(space, shape);
		var basis = Basis.Identity.Scaled(new Vector3(3, 2, 1));
		PhysicsServer3D.BodySetShapeTransform(body, 0, new Transform3D(basis, new Vector3(5, 0, 0)));
		var hit = Ray(space, new Vector3(7, 5, 0), new Vector3(7, -5, 0));
		Require(hit.Count > 0 && Mathf.Abs(hit["position"].AsVector3().Y - 2) < 0.02f, "Scaled box lost its affine geometry");
		var bodyTransform = new Transform3D(Basis.Identity.Scaled(new Vector3(2, 1, 1)), Vector3.Zero);
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.Transform, bodyTransform);
		hit = Ray(space, new Vector3(15, 5, 0), new Vector3(15, -5, 0));
		Require(hit.Count > 0, "Body scale did not rebuild shapes and their offsets");
		Require(PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D().Basis.IsEqualApprox(bodyTransform.Basis), "Body state lost scale");
		var query = new PhysicsShapeQueryParameters3D { ShapeRid = shape, Transform = new Transform3D(Basis.Identity.Scaled(new Vector3(2, 1, 1)), new Vector3(17, 0, 0)) };
		Require(PhysicsServer3D.SpaceGetDirectState(space).IntersectShape(query).Count > 0, "Query and simulation disagree about body scale");
	}
	private void HeightmapTransform()
	{
		var space = Space(); var shape = Own(PhysicsServer3D.HeightmapShapeCreate());
		PhysicsServer3D.ShapeSetData(shape, new Godot.Collections.Dictionary { ["width"] = 3, ["depth"] = 3, ["heights"] = new float[9] });
		var body = Body(space, shape);
		var pose = new Transform3D(Basis.Identity.Rotated(Vector3.Right, 0.3f).Scaled(new Vector3(2, 1, 3)), new Vector3(10, 4, 2));
		PhysicsServer3D.BodySetShapeTransform(body, 0, pose);
		var point = pose * new Vector3(-0.75f, 0, -0.6f);
		var hit = Ray(space, point + Vector3.Up * 10, point - Vector3.Up * 10);
		Require(hit.Count > 0 && hit["position"].AsVector3().DistanceTo(point) < 0.03f, "Heightmap lost its centered grid or local pose");
		var normal = (pose.Basis.Inverse().Transposed() * Vector3.Up).Normalized();
		var query = new PhysicsShapeQueryParameters3D { ShapeRid = Sphere(), Transform = new Transform3D(Basis.Identity, point + normal * .5f) };
		Require(PhysicsServer3D.SpaceGetDirectState(space).CollideShape(query).Count >= 2, "Heightmap cell query lost centered transformed contacts");
	}
	private void LiveFilter()
	{
		var space = Space(); var body = Body(space, Sphere());
		PhysicsServer3D.BodySetCollisionLayer(body, 2);
		var query = PhysicsRayQueryParameters3D.Create(new Vector3(0, 3, 0), new Vector3(0, -3, 0), 1);
		Require(PhysicsServer3D.SpaceGetDirectState(space).IntersectRay(query).Count == 0, "Collision layer update ignored");
		query.CollisionMask = 2;
		Require(PhysicsServer3D.SpaceGetDirectState(space).IntersectRay(query).Count > 0, "New collision layer missing");
	}
	private async Task AreaLifecycle()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var shape = Sphere(); var body = Body(space, shape);
		PhysicsServer3D.BodyAddShape(body, shape, new Transform3D(Basis.Identity, new Vector3(10, 0, 0)));
		var area = Own(PhysicsServer3D.AreaCreate());
		PhysicsServer3D.AreaAddShape(area, shape);
		PhysicsServer3D.AreaAddShape(area, shape, new Transform3D(Basis.Identity, new Vector3(10, 0, 0)));
		var events = new List<(int status, int other, int local)>();
		PhysicsServer3D.AreaSetMonitorCallback(area, Callable.From<int, Rid, ulong, int, int>(
			(status, rid, id, other, local) => events.Add((status, other, local))));
		PhysicsServer3D.AreaSetSpace(area, space);
		await Frames();
		Require(events.Contains((0, 0, 0)) && events.Contains((0, 1, 1)), "Area lost compound shape events");
		events.Clear();
		PhysicsServer3D.BodySetSpace(body, default);
		await Frames();
		Require(events.Contains((1, 0, 0)) && events.Contains((1, 1, 1)), "Detached body left stale area overlaps");
		events.Clear();
		PhysicsServer3D.BodySetSpace(body, space);
		await Frames();
		Require(events.Count == 2, "Reattached body did not reenter area");
		events.Clear();
		PhysicsServer3D.BodySetShapeDisabled(body, 1, true);
		await Frames();
		Require(events.Count == 1 && events.Contains((1, 1, 1)), "Disabled shape did not exit area");
		PhysicsServer3D.BodySetShapeDisabled(body, 1, false);
		await Frames();
		events.Clear();
		PhysicsServer3D.BodyRemoveShape(body, 0);
		await Frames();
		Require(events.Count == 3 && events.Contains((1, 0, 0)) && events.Contains((1, 1, 1)) && events.Contains((0, 0, 1)), "Area events did not follow shape reindexing");
		events.Clear();
		Release(body);
		await Frames();
		Require(events.Count == 1 && events.Contains((1, 0, 1)), "Freed body did not exit area");
	}
	private async Task JointSimulation()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere(), new Vector3(0, 3, 0));
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		var joint = Own(PhysicsServer3D.JointCreate());
		PhysicsServer3D.JointMakePin(joint, body, Vector3.Zero, default, new Vector3(0, 3, 0));
		await Frames(30);
		Require(PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D().Origin.Y > 2.5f, "World pin did not constrain body");
		PhysicsServer3D.BodySetSpace(body, default);
		PhysicsServer3D.BodySetSpace(body, space);
		await Frames(30);
		Require(PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D().Origin.Y > 2.5f, "Pin did not recover after space reattachment");
	}
	private async Task ConeTwist(bool twist)
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere());
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		PhysicsServer3D.BodySetParam(body, PhysicsServer3D.BodyParameter.GravityScale, 0f);
		var joint = Own(PhysicsServer3D.JointCreate());
		PhysicsServer3D.JointMakeConeTwist(joint, body, Transform3D.Identity, default, Transform3D.Identity);
		Require(PhysicsServer3D.JointGetType(joint) == PhysicsServer3D.JointType.ConeTwist, "Missing cone-twist joint");
		PhysicsServer3D.ConeTwistJointSetParam(joint, PhysicsServer3D.ConeTwistJointParam.SwingSpan, .25f);
		PhysicsServer3D.ConeTwistJointSetParam(joint, PhysicsServer3D.ConeTwistJointParam.TwistSpan, .25f);
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.AngularVelocity, twist ? new Vector3(3, 0, 0) : new Vector3(0, 3, 0));
		float maximum = 0;
		for (int i = 0; i < 120; ++i)
		{
			await Frames(1);
			var transform = PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.Transform).AsTransform3D();
			maximum = Math.Max(maximum, transform.Basis.GetRotationQuaternion().GetAngle());
			Require(transform.Origin.Length() < .05f, "Cone-twist failed to hold anchors");
		}
		Require(maximum > .05f && maximum < .4f, $"Cone-twist wrong axis or limit: {maximum}");
		// Limits must survive native joint recreation, and can be disabled for free swing.
		PhysicsServer3D.BodySetSpace(body, default); PhysicsServer3D.BodySetSpace(body, space);
		Require(Math.Abs(PhysicsServer3D.ConeTwistJointGetParam(joint, PhysicsServer3D.ConeTwistJointParam.TwistSpan) - .25f) < .001f, "Joint settings lost");
	}
	private async Task PinRotation()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere());
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		PhysicsServer3D.BodySetParam(body, PhysicsServer3D.BodyParameter.GravityScale, 0f);
		PhysicsServer3D.BodySetParam(body, PhysicsServer3D.BodyParameter.AngularDamp, 0f);
		var joint = Own(PhysicsServer3D.JointCreate());
		PhysicsServer3D.JointMakePin(joint, body, Vector3.Zero, default, Vector3.Zero);
		PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.AngularVelocity, new Vector3(2, 0, 0));
		await Frames(60);
		Require(PhysicsServer3D.BodyGetState(body, PhysicsServer3D.BodyState.AngularVelocity).AsVector3().X > 1.5f, "Pin joint incorrectly constrains rotation");
	}
	private async Task CallbackFree()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere());
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		bool called = false;
		PhysicsServer3D.BodySetStateSyncCallback(body, Callable.From<PhysicsDirectBodyState3D>(state =>
		{
			called = true;
			Release(body);
		}));
		await Frames();
		Require(called, "Body callback never ran");
	}
	private async Task SpaceCallbackFree()
	{
		var space = Space(); PhysicsServer3D.SpaceSetActive(space, true);
		var body = Body(space, Sphere());
		PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Rigid);
		bool called = false;
		PhysicsServer3D.BodySetStateSyncCallback(body, Callable.From<PhysicsDirectBodyState3D>(state =>
		{
			if (!called) { called = true; PhysicsServer3D.SpaceSetActive(space, false); Release(space); }
		}));
		await Frames();
		Require(called && !PhysicsServer3D.BodyGetSpace(body).IsValid, "Callback did not release its space safely");
	}
	private async Task NativeExplosions()
	{
		var space3 = Space();
		var shape3 = Sphere(.5f);
		var bodies3 = new[] { Body(space3, shape3, new Vector3(2, 0, 0)), Body(space3, shape3, new Vector3(-2, 0, 0)) };
		PhysicsServer3D.SpaceSetActive(space3, true);
		for (int i = 0; i < 2; ++i)
		{
			PhysicsServer3D.BodySetMode(bodies3[i], PhysicsServer3D.BodyMode.Rigid);
			PhysicsServer3D.BodySetParam(bodies3[i], PhysicsServer3D.BodyParameter.GravityScale, 0f);
			PhysicsServer3D.BodySetCollisionLayer(bodies3[i], (uint)(1 << i));
		}
		var space2 = PhysicsServer2D.SpaceCreate();
		var shape2 = PhysicsServer2D.CircleShapeCreate();
		var bodies2 = new[] { PhysicsServer2D.BodyCreate(), PhysicsServer2D.BodyCreate() };
		try
		{
			PhysicsServer2D.SpaceSetActive(space2, true);
			PhysicsServer2D.ShapeSetData(shape2, 10f);
			for (int i = 0; i < 2; ++i)
			{
				PhysicsServer2D.BodySetMode(bodies2[i], PhysicsServer2D.BodyMode.Rigid);
				PhysicsServer2D.BodyAddShape(bodies2[i], shape2);
				PhysicsServer2D.BodySetParam(bodies2[i], PhysicsServer2D.BodyParameter.GravityScale, 0f);
				PhysicsServer2D.BodySetCollisionLayer(bodies2[i], (uint)(1 << i));
				PhysicsServer2D.BodySetState(bodies2[i], PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(i == 0 ? 50 : -50, 0)));
				PhysicsServer2D.BodySetSpace(bodies2[i], space2);
			}
			await Frames(2);
			Require(PhysicsServer2D.Singleton.HasMethod("space_explode") && PhysicsServer3D.Singleton.HasMethod("space_explode"), "Native explosion API missing");
			Box2D.SpaceExplode(space2, Vector2.Zero, 100f, 50f, 10f, 1);
			Box3D.SpaceExplode(space3, Vector3.Zero, 4f, 2f, 10f, 1);
			await Frames(2);
			Require(PhysicsServer2D.BodyGetDirectState(bodies2[0]).LinearVelocity.X > 1, "2D explosion has no outward impulse");
			Require(PhysicsServer3D.BodyGetDirectState(bodies3[0]).LinearVelocity.X > .1f, "3D explosion has no outward impulse");
			Require(PhysicsServer2D.BodyGetDirectState(bodies2[1]).LinearVelocity.Length() < .01f, "2D explosion ignored mask");
			Require(PhysicsServer3D.BodyGetDirectState(bodies3[1]).LinearVelocity.Length() < .01f, "3D explosion ignored mask");
		}
		finally
		{
			foreach (var body in bodies2) PhysicsServer2D.FreeRid(body);
			PhysicsServer2D.FreeRid(shape2); PhysicsServer2D.FreeRid(space2);
		}
	}
	private async Task Box2DCustomIntegrator()
	{
		var space = PhysicsServer2D.SpaceCreate();
		var shape = PhysicsServer2D.CircleShapeCreate();
		var body = PhysicsServer2D.BodyCreate();
		try
		{
			PhysicsServer2D.SpaceSetActive(space, true);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.Gravity, 980f);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.GravityVector, Vector2.Down);
			PhysicsServer2D.ShapeSetData(shape, 10f);
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Rigid);
			PhysicsServer2D.BodyAddShape(body, shape);
			PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.LinearDamp, 4f);
			PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.AngularDamp, 4f);
			PhysicsServer2D.BodySetOmitForceIntegration(body, true);
			Require(PhysicsServer2D.BodyIsOmittingForceIntegration(body), "Custom integration setting ignored");
			PhysicsServer2D.BodySetSpace(body, space);
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, new Vector2(60, 0));
			PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.AngularVelocity, 2f);
			await Frames(20);
			var state = PhysicsServer2D.BodyGetDirectState(body);
			Require(state.LinearVelocity.DistanceTo(new Vector2(60, 0)) < .1f, "Custom body received default gravity/damping");
			Require(Math.Abs(state.AngularVelocity - 2) < .01f, "Custom body received angular damping");
			Require(state.TotalGravity.Y > 900 && state.TotalLinearDamp >= 4, $"Custom integrator effective forces: gravity={state.TotalGravity}, damping={state.TotalLinearDamp}");
			state.IntegrateForces();
			Require(state.LinearVelocity.Y > 10 && state.LinearVelocity.X < 60, "Explicit force integration is ineffective");
			PhysicsServer2D.BodySetOmitForceIntegration(body, false);
			Require(!PhysicsServer2D.BodyIsOmittingForceIntegration(body), "Custom integration could not be disabled");
			await Frames(10);
			Require(state.LinearVelocity.Y > 40, "Standard integration did not resume");
		}
		finally { PhysicsServer2D.FreeRid(body); PhysicsServer2D.FreeRid(shape); PhysicsServer2D.FreeRid(space); }
	}
	private async Task Box2DAreaGravity()
	{
		var space = PhysicsServer2D.SpaceCreate();
		var areaShape = PhysicsServer2D.CircleShapeCreate();
		var shape = PhysicsServer2D.CircleShapeCreate();
		var area = PhysicsServer2D.AreaCreate();
		var bodies = new[] { PhysicsServer2D.BodyCreate(), PhysicsServer2D.BodyCreate() };
		try
		{
			PhysicsServer2D.SpaceSetActive(space, true);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.Gravity, 980f);
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.GravityVector, Vector2.Down);
			PhysicsServer2D.ShapeSetData(areaShape, 500f);
			PhysicsServer2D.ShapeSetData(shape, 10f);
			PhysicsServer2D.AreaAddShape(area, areaShape);
			PhysicsServer2D.AreaSetParam(area, PhysicsServer2D.AreaParameter.GravityOverrideMode, (int)PhysicsServer2D.AreaSpaceOverrideMode.Replace);
			PhysicsServer2D.AreaSetParam(area, PhysicsServer2D.AreaParameter.Gravity, 120f);
			PhysicsServer2D.AreaSetParam(area, PhysicsServer2D.AreaParameter.GravityVector, Vector2.Down);
			PhysicsServer2D.AreaSetSpace(area, space);
			for (int i = 0; i < bodies.Length; ++i)
			{
				var body = bodies[i];
				PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Rigid);
				PhysicsServer2D.BodyAddShape(body, shape);
				PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.Mass, i == 0 ? 1f : 4f);
				PhysicsServer2D.BodySetParam(body, PhysicsServer2D.BodyParameter.GravityScale, 1.5f);
				PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(i * 100, 0)));
				PhysicsServer2D.BodySetSpace(body, space);
			}
			await Frames(5);
			foreach (var body in bodies) PhysicsServer2D.BodySetState(body, PhysicsServer2D.BodyState.LinearVelocity, Vector2.Zero);
			await Frames(20);
			var first = PhysicsServer2D.BodyGetDirectState(bodies[0]);
			var second = PhysicsServer2D.BodyGetDirectState(bodies[1]);
			Require(Math.Abs(first.LinearVelocity.Y - second.LinearVelocity.Y) < .2f, $"Area gravity depends on body mass: velocities={first.LinearVelocity}, {second.LinearVelocity}; gravity={first.TotalGravity}; inverse masses={first.InverseMass}, {second.InverseMass}");
			Require(Math.Abs(first.TotalGravity.Y - 180) < .1f, $"Area gravity/scale state is incorrect: {first.TotalGravity}");
			PhysicsServer2D.BodySetState(bodies[0], PhysicsServer2D.BodyState.Transform, new Transform2D(0, new Vector2(2000, 0)));
			await Frames(5);
			Require(first.TotalGravity.Y > 1400, "World gravity was not restored after area exit");
			PhysicsServer2D.AreaSetParam(space, PhysicsServer2D.AreaParameter.LinearDamp, 3f);
			await Frames(3);
			Require(Math.Abs(first.TotalLinearDamp - 3) < .01f, "Live world damping did not reach existing bodies");
		}
		finally
		{
			foreach (var body in bodies) PhysicsServer2D.FreeRid(body);
			PhysicsServer2D.FreeRid(area); PhysicsServer2D.FreeRid(shape); PhysicsServer2D.FreeRid(areaShape); PhysicsServer2D.FreeRid(space);
		}
	}
	private void Box2DLifecycle()
	{
		var space = PhysicsServer2D.SpaceCreate();
		var shape = PhysicsServer2D.CircleShapeCreate();
		var body = PhysicsServer2D.BodyCreate();
		try
		{
			PhysicsServer2D.ShapeSetData(shape, 10f);
			PhysicsServer2D.BodySetMode(body, PhysicsServer2D.BodyMode.Static);
			PhysicsServer2D.BodyAddShape(body, shape);
			PhysicsServer2D.BodySetSpace(body, space);
			var state = PhysicsServer2D.SpaceGetDirectState(space);
			var query = PhysicsRayQueryParameters2D.Create(new Vector2(15, -30), new Vector2(15, 30));
			Require(state.IntersectRay(query).Count == 0, "2D initial radius incorrect");
			PhysicsServer2D.ShapeSetData(shape, 20f);
			Require(state.IntersectRay(query).Count > 0, "2D live radius update ignored");
			PhysicsServer2D.BodySetCollisionLayer(body, 2);
			query.CollisionMask = 1;
			Require(state.IntersectRay(query).Count == 0, "2D live collision layer ignored");
			query.CollisionMask = 2;
			Require(state.IntersectRay(query).Count > 0, "2D new collision layer missing");
			PhysicsServer2D.BodySetSpace(body, default);
			PhysicsServer2D.BodySetSpace(body, space);
			Require(state.IntersectRay(query).Count > 0, "2D reattachment failed");
			for (int i = 1; i <= 32; ++i)
				PhysicsServer2D.BodyAddShape(body, shape, new Transform2D(0, new Vector2(i * 100, 0)));
			query.From = new Vector2(3200, -40); query.To = new Vector2(3200, 40);
			Require(state.IntersectRay(query)["shape"].AsInt32() == 32, "2D shape pointer stale after vector growth");
			PhysicsServer2D.BodyRemoveShape(body, 0);
			Require(state.IntersectRay(query)["shape"].AsInt32() == 31, "2D shape index stale after vector move");
			PhysicsServer2D.ShapeSetData(shape, 30f);
			query.From = new Vector2(3225, -40); query.To = new Vector2(3225, 40);
			Require(state.IntersectRay(query).Count > 0, "2D shared ownership lost on removal");
			var replacement = PhysicsServer2D.CircleShapeCreate();
			try
			{
				PhysicsServer2D.ShapeSetData(replacement, 4f);
				PhysicsServer2D.BodySetShape(body, 31, replacement);
				Require(state.IntersectRay(query).Count == 0, "2D replacement kept old geometry");
				PhysicsServer2D.ShapeSetData(replacement, 30f);
				Require(state.IntersectRay(query).Count > 0, "2D replacement lost ownership");
			}
			finally { PhysicsServer2D.FreeRid(replacement); }
			Require(PhysicsServer2D.BodyGetShapeCount(body) == 31, "2D freed replacement left a dangling attachment");
		}
		finally
		{
			PhysicsServer2D.FreeRid(body);
			PhysicsServer2D.FreeRid(shape);
			PhysicsServer2D.FreeRid(space);
		}
	}
	private void ShapeIndex()
	{
		var space = Space(); var shape = Sphere(); var body = Body(space, shape);
		// Force several reallocations of the attachment array.
		for (int i = 1; i <= 32; ++i)
			PhysicsServer3D.BodyAddShape(body, shape, new Transform3D(Basis.Identity, new Vector3(i * 3, 0, 0)));
		var hit = Ray(space, new Vector3(96, 3, 0), new Vector3(96, -3, 0));
		Require(hit.Count > 0 && hit["shape"].AsInt32() == 32, "Ray lost compound shape index");
		var query = new PhysicsShapeQueryParameters3D { ShapeRid = shape, Transform = new Transform3D(Basis.Identity, new Vector3(96, 0, 0)) };
		var hits = PhysicsServer3D.SpaceGetDirectState(space).IntersectShape(query);
		Require(hits.Count == 1 && hits[0]["shape"].AsInt32() == 32, "Overlap lost compound shape index");
		PhysicsServer3D.BodyRemoveShape(body, 0);
		hit = Ray(space, new Vector3(96, 3, 0), new Vector3(96, -3, 0));
		Require(hit["shape"].AsInt32() == 31, "Shape index stale after removal");
	}
	private void ShapeUpdate()
	{
		var space = Space(); var shape = Sphere(); var body = Body(space, shape);
		PhysicsServer3D.BodyAddShape(body, shape, new Transform3D(Basis.Identity, new Vector3(10, 0, 0)));
		PhysicsServer3D.ShapeSetData(shape, 2f);
		Require(Ray(space, new Vector3(1.5f, 3, 0), new Vector3(1.5f, -3, 0)).Count > 0, "Live shape did not resize");
		PhysicsServer3D.BodyRemoveShape(body, 0);
		PhysicsServer3D.ShapeSetData(shape, 3f);
		Require(Ray(space, new Vector3(12.5f, 4, 0), new Vector3(12.5f, -4, 0)).Count > 0, "Repeated shape owner lost after removal");
	}
	private void ShapeFree()
	{
		var space = Space(); var shape = Sphere(); var body = Body(space, shape);
		var area = Own(PhysicsServer3D.AreaCreate());
		PhysicsServer3D.AreaAddShape(area, shape); PhysicsServer3D.AreaSetSpace(area, space);
		Release(shape);
		Require(PhysicsServer3D.BodyGetShapeCount(body) == 0 && PhysicsServer3D.AreaGetShapeCount(area) == 0, "Freed resource left attached shapes");
	}
	private void SpaceFree()
	{
		var space = Space(); var shape = Sphere(); var body = Body(space, shape);
		var area = Own(PhysicsServer3D.AreaCreate()); PhysicsServer3D.AreaAddShape(area, shape); PhysicsServer3D.AreaSetSpace(area, space);
		Release(space);
		Require(!PhysicsServer3D.BodyGetSpace(body).IsValid && !PhysicsServer3D.AreaGetSpace(area).IsValid, "Freed space left dangling object references");
		var other = Space(); PhysicsServer3D.BodySetSpace(body, other); PhysicsServer3D.AreaSetSpace(area, other);
	}
	private StaticBody3D SlabNode(Node3D parent, Vector3 center, Vector3 size, float pitch = 0)
	{
		var body = new StaticBody3D { Transform = new Transform3D(new Basis(Vector3.Right, pitch), center) };
		body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = size } });
		parent.AddChild(body);
		return body;
	}
	private CharacterBody3D Walker(Node3D parent, Vector3 feet)
	{
		var walker = new CharacterBody3D
		{
			Position = feet, FloorMaxAngle = Mathf.DegToRad(46), FloorSnapLength = 0.4f,
			FloorStopOnSlope = true, FloorBlockOnWall = true,
		};
		walker.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = 0.5f, Height = 1.8f }, Position = new Vector3(0, 0.9f, 0) });
		parent.AddChild(walker);
		return walker;
	}
	private async Task<CharacterBody3D> Walk(Node3D parent, Vector3 feet, Vector3 velocity, int frames)
	{
		var walker = Walker(parent, feet);
		await Frames(2);
		for (int i = 0; i < frames; ++i)
		{
			walker.Velocity = new Vector3(velocity.X, walker.Velocity.Y - 30 * (float)GetPhysicsProcessDeltaTime(), velocity.Z);
			walker.MoveAndSlide();
			await Frames(1);
		}
		return walker;
	}
	private async Task Box3DCharacterSlide()
	{
		// Slide collisions must list the contact that limited the motion first; a resting
		// floor contact ahead of it stalls CharacterBody3D at a ramp foot or a small ledge.
		var failures = new List<string>();
		void Check(bool condition, string message) { if (!condition) failures.Add(message); }
		var world = new Node3D();
		AddChild(world);
		const float rampTop = 2.5f, rampStart = -2, rampEnd = -10;
		float slope = Mathf.Atan2(rampTop, rampStart - rampEnd);
		float run = new Vector2(rampStart - rampEnd, rampTop).Length();
		var rampMid = new Vector3(0, rampTop / 2, (rampStart + rampEnd) / 2) + new Vector3(0, -Mathf.Cos(slope), -Mathf.Sin(slope)) * 0.2f;
		SlabNode(world, new Vector3(0, -0.5f, 0), new Vector3(10, 1, 30));
		var ramp = SlabNode(world, rampMid, new Vector3(4, 0.4f, run), slope);
		var walker = await Walk(world, new Vector3(0, 0, 2), new Vector3(0, 0, -11), 40);
		Check(walker.GlobalPosition.Z < rampStart - 2 && walker.GlobalPosition.Y > 0.5f,
				$"Walker stalled at the ramp foot: {walker.GlobalPosition}");

		var rest = new Transform3D(Basis.Identity, new Vector3(0, 0, rampStart + 0.08f));
		walker.GlobalTransform = rest;
		var query = new PhysicsTestMotionParameters3D { From = rest, Motion = new Vector3(0, 0, -0.2f), Margin = 0.001f, RecoveryAsCollision = true, MaxCollisions = 6 };
		var result = new PhysicsTestMotionResult3D();
		Check(PhysicsServer3D.BodyTestMotion(walker.GetRid(), query, result), "Ramp motion did not collide");
		Check(result.GetCollider(0) == ramp && result.GetCollisionNormal(0).Z > 0.2f,
				$"First collision is not the blocking ramp: {result.GetCollider(0)} {result.GetCollisionNormal(0)}");
		walker.QueueFree();
		world.QueueFree();

		world = new Node3D();
		AddChild(world);
		SlabNode(world, new Vector3(-5, -0.5f, 0), new Vector3(10, 1, 4));
		SlabNode(world, new Vector3(5, -0.486f, 0), new Vector3(10, 1, 4));
		walker = await Walk(world, new Vector3(-3, 0, 0), new Vector3(11, 0, 0), 40);
		Check(walker.GlobalPosition.X > 3 && walker.GlobalPosition.Y > 0.01f,
				$"Walker stalled at a 1.4 cm ledge: {walker.GlobalPosition}");
		world.QueueFree();
		await Frames(1);
		Require(failures.Count == 0, string.Join("; ", failures));
	}
	private void Motion()
	{
		var space = Space(); var shape = Sphere(); var wall = Body(space, shape, new Vector3(5, 0, 0));
		var body = Body(space, shape, new Vector3(0, 10, 0));
		PhysicsServer3D.BodySetShapeDisabled(body, 0, true);
		PhysicsServer3D.BodyAddShape(body, shape);
		var query = new PhysicsTestMotionParameters3D { From = Transform3D.Identity, Motion = new Vector3(10, 0, 0) };
		var result = new PhysicsTestMotionResult3D();
		Require(PhysicsServer3D.BodyTestMotion(body, query, result), "Compound motion missed enabled shape");
		Require(result.GetCollisionLocalShape() == 1, "Motion reports disabled first shape");
		PhysicsServer3D.BodySetShapeDisabled(body, 1, true);
		Require(!PhysicsServer3D.BodyTestMotion(body, query), "Disabled shapes still collide");
	}
	private void RayInside()
	{
		var space = Space(); Body(space, Sphere());
		var hit = Ray(space, Vector3.Zero, new Vector3(0, 3, 0), true);
		Require(hit.Count > 0 && hit["normal"].AsVector3() == Vector3.Zero && hit["position"].AsVector3() == Vector3.Zero, "HitFromInside ignored");
		Require(Ray(space, Vector3.Zero, new Vector3(0, 3, 0)).Count == 0, "Ray unexpectedly hits from inside");
	}
	private void JointLifecycle()
	{
		var space = Space(); var shape = Sphere(); var body = Body(space, shape);
		var joint = Own(PhysicsServer3D.JointCreate());
		PhysicsServer3D.JointMakePin(joint, body, Vector3.Zero, default, Vector3.Zero);
		Require(PhysicsServer3D.JointGetType(joint) == PhysicsServer3D.JointType.Pin, "World-anchored pin is unsupported");
		var other = Body(space, shape, new Vector3(5, 0, 0));
		PhysicsServer3D.JointMakePin(joint, body, Vector3.Zero, other, Vector3.Zero);
		PhysicsServer3D.BodySetSpace(body, default);
		PhysicsServer3D.PinJointSetParam(joint, PhysicsServer3D.PinJointParam.Bias, .2f);
		PhysicsServer3D.BodySetSpace(body, space);
		Release(body);
		PhysicsServer3D.PinJointSetParam(joint, PhysicsServer3D.PinJointParam.Bias, .3f);
		PhysicsServer3D.JointClear(joint);
	}
}
