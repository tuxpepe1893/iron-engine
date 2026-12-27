# Wheel stand

A motorized Box3D wheel on a fixed test stand. Watch the orange spoke as the
motor spins up and the hub settles under gravity. The scene uses native nodes,
built-in meshes and materials. It needs an Iron editor with `WheelJoint3D`
and a working Borealis renderer. There are no scripts, SDK projects or external assets.

## Run

Open `project.iron` in Iron and press **F5**. To launch from the repository
root on Linux with a local editor build, run

```sh
bin/iron.linuxbsd.editor.x86_64.mono --path misc/iron/examples/wheel_stand
```

## Inspector controls

Select **WheelStand → WheelJoint3D**. Change a setting, then run the scene
again. There are no keyboard or mouse controls.

| Inspector group | Control | Default | Experiment |
| --- | --- | --- | --- |
| Spin Motor | Enabled | On | Turn off to test the spring without drive torque. |
| Spin Motor | Speed | 4 rad/s | Set to −4 to reverse the orange spoke. |
| Spin Motor | Max Torque | 24 N·m | Try 4 for a slower spin-up. |
| Suspension | Hertz | 2 Hz | Lower to 1.5 for more sag. |
| Suspension | Damping Ratio | 0.45 | Try 0.15 for more oscillation at startup. |
| Suspension Limits | Range | −0.2 to 0.2 m | Narrow the range to limit vertical travel. |
| Steering | Enabled and Target Angle | Off, 0° | Enable and try 10° to turn the axle. |

## How it works

`Chassis` is a static body. `Wheel` is a 4 kg rigid body with a cylindrical
collision shape. The joint connects the chassis (Node A) to the wheel (Node B)
at the hub. Local Z is the axle and local Y is the suspension and steering axis.
Keep both bodies and the joint at unit scale. Resize their collision shapes
and child meshes to change dimensions.

The wheel runs clear of the deck. The decorative rails and spring rings are
fixed to the stand. The joint supplies the actual spring force and motor torque.
