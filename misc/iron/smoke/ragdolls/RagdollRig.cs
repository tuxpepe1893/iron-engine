using Godot;
using System.Linq;
namespace IronRagdollSmoke;

// Native bodies drive the existing skeleton and its mesh attachments.
public static class RagdollRig
{
    public static PhysicalBoneSimulator3D Build(Skeleton3D rig)
    {
        var existing = rig.GetNodeOrNull<PhysicalBoneSimulator3D>("Ragdoll");
        if (existing != null) return existing;
        var simulator = new PhysicalBoneSimulator3D { Name = "Ragdoll", Active = false };
        rig.AddChild(simulator);
        for (int i = 0; i < rig.GetBoneCount(); i++)
        {
            string name = rig.GetBoneName(i);
            bool limb = name.StartsWith("Arm") || name.StartsWith("Forearm") || name.StartsWith("Leg") || name.StartsWith("Shin");
            float length = name.StartsWith("Leg") ? .40f : name.StartsWith("Shin") ? .36f : name.StartsWith("Arm") ? .28f : name.StartsWith("Forearm") ? .24f : name == "Spine" ? .40f : name == "Head" ? .28f : .16f;
            float radius = name == "Spine" || name == "Hips" ? .13f : name == "Head" ? .115f : .06f;
            Vector3 offset = limb ? Vector3.Down * length * .45f : name == "Spine" ? Vector3.Up * .10f : Vector3.Zero;
            var body = new PhysicalBone3D
            {
                Name = "Body_" + name,
                BodyOffset = new Transform3D(Basis.Identity, offset),
                JointType = i == 0 ? PhysicalBone3D.JointTypeEnum.None : PhysicalBone3D.JointTypeEnum.Cone,
                Mass = name == "Spine" ? 16 : name == "Hips" ? 12 : name.StartsWith("Leg") ? 7 : 3,
                CollisionLayer = 4, CollisionMask = 3, Friction = .8f, Bounce = 0,
                LinearDamp = .15f, AngularDamp = .8f, CanSleep = true
            };
            body.AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Radius = radius, Height = Math.Max(radius * 2, length) } });
            if (i > 0)
            {
                // Cone axis is local X. Align it with the length of the limb.
                body.JointRotation = new(0, 0, -Mathf.Pi / 2);
                body.Set("joint_constraints/swing_span", name.StartsWith("Shin") || name.StartsWith("Forearm") ? 65f : name == "Head" ? 35f : 50f);
                body.Set("joint_constraints/twist_span", name.StartsWith("Shin") || name.StartsWith("Forearm") ? 10f : 25f);
            }
            body.Set("bone_name", name);
            simulator.AddChild(body);
        }
        return simulator;
    }

    public static PhysicalBone3D[] Bodies(PhysicalBoneSimulator3D simulator) => simulator.GetChildren().OfType<PhysicalBone3D>().ToArray();
}
