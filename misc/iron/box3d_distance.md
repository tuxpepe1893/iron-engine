# Box3D distance joints

A distance joint constrains the separation of two anchor points while leaving the bodies free to rotate. Use a rigid joint for a link, a damped spring for a compliant connection, or a motor for a winch.

## A winch attached to a world point

Given a rigid body RID named `load`, this example reels in the load at up to 1 m/s with a 200 N force cap. The anchors can move between 0.5 and 5 meters apart.

```csharp
using Godot;

Rid winch = Box3D.DistanceJointCreate(load, Vector3.Zero, default, new Vector3(0, 5, 0), 3f);
if (!winch.IsValid)
    throw new System.InvalidOperationException("Could not create the winch");

Box3D.DistanceJointSetSpring(winch, true, 0, 0);
Box3D.DistanceJointSetLimits(winch, true, .5f, 5f);
Box3D.DistanceJointSetMotor(winch, true, -1f, 200f);

// Read after a physics step.
if (Box3D.DistanceJointTryGetDrive(winch, out var state) && state.Live)
    GD.Print($"{state.CurrentLength} m, {state.Speed} m/s, {state.MotorForce} N");

// Release when the winch is no longer needed.
PhysicsServer3D.FreeRid(winch);
```

## Controls

All methods run on the main thread outside a physics step. Distances are in meters. Numerical arguments must be finite. Use the static methods on `Godot.Box3D` or call the named extension methods on `PhysicsServer3D.Singleton`.

| C# method | Server method | Behavior |
| --- | --- | --- |
| `DistanceJointCreate(bodyA, localA, bodyB, localB, length)` | `distance_joint_create` | Returns a new joint RID, or an invalid RID on failure. Uses local anchor coordinates. An empty body B makes the second anchor a world point. |
| `DistanceJointMake(joint, bodyA, localA, bodyB, localB, length)` | `distance_joint_make` | Replaces an existing joint binding or configures a RID from `PhysicsServer3D.JointCreate()`. Invalid input leaves the prior binding intact. |
| `DistanceJointSetLength(joint, length)` | `distance_joint_set_length` | Sets the positive rest length for rigid or spring mode. |
| `DistanceJointSetSpring(joint, enabled, hertz, dampingRatio)` | `distance_joint_set_spring` | Enables spring mode. Frequency and damping ratio must be nonnegative. Zero frequency permits travel with no restoring force. |
| `DistanceJointSetSpringForceRange(joint, lower, upper)` | `distance_joint_set_spring_force_range` | Bounds the spring force in newtons. Negative values pull and positive values push. For a tension-only spring, use an upper bound of zero. |
| `DistanceJointSetLimits(joint, enabled, lower, upper)` | `distance_joint_set_limits` | Sets ordered, nonnegative minimum and maximum distances. |
| `DistanceJointSetMotor(joint, enabled, speed, maxForce)` | `distance_joint_set_motor` | Requests a signed separation speed in m/s with a nonnegative force cap in newtons. |
| `DistanceJointTryGetDrive(joint, out drive)` | `distance_joint_get_drive` | Reads a `Box3DDistanceDrive` in C# or a dictionary with the corresponding snake_case keys through the extension. |

**Mode selection matters.** New joints are rigid. Box3D uses the rest length whenever spring mode is off or enabled limits are equal. In this mode the motor and limit interval have no effect. Use spring mode with zero hertz and distinct limits for a sliding interval. For a fixed link, set the desired rest length explicitly. Box3D clamps lengths below its linear slop to 0.005 m and rejects distances above the world's supported range.

Both anchors must refer to different bodies if body B is supplied. Connected collisions are initially disabled. Use `PhysicsServer3D.JointDisableCollisionsBetweenBodies` to change this. Setters and `DistanceJointMake` return a boolean indicating success. Changes wake attached bodies. A joint with detached endpoints or endpoints in separate spaces retains its configuration and becomes live once both endpoints share a space.

`Length` is the requested rest length after clamping. `CurrentLength` is the measured distance. `Speed` projects the relative velocities at both anchor points, including the effect of rotation, onto the line joining them. Positive speed means separation is increasing. `MotorForce` is the signed motor effort. Use `Box3D.JointTryGetReaction` for the total constraint force including the spring and stops.

While detached, `Live` is false and the managed measurements are zero. The server dictionary omits these measurements. Freeing an endpoint or calling `PhysicsServer3D.JointClear` invalidates the drive until the RID is rebound. Call `PhysicsServer3D.FreeRid` to release the RID itself.
