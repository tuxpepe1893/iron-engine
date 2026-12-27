using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Surface3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var shape = Own(P3.BoxShapeCreate());
		var extents = new Vector3(8, .5f, 2);
		P3.ShapeSetData(shape, extents);
		var floor = Body(space, shape, Vector3.Down * .5f);
		P3.BodyAddShape(floor, shape, new Transform3D(Basis.Identity, Vector3.Down * 10));
		var first = Box3D.BodyGetShapeInstance(floor, 0);
		var belt = Box3D.BodyGetShapeInstance(floor, 1);
		var material = new Box3DSurfaceMaterial(1, .03f, .02f, Vector3.Right * 2, 0xf123456789abcdefUL, 0xab123456U);
		Box3DSurfaceState Read(Box3DShapeInstance instance)
		{
			Require(Box3D.TryGetShapeSurfaceMaterial(instance, out var result), "missing shape surface");
			return result;
		}

		Require(Box3D.TrySetShapeSurfaceMaterial(belt, material), "set attachment surface");
		P3.BodySetParam(floor, P3.BodyParameter.Friction, .75f);
		P3.BodySetParam(floor, P3.BodyParameter.Bounce, .125f);
		Require(Read(first) == new Box3DSurfaceState(new(.75f, .125f), false, true) &&
				Read(belt) == new Box3DSurfaceState(material, true, true), "body defaults leaked into override or sibling");
		Require(!Box3D.TrySetShapeSurfaceMaterial(belt, material with { RollingResistance = -1 }) &&
				!Box3D.TrySetShapeSurfaceMaterial(belt, material with { TangentVelocity = new(float.NaN, 0, 0) }) &&
				Read(belt).Material == material, "invalid change modified live material");

		P3.BodyRemoveShape(floor, 0);
		Require(!Box3D.TryGetShapeSurfaceMaterial(first, out _) && !Box3D.TryClearShapeSurfaceMaterial(first) &&
				!Box3D.TrySetShapeSurfaceMaterial(first, material) && Read(belt).Material == material, "stale attachment aliased belt");
		const ulong high = 1UL << 52;
		Require(Box3D.ObjectSetCollisionFilter(floor, new BoxCollisionFilter(high, 1)), "category setup");
		Require(Box3D.TrySetShapeDisabled(belt, true) && !Read(belt).Live &&
				Box3D.TrySetShapeTransform(belt, Transform3D.Identity), "disabled attachment state");
		P3.BodySetSpace(floor, default);
		Require(Box3D.TrySetShapeDisabled(belt, false) && Read(belt) == new Box3DSurfaceState(material, true, false),
				"detached attachment lost override");
		P3.BodySetSpace(floor, space);
		P3.ShapeSetData(shape, extents);
		Require(Read(belt) == new Box3DSurfaceState(material, true, true) &&
				Box3D.SpaceIntersectPoint(space, Vector3.Down * .5f, high).Length == 1, "rebuilt shape lost material or category");
		Require(Box3D.ObjectSetCollisionFilter(floor, new BoxCollisionFilter(1, 1)) &&
				Box3D.TryClearShapeSurfaceMaterial(belt) && Read(belt) == new Box3DSurfaceState(new(.75f, .125f), false, true),
				"clear did not inherit current defaults");
		P3.BodySetParam(floor, P3.BodyParameter.Bounce, 0f);
		P3.BodySetParam(floor, P3.BodyParameter.Friction, 1f);

		var cube = Own(P3.BoxShapeCreate());
		P3.ShapeSetData(cube, Vector3.One * .5f);
		var crate = Body(space, cube, Vector3.Up * .5f);
		P3.BodySetMode(crate, P3.BodyMode.Rigid);
		float Speed() => P3.BodyGetState(crate, P3.BodyState.LinearVelocity).AsVector3().X;
		await Frames(60);
		P3.BodySetState(crate, P3.BodyState.Sleeping, true);
		Require(Box3D.TrySetShapeSurfaceMaterial(belt, material), "start conveyor");
		await Frames(30);
		Require(Speed() > 1, "conveyor failed to wake and accelerate crate");
		Require(Box3D.TrySetShapeSurfaceMaterial(belt, material with { TangentVelocity = Vector3.Left * 2 }), "reverse conveyor");
		await Frames(60);
		Require(Speed() < -1, "conveyor reversal failed");
		Require(Box3D.TryClearShapeSurfaceMaterial(belt), "stop conveyor");
		await Frames(30);
		Require(Mathf.Abs(Speed()) < .25f, "crate did not stop on restored surface");
	}
}
