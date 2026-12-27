using Godot;
using System.Threading.Tasks;

public partial class Stability
{
	private async Task WheelNode3D()
	{
		var root = new Node3D { Name = "Assembly" };
		var chassis = new StaticBody3D { Name = "Chassis" };
		var wheel = new RigidBody3D { Name = "Wheel", GravityScale = 0, CanSleep = false };
		var collider = new CollisionShape3D { Shape = new SphereShape3D { Radius = .35f } };
		var joint = new WheelJoint3D {
			Name = "Axle", NodeA = "../Chassis", NodeB = "../Wheel",
			SpinMotorEnabled = true, SpinMotorSpeed = 5, SpinMotorMaxTorque = 25,
			SteeringEnabled = true, SteeringTargetAngle = .2f,
			SuspensionLimitsRange = new Vector2(-.12f, .24f), SuspensionHertz = 6
		};
		root.AddChild(chassis);
		root.AddChild(wheel);
		wheel.AddChild(collider);
		root.AddChild(joint);
		foreach (var node in new Node[] { chassis, wheel, collider, joint }) node.Owner = root;
		using var packed = new PackedScene();
		Require(packed.Pack(root) == Error.Ok, "Wheel scene failed to pack");
		root.Free();
		root = packed.Instantiate<Node3D>();
		AddChild(root);
		joint = root.GetNode<WheelJoint3D>("Axle");
		wheel = root.GetNode<RigidBody3D>("Wheel");
		var rid = joint.GetRid();
		Box3DWheelState Read()
		{
			Require(Box3D.WheelJointTryGetState(rid, out var state) && state.Live, "Wheel node did not bind");
			return state;
		}
		await Frames(30);
		var state = Read();
		Require(state.SuspensionHertz == 6 && state.UpperSuspensionLimit == .24f && state.LowerSuspensionLimit == -.12f
			&& Mathf.Abs(state.ActualSpinSpeed - 5) < .2f && Mathf.Abs(state.SteeringAngle - .2f) < .04f,
			$"Wheel node settings lost during round trip: {state}");
		joint.SuspensionEnabled = false;
		joint.SpinMotorSpeed = -4;
		wheel.LinearVelocity = Vector3.Up * 2;
		await Frames(25);
		Require(Mathf.Abs(Read().ActualSpinSpeed + 4) < .2f && Mathf.Abs(wheel.Position.Y - .24f) < .035f,
			$"Wheel node local Y travel or spin change failed: {wheel.Position}, {Read()}");
		joint.NodeB = "";
		Require(!Box3D.WheelJointTryGetState(rid, out _), "Missing wheel became a world joint");
		joint.NodeB = "../Wheel";
		Require(joint.GetRid() == rid && Read().SpinSpeed == -4, "Rebinding lost the wheel node settings");
		wheel.Free();
		Require(!Box3D.WheelJointTryGetState(rid, out _), "Wheel removal left a native joint");
		root.Free();
	}
}
