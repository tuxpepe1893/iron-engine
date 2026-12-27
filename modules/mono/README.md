# .NET module (C#)

`modules/mono` adds C# scripting to Iron Engine. C# is the only scripting
language. The managed side runs on CoreCLR from the .NET 11 runtime (target
framework `net11.0`, C# 15). The Mono runtime is not used, even though the module and
its scons options keep the historical name `mono`.

## Gameplay timers

Use `TimeSince lastHit = 0;` to measure elapsed seconds and `TimeUntil nextAttack = 0.5;` to
start a countdown. `if (nextAttack)` succeeds once the deadline is reached. Assign a new
duration to restart it. `Relative` goes negative after expiry, while `Fraction` stays at
one. These value types in `Godot` advance once at the end of each unpaused scene frame
using the scaled process delta. For timers that run through pauses, use `RealTimeSince`
and `RealTimeUntil`, which read the engine's monotonic microsecond clock.

## Gameplay components

In a game's `.csproj`, put `<IronGameplay>true</IronGameplay>` inside the property
group with `TargetFramework`. The Iron SDK compiles its optional `Iron.Gameplay`
sources into the game assembly. Enable this in one assembly per game. Game objects
are ordinary nodes, including 2D and 3D bodies. Attach components as child nodes.

```csharp
using Godot;
using Iron.Gameplay;

public partial class Spin : Component
{
    protected override void OnUpdate() => ((Node3D)GameObject).RotateY((float)Delta);
}
```

Call `player.AddComponent<Spin>()` or `player.GetOrAddComponent<Spin>()` after
creating the player. `player.Components.Get<Spin>()` skips disabled components.
For an entire subtree use `player.GetComponentsInChildren<Spin>(includeDisabled: true)`.
`OnAwake` runs once at tree entry. `OnEnabled` and `OnDisabled` track the effective
process mode and tree membership. `OnStart` runs before the first update or fixed
update, and `OnDestroy` runs on deletion. `Destroy()` schedules deletion of the
component only. Use `DestroyGameObject()` to delete its parent and siblings.
Components created at runtime are not automatically saved into the scene.

Assign runtime callbacks to `OnComponentEnabled`, `OnComponentStart`,
`OnComponentUpdate`, `OnComponentFixedUpdate`, `OnComponentDisabled` and
`OnComponentDestroy`. Each runs after its matching virtual method. These
delegates are runtime properties and are not serialized into the scene.

Use `GetTree().GetAll<IEnemy>()` to enumerate active components in the current
scene or `GetTree().Get<IEnemy>()` to find the first. To narrow the search to
one owner or a hierarchy, use its `Components` collection with `FindMode`.
`GetTree().FindAllWithTags("enemy", "visible")` searches for nodes carrying both
tags. Calling it on a node restricts the search to that subtree. Inherited tags
count, and each enumeration observes the current hierarchy.

Use `[RequireComponent]` on a writable component property to reuse or create a
sibling when the component is parented. This resolves runtime dependencies before
`OnAwake`. Declare an interface such as `interface IHit : ISceneEvent<IHit> { void Hit(); }`
and implement it on components. Call `player.RunEvent<IHit>(c => c.Hit())` for
the player subtree or `GetTree().RunEvent<IHit>(c => c.Hit())` for the current scene.
The default scope includes enabled components. Use `FindMode.EnabledInSelf` to
restrict dispatch to one owner.

Inside a component, `Invoke(0.5f, Fire)` schedules an action and
`await Task.DelaySeconds(0.5f)` waits for scaled gameplay time. Both accept
a cancellation token. The scene clock stops during a pause. Owner deactivation
or removal cancels outstanding waits. Disabling the component itself suppresses
callbacks that come due while it is disabled.

The same option adds `GameInput` and `DamageInfo`. Call `GameInput.InstallDefaultActions()`
once to supply missing bindings. Forward input from a single node's `_Input`
to `GameInput.ProcessEvent` for mouse movement and device tracking. Implement
`Component.IDamageable` and call `target.TakeDamage(hit)` on the host to dispatch
a hit to the nearest owner. Receivers handle health changes. A game may provide
a ragdoll factory for death events.

Run `python3 modules/mono/tests/gameplay/run.py` to check the gameplay suites
against a fresh project using the editor's bundled SDK.

### Walking, crouching and jumping in 3D

Attach a `PlayerController` to a Y-up `CharacterBody3D` with a collision shape
and a child `Camera3D`. For example, give the body a capsule 1.8 metres high,
centre it 0.9 metres above the body's origin and place the camera at eye height.
Use this setup in the body's script with `using Godot;` and `using Iron.Gameplay;`.

```csharp
public override void _Ready()
{
    GameInput.InstallDefaultActions();
    var player = this.AddComponent<PlayerController>();
    player.Eye = GetNode<Camera3D>("Camera3D");
    player.CoyoteTime = 0.1f;
    Input.MouseMode = Input.MouseModeEnum.Captured;
}

public override void _Input(InputEvent e) => GameInput.ProcessEvent(e);
```

Forward input to `GameInput` from one node only. WASD or the left stick
moves relative to body yaw. Shift switches between walking and running.
`RunByDefault` reverses that choice. Mouse movement and the right stick
turn the body and pitch the eye within `PitchClamp` degrees. Set
`UseLookControls = false` to rotate them yourself. The same eye also aims
press interactions by default.

Hold Ctrl or gamepad B to crouch. Use one upright, unscaled `CapsuleShape3D`
on a direct child of the body. The controller makes its own copy of the shape
on first use and moves a direct child `Eye` with the capsule. Set `DuckedHeight`
in metres (minimum two radii) and `DuckedSpeed` in metres per second.
`DuckDuration` and `UnduckDuration` set the transition times in seconds on
the ground. In the air, the feet move instantly while the head stays fixed.
Releasing the button retries standing each physics tick until a sweep along
the capsule's expansion direction finds room using the body's collision mask.

Read `IsDucking` and `CurrentHeight` to check posture. For scripted control,
clear `DuckButton` or disable `UseInputControls`, then call
`UpdateDucking(true)` or `UpdateDucking(false)` in a physics tick. These
calls change posture immediately when clear. Retry a blocked request yourself.

Space or gamepad A jumps. `HoldToJump` repeats jumps on landing. `CoyoteTime`
allows a jump for a short interval after stepping off a ledge. `TryJump()`
checks eligibility while `Jump(velocity)` launches the body directly.
Implement `PlayerController.IEvents` to handle `PreInput()`, `OnJumped()`
and `OnLanded(float distance, Vector3 impactVelocity)` on the player or
its descendants.

Set `UseInputControls = false` to drive `WishVelocity` manually in world
metres per second. The controller applies ground friction, acceleration,
capped air strafing and gravity before resolving contacts with
`CharacterBody3D.MoveAndSlide()`. Let it own that call. Floor snap, slope
limits and platform handling come from the body. This walking component
does not implement network prediction.

### Checking clearance before moving

During a physics tick, use `player.TraceBody(from, to)` to sweep the current
posture's bounding box between two world-space body origins. Supply the
same point twice to test occupancy. The sweep uses the player's collision
mask, skips areas and ignores the player and its descendants. A seated
player uses the mask saved on entry. `EndPosition` tracks the body origin
and `HitPosition` reports the contact. Box corners can catch obstacles
that a rounded capsule would miss.

```csharp
var start = player.Body.GlobalPosition;
var check = player.TraceBody(start, start + Vector3.Right * 3);
if (check.Hit) GD.Print($"Blocked by {check.GameObject} at {check.Distance} m");
if (player.IsDucking && player.CanUnduck(out var standingOrigin))
    GD.Print($"Can stand at {standingOrigin}");
```

`BodyBox(scale, heightScale)` returns the same world-axis `Aabb` relative
to the body origin. Both methods take positive horizontal and vertical
multipliers that default to one. Scaling preserves the capsule's base,
including offsets authored on the shape. Use one enabled upright
unit-scale capsule on an active player. Invalid setups throw
`InvalidOperationException`.

`CanUnduck(out newPosition)` previews immediate standing without changing
posture. It checks the moving capsule cap, keeping the feet fixed on the
ground and the head fixed in the air. It returns false when blocked,
seated, inactive or missing a usable capsule.

### Chairs and vehicle seats

Add a `BaseChair` to a traceable 3D body. Place markers for the rider's
origin, eyes and exits under the body. Assign a direct child eye pivot to
`player.Eye` for seated eye height and pitch control.

```csharp
var chair = this.AddComponent<BaseChair>();
chair.SeatPosition = GetNode<Node3D>("Seat");
chair.EyePosition = GetNode<Node3D>("Eyes");
chair.ExitPoints = new[] { GetNode<Node3D>("Left"), GetNode<Node3D>("Right") };
```

Press use to sit, then look at empty space and press use again to leave.
The rider follows the seat each physics tick with movement and body
collision filters suspended. The chair keeps the player's scene parent
intact and restores the filters and eye transform on exit. Disabling
either component releases the rider. Use `Sit(player)`, `GetOccupant()`,
`player.Seat` and `player.IsSitting` for scripted interactions. Override
`CanEnter` and `CanLeave` to add restrictions. `Eject(player)` bypasses
the leave check. The exit closest to the rider's facing direction wins.
Place markers in clear space as exits have no clearance test. Without
markers the player exits at the seat origin.

This local controller leaves replication, animation poses, damage forwarding
and enforcement of `AllowWeapons` to the game. Use an independent seat
hierarchy and keep the rider's collision filters unchanged while seated.

### Aim and eye input

Read or set `player.EyeAngles` as degrees of pitch (positive down) and yaw
(positive left). Yaw is world-relative while walking and seat-relative
while sitting. `EyeTransform` is the first-person world pose before camera
offsets and modifiers. The use ray, swimming and ladder controls share it.

For a player without an `Eye` node, set `UseCapsuleEye = true` to place
the eye `EyeDistanceFromTop` metres below the top of the upright capsule.
A nonnegative `DuckedEyeDistanceFromTop` supplies a separate crouching
offset. Otherwise the standing offset applies to both poses. Pitch turns
the view while keeping the collision body upright. Assigning an explicit
eye pivot overrides capsule positioning. Use a direct child of the body
with zero local yaw and roll for a standard pivot.

Implement `PlayerController.IEvents` on the player or its descendants to
modify the look delta after sensitivity and before clamping. For example,
a scope can reduce the input while aiming.

```csharp
public partial class Scope : Component, PlayerController.IEvents
{
    public bool Zoomed { get; set; }
    public void OnEyeAngles(ref Vector2 angles)
    {
        if (Zoomed) angles *= 0.35f;
    }
}
```

Set the delta to zero to prevent a turn. For scripted input, disable
`UseLookControls` and call `ApplyLookInput(delta)` to run the same filters.
Setting `EyeAngles` directly bypasses sensitivity and event callbacks.

### First- and third-person cameras

To switch views, use a separate eye pivot and camera. Give the player a
`Node3D` child named `Eye` at eye height, with a current `Camera3D` child.
After adding the player controller, assign both nodes.

```csharp
player.Eye = GetNode<Node3D>("Eye");
player.Camera = GetNode<Camera3D>("Eye/Camera3D");
player.CameraOffset = new Vector3(0.4f, 0.25f, 3);
player.CameraCollisionIgnore.Add("foliage");
```

The camera starts in third person. Press C or the right stick to toggle
`ThirdPerson`. Set `ToggleCameraModeButton` to change the action or clear
it to control the mode from code. `CameraOffset` uses eye-local metres,
with positive Z behind the player. A sphere sweep ignores the player's
hierarchy and tagged obstacles. Adjust `CameraCollisionMask` and
`CameraRadius` to control clipping. The camera retracts immediately and
eases back at `CameraReturnSpeed`. Use zero for an immediate return.

Implement `ICameraModifier` on the player or its descendants for zoom,
recoil or other adjustments. Each update begins with the authored lens.
`ModifyCamera(Camera3D camera, ref CameraView view)` runs in ascending
`CameraOrder` after the collision sweep. A modifier that moves the camera
is responsible for any extra collision checks. `PostCameraSetup` receives
the final view. Read `player.View?.ForwardRay` for a camera ray. Press
interactions continue to use the eye pivot.

The controller drives only its assigned current camera. Turning off
`UseCameraControls`, switching cameras or disabling the player releases
the view and restores the original local transform and lens. Existing
scenes that assign a camera only to `Eye` keep their direct first-person
view. This feature does not hide the player mesh or animate a view model.

### Moving platforms and ground contact

A `PlayerController` on an `AnimatableBody3D` platform follows its yaw by
default. The supporting body must stay the same between physics ticks and
its layer must be included in `CharacterBody3D.PlatformFloorLayers`. Set
`player.RotateWithGround = false` to keep facing the same world direction.
Translation and inherited momentum still use the native body settings,
including `PlatformOnLeave`. Avoid applying platform velocity a second time.

`GroundObject` identifies the supporting node. `GroundComponent` identifies
the shape owner when a native floor contact is available. Both can be null
while airborne. `GroundSurface` exposes the static or rigid body's physics
material override. `GroundFriction` reports its friction, defaulting to 1
on an uncustomized floor and 0 in air. This value is informational. The
controller's braking still uses `Friction`. `GroundIsDynamic` identifies
an unfrozen rigid body. `TimeSinceGrounded` and `TimeSinceUngrounded`
measure seconds in air and on the ground respectively.

For a launch pad, call `player.PreventGrounding(0.15f)` and then
`player.Jump(Vector3.Up * 6)`. During that interval, the character keeps
colliding with solids but skips floor attachment, floor snap, assisted
steps and coyote jumps. Longer suppression intervals take precedence over
shorter ones. Call `RestoreGrounding()` to end suppression early.

### Surface footsteps and landing audio

Attach a `FootstepSurface` to a floor body and give it two one-shot
`AudioStream` clips. An enabled surface on the contacted `CollisionShape3D`
overrides the entire body pair. An unassigned clip makes that foot silent.

```csharp
var floor = GetNode<StaticBody3D>("Floor").AddComponent<FootstepSurface>();
floor.FootLeft = GD.Load<AudioStream>("res://stone_left.wav");
floor.FootRight = GD.Load<AudioStream>("res://stone_right.wav");
player.FootstepDistance = 0.75f;
player.FootstepVolume = 0.6f;
```

Positive `FootstepDistance` values alternate feet after that many metres of
horizontal ground travel, subtracting platform velocity. For animated
characters, leave it at zero and call
`player.OnFootstepEvent(worldPosition, volume, foot)` on each foot contact
(0 for left, 1 for right). Both paths attenuate quiet steps by requested
movement speed. Call `PlayFootstepSound` with the same arguments to use
the supplied linear gain directly. Landings after a fall of more than
2.54 cm play both feet with gain based on impact speed.

`EnableFootstepSounds` gates new sounds. `FootstepVolume` multiplies gain and
`FootstepMixer` names the audio bus (default `Master`). A current first-person
camera uses local playback. Other views use spatial audio at the footfall.
Each foot reuses one voice, so its next contact cuts off any previous clip.
Disabling the controller frees both voices.

### Stairs and slopes

For stair traversal, add a `MoveModeWalk` beside `PlayerController` on a Y-up
body with a single upright, unscaled capsule. For example, in the player's
`_Ready()` after adding the controller, set the following limits in metres
and degrees.

```csharp
var walk = this.AddComponent<MoveModeWalk>();
walk.StepUpHeight = 0.35f;
walk.StepDownHeight = 0.4f;
walk.GroundAngle = 40;
```

A grounded player can step onto a walkable tread if the capsule has room
to rise and move across it. The lift adds no horizontal travel. Keep stairs
static and provide enough tread depth for the capsule. Set `StepUpHeight`
to zero to disable assisted lifts. `StepDownHeight` sets the floor snap
distance for grounded movement. Jumps remain free of the snap. The mode
applies the slope limit and `ConstantSpeedOnSlopes` during the walking
physics call and restores the body's settings afterward.

Read `player.GroundNormal` for the contact normal, with world up as the
fallback. Implement `PlayerController.IEvents.OnStep(float height)` to
receive a positive height on an assisted lift or a negative height on a
discrete drop. This callback describes changes in terrain, independent of
animation or footstep sounds.

### Climbing ladders

Add a `MoveModeLadder` beside `PlayerController` on a body with one upright,
unscaled capsule. Build each ladder from an `Area3D` with one box collision
shape. Set its collision layer to one included in the player's collision mask.
Place the box along the climbable surface, with local Y pointing up the rails
and the thinner of X and Z perpendicular to the rungs. Its centre can be
offset from the area's origin. Add the gameplay tag to the area, for example
in the player's `_Ready()` after adding the controller.

```csharp
var ladder = this.AddComponent<MoveModeLadder>();
ladder.Speed = 0.2f; // About 3.56 metres per second.
GetNode<Area3D>("../Ladder").Tags.Add("ladder");
```

Touching a matching trigger at waist height or above engages the ladder.
`ClimbableTags` defaults to `ladder`. While `player.IsClimbing`, gravity is
suspended, the body centres on the rungs, and forward/back input moves up
and down. Looking more than 50 degrees down reverses the controls. Crouching
halves climbing speed. With `UseInputControls = false`, supply a world-space
`WishVelocity` along `ladder.ClimbingRotation.Y` yourself.

Jump or call `TryJump()` to push away from the ladder. The player must leave
all matching volumes before reattaching. Leaving the trigger or removing
the area also restores walking and gravity. Read `ladder.ClimbingObject` to
identify the current area. This mode does not animate the player or vault
over the top rung.

### Swimming and leaving the water

Attach a `MoveModeSwim` beside `PlayerController` on a body with one upright,
unscaled capsule. Model a pool as an `Area3D` with one upright box shape.
Place the top of the box at the water surface and extend the bottom beneath
the pool floor. Include the area's collision layer in the player's mask.

```csharp
var swim = this.AddComponent<MoveModeSwim>();
swim.SwimLevel = 0.7f;
GetNode<Area3D>("../Pool").Tags.Add("water");
```

`WaterLevel` reports the greatest fraction of the capsule height inside a
matching volume, rounded up to a hundredth. When it exceeds `SwimLevel`,
`player.IsSwimming` becomes true and drag replaces gravity. A ladder takes
priority while attached. Move along the eye's viewing direction, hold Ctrl
or gamepad B to dive, or hold Space or gamepad A to swim straight up and
jump through the surface. Adjust `SwimSpeed` in metres per second and
`Drag` for response and braking. With `UseInputControls = false`, supply
a three-dimensional `WishVelocity` in world coordinates.

Near the surface, swim toward a bank up to 0.81 metres above the water.
The controller checks the wall, overhead clearance and landing slope with
capsule sweeps. During an assisted exit, `IsExitingWater` stays true while
gravity carries the swimmer onto the bank. Steer away to interrupt the
exit or call `CancelExit()`. Set `AssistBankExits = false` to disable this
behaviour. Water boxes provide locomotion only, without waves, flow,
rendering or buoyancy for other bodies.

### Pressable buttons, doors and pickups

`PlayerController` handles use through its `Eye` by default. For other
`Node3D` owners, add a `PressController` and assign its `Eye` to a camera
or another aiming node. An enabled standalone controller on the same body
takes precedence over automatic player interaction. The default eye is
the owner itself. Define the
`use` action or call `GameInput.InstallDefaultActions()` once for E and the
gamepad Y button. Put an `IPressable` component on the target collider or
one of its ancestors.

```csharp
public partial class HatchSwitch : Component, Component.IPressable
{
    public bool Open { get; private set; }

    public Component.IPressable.Tooltip? GetTooltip(Component.IPressable.Event e)
        => new(Open ? "Close" : "Open", "key", "Hatch");

    public bool Press(Component.IPressable.Event e)
    {
        Open = !Open;
        return true;
    }
}
```

The controller traces along the eye's negative Z axis each physics tick,
ignoring the player's hierarchy. The default `ReachLength` is 2 metres.
Non-interactive triggers let the trace through. A solid surface limits the
trace and both aim-assist sweeps. Set `AimRadius` to zero for ray-only use.
Read `Hovered`, `Pressed` and `Tooltips` to draw interaction prompts.
`CanPress` can return false to show a disabled tooltip.

`Hover` and `Blur` mark focus changes. `Look` runs while hovering. A successful
`Press` captures the target while the button stays down. Returning false from
`Pressing`, moving the contact out of reach, disabling the controller or
removing the target ends the hold and calls `Release`. Each event identifies
the source component and, when available, the world-space aim ray.

For player-specific behavior, implement `PlayerController.IEvents` on the
player or its descendants. Return a component from
`GetUsableComponent(Node hit)` to redirect a collider to another target,
or null to keep the normal search. A redirected target can implement
`IPressable` or rely entirely on the player events.
`StartPressing(Component target)` and `StopPressing(Component target)`
report the accepted target
and the end of its hold. `FailPressing()` reports an empty or rejected use
attempt once per button press. Set `EnablePressing = false` to disable use
or change `UseButton` to bind a different action. `UseInputControls = false`
also stops automatic player interaction.

For custom input, set `Automatic = false` and call `UpdateLookAt(useDown)`
once per physics tick. Scripts can also call `StartPressing(target)` and
`StopPressing()` directly. Direct use bypasses targeting, so the caller
must check reach and visibility. Multiplayer games must validate use requests
on the host before changing authoritative state.

### Checking a local s&box game

Use Python 3.10 or later and the .NET 11 SDK. From the extracted engine
directory, run the first command to check the startup scene. The second
command creates a persistent linked Iron project and opens the game
window. Choose a new output folder outside the original project.

```sh
python3 iron_sbox.py "/path/to/Game/game.sbproj"
python3 iron_sbox.py "/path/to/Game/game.sbproj" --scene scenes/demo.scene --output "$HOME/DemoPreview" --run
```

To try the included example, run this command from the extracted directory.

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --strict --run
```

The tool builds a C# project, reads the scene and prints JSON. A successful
import can still have missing assets or custom components. Look at
`nodeTypes`, `unhandled` and `warnings`. Use `--strict` to exit with
code 2 when there are warnings or unhandled components. Errors exit with
code 1. The headless check parses the scene without running the game.
Omitting `--output` uses a temporary directory.

The generated `Preview.cs` loads local assets on each launch. It reads
the original project path and optional scene override from `source.json`.
Run the project again with `./iron-engine --path "$HOME/DemoPreview"`.
To port a custom script, implement it as an Iron gameplay component and
register it in `Preview.cs` before the scene is attached. The tool does
not build or run the source project's scripts. A linked preview depends
on the original assets and is intended for local use. To move a project or build a Linux game, run

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --strict --bundle --output "$HOME/PegProject"
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --strict --export-linux "$HOME/PegGame"
"$HOME/PegGame/game.x86_64"
```

Use new directories outside the original project. You can combine
`--output` and `--export-linux` to retain both. Export implies bundling.
The tool checks the exported game headlessly and compares the scene
report with the editor run. This requires Linux x86-64, the matching
release template and .NET 11 runtime packs (restored from NuGet).
Keep the whole game folder together.

A bundle stores the project descriptor and **all** supported raw files
under Assets in `source.zip`, including unused files. Review it before
distribution. Hidden entries and scripts are omitted. Linked assets are
rejected. ZIP entry names must fit in 255 UTF-8 bytes. Rebuild the bundle
to pick up source edits. Move the generated project with its hidden
`.iron-sdk` directory and NuGet.Config. The `.iron` cache is disposable.
When making a custom export preset, include `source.json,source.zip`.

In a source checkout use `python3 misc/iron/cli/iron_sbox.py` with the
same arguments. Pass `--engine` to select an editor binary.

### Sharing source assets across projects

```sh
python3 iron_sbox.py "/path/to/Game/game.sbproj" --mount "/path/to/Shared/Assets" --mount "/path/to/Core/Assets" --strict
```

Iron looks in the project's Assets folder first, then each supplied folder
in order. Give each folder's root, without a virtual prefix. A scene in
one folder can reference prefabs, models, materials or audio in another.
Exact file names win within each folder. On case-sensitive systems use
unique names when matching a lowercased reference. Use the same order
in C# with `SboxScene.LoadProject(path, assetMounts: [shared, core])`.

Linked previews read changes on restart. A bundle or export includes
**every supported file in every specified folder**, including unused
assets. Choose folders you can redistribute. Avoid links and place
generated projects outside these folders. Iron ignores source scripts.

### Running local benchmark scenes

Use `--benchmarks` to bind the built-in ports of GridScene, CloneAndDelete, ProceduralMove,
CharacterControllerTest, NavMeshTest, CollisionEventsTest,
CollisionListenerTest, TriggerListenerTest and their supported counters.
This opt-in mode may spawn thousands of instances. A grid accepts a local
object reference, an external prefab in the asset folders or a template
assigned by the caller. Each external instance binds its own component
references. Validation also binds one detached instance. Keep binding callbacks
free of side effects. Load the source at runtime to retain prefab factories.
Grids allow 32,768 instances and 131,072 cloned nodes. CloneAndDelete
replaces up to 4,096 instances and 65,536 nodes each update. Iron
rejects nested spawners and limits GPU particles to 262,144 slots per clone batch.
PlaneCollider imports as a finite rectangle. Clothing and cloud asset downloads are unavailable.

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --scene orbit.scene --sample 6 --render-sample --strict
```

`--sample` implies `--benchmarks`. Use a scene with one enabled GridScene.
Iron starts the grid, waits up to 120 seconds for readiness and allows
another half second for warm-up. A grid that requests WaitForSleep becomes
ready when at least 99% of its rigid bodies sleep. The sample object reports
whether that condition was met, startup and readiness times in seconds,
frame count, frames per second and wall-clock frame time percentiles in
milliseconds. Without `--render-sample`, timing covers headless execution.
With `--export-linux`, Iron measures the exported game. Measurements stay
local. Hardware, display synchronization and randomized motion affect them.

For comparable workloads across machines, request an exact frame count
and a seed. This mode fixes simulation at 60 Hz and waits 30 frames
after readiness before measuring. The actual wall time can vary.

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --scene orbit.scene --sample-frames 120 --seed 42 --strict
```

The default fixed-frame seed is 1. The seed controls Iron benchmark motion
and grid randomization. Custom components can have independent random
sources. Call `BenchmarkRunner.MeasureFramesAsync(grid, 120)` in a game
started with `--fixed-fps 60` for the same sampling window.

In C#, pass `Iron.Gameplay.Benchmarks.BenchmarkComponents.CreateRegistry()`
to `scene.BindComponents`. To measure a grid manually, set
`StandalonePreview = false` before attaching the scene, then call
`await BenchmarkRunner.MeasureAsync(grid, 6)` on the main thread.
The runner ends the grid and queues its instances for deletion.

### Importing s&box scene data

Enable `<IronGameplay>true</IronGameplay>` in the project. Keep the original
`.sbproj` alongside its `Assets` folder. The importer reads
`Metadata.StartupScene` relative to that folder. To load just one
file, pass a `.scene` or `.prefab` path to `SboxScene.Load`. For JSON held
in memory use `SboxScene.Parse`. Include these source files in the export
preset's non-resource filter if loading them in an exported game.

```csharp
using Iron.Gameplay;

// In a Node's _Ready, supply a resolver for models converted to Iron meshes.
var scene = SboxScene.LoadProject("res://example/game.sbproj", path =>
    path == "models/crate.vmdl" ? GD.Load<Mesh>("res://crate.res") : null);
foreach (var warning in scene.Warnings) GD.Print(warning);
AddChild(scene.Root);
```

Without a resolver, `LoadProject` reads text ModelDoc files and local
OBJ, FBX, glTF and GLB geometry under Assets. For a standalone scene, pass
`new SboxModels("res://example/Assets").Resolve` to `SboxScene.Load`.
The cache belongs to that resolver. Supply a callback to `SboxModels.Parse`
for other referenced meshes in Iron axes and metres. A resolver passed to
`LoadProject` takes precedence over automatic loading.

The static importer uses the first LOD group and supports boxes, spheres,
planes and referenced OBJ meshes with convex faces. Source coordinates
use inches. Include the raw files in exported project data if loading at
runtime. Static FBX and glTF imports flatten node transforms into geometry.
ModelDoc import filters can select mesh and node names. Supply material
remaps for FBX media. glTF resources must be embedded or locally accessible. The
combined resource limit is 64 MiB. Static model renderers accept per-instance
tints, shadow settings and a local VMAT material override. Compiled models, Wavefront material libraries,
skinning and animation need separate conversion. Check warnings for missing
files. A readable document can still have no supported render geometry.

SpriteRenderer builds world-space quads from static images or named
animations. Use `PlayAnimation(name)`, `PlaybackSpeed` and `CurrentFrameIndex`
to control playback. Frame messages go to `OnBroadcastMessage`. Provide the
raw textures alongside the sprite data. Missing images use a fallback with
a warning. Refraction and overlay effects require a custom material.

Global post-processing effects supply defaults for cameras. Effects attached
to a camera override its local copy. The importer maps ambient occlusion,
depth of field, tone mapping, exposure, color adjustments and color grading.
A grading texture is a 256 by 16 strip. Exposure bounds and tone curves are
approximate. Custom tone mapping materials need a port.

For converted characters, `LoadProject` resolves local skinned GLB and
glTF files, including a converted rig with the same stem as a ModelDoc.
For `Load` or `Parse`, supply `SboxModels.Resolve` as the model resolver.
To override this lookup, pass `resolveRig` to `LoadProject`,
`Load` or `Parse`. Return a trusted PackedScene with a Node3D root, one
Skeleton3D and weighted MeshInstance3D surfaces. Missing models, scripted
rigs and invalid bindings generate warnings. The importer provides a
`SkinnedModelRenderer` component with named sequences, loop settings,
playback speed, morph controls, bone queries, attachments and bone merging.
For animation graphs, `LoadProject` reads project-relative text KV3
`.vanmgrph` files. For `Parse` and `Load`, supply `resolveAnimationGraph`
or use `SboxModels.Resolve` as the model resolver. A rig with an existing
AnimationTree uses that tree. For a rig with just an AnimationPlayer,
Iron can build a tree for one sequence or a one-dimensional parameter
blend of sequences, optionally followed by a speed control. The player
must contain the referenced clips. State machines, tag spans, subgraphs,
IK, physics bones and body groups still require conversion.

Use `renderer.Animation.Parameters` for the controls. The importer reads
legacy `Parameters` and newer `Animation.Parameters` overrides. It maps
axes to Iron coordinates while preserving vector magnitudes. Boolean
conditions and nodes named for their blend or speed control bind to
matching AnimationTree parameters. Check `IsBound(name)` to distinguish
a live tree input from a stored parameter. A parsed parameter list alone
does not animate a rig.

```csharp
var controls = renderer.Animation.Parameters;
if (controls.IsBound("speed"))
    controls.Set("speed", 1.25f);
controls.TryTrigger("jump");
```

Triggers reset after the tree evaluates. `Reset()` restores saved scene
values and `Clear(name)` removes an override and restores the graph
default. See `SkinsTest.cs` for a weighted rig and playback checks.

For a converted character model, the project loader can use a resolver
like this one.

```csharp
var scene = SboxScene.LoadProject("res://example/game.sbproj",
    resolveRig: name => name == "models/worker.vmdl"
        ? GD.Load<PackedScene>("res://converted/worker.glb") : null);
AddChild(scene.Root);
```

Keep a scene's binary `.scene_d` file alongside its `.scene` file.
`LoadProject` and `Load` look for this companion file automatically.
For in-memory loading, supply the bytes via `sceneData` to `Parse`.
Inline `__blobdata` takes precedence. Sidecars are limited to 256 MiB.

`Sandbox.Terrain` reads embedded storage with resolutions from 2 to 2048,
builds static mesh tiles and collision geometry, and honors holes. Project
imports resolve `.tmat` layers using the dominant material per cell.
External terrain resources, continuous material blending, deformation
and runtime level of detail require additional game code. A scene that
generates heights from a script initially shows only its serialized heights.

`ParticleEffect` uses a GPU simulation with sprite passes. Cone, box, ring
and sphere emitters support bursts, delay, duration, time and distance
rates. Use `effect.Emit(position, velocity)` with world coordinates in
metres and velocity in metres per second, and inspect `TotalEmitted`.
Pass `resolveParticleTexture` to map a texture path to a Texture2D.
Missing textures use a soft disc. Each effect is capped at 65,536 particles.
Collision needs GPU collider nodes. Curve ranges use a midpoint approximation.
Sprite sheets, model emitters, prewarming and motion blur need custom setup.

Static MeshComponent geometry is triangulated with stored UVs and material
slots. The reader handles compressed topology, version 1 inline Data and
scene-local `__blobdata` references. Subdivision and
vertex blends require separate conversion.
Mesh collision on a static body uses triangles. Moving bodies and triggers
use a convex approximation. TextRenderer imports as Label3D with a system
font, alignment, color, outline and billboard settings. Install matching
fonts locally to preserve typography. Bloom maps to environment glow on
the same camera, or to global glow when no camera is attached to its owner.
The intensity, threshold and scatter mapping approximates the source.
Source tint curves and custom bloom filters are unsupported.

SkyBox2D reads a Layer0 SkyTexture from a text VMAT and expects an
equirectangular panorama. PNG, JPEG, TGA and EXR files can load from Assets.
Alternatively pass a `resolveSky` callback returning a PanoramaSkyMaterial.
The global environment and camera-specific glow environments share the
sky. Colored tints use approximate luminance. Cubemap layouts and PFM
images require conversion.

For static materials `SboxModels.ResolveMaterial` reads text VMAT Layer0
and loads project-relative PNG, JPEG and TGA textures. ModelDoc material
names, remaps and default overrides can select these materials. To reuse
imported textures, provide a texture callback to the constructor. To load
a single material from text use `SboxModels.ParseMaterial`. Custom shader
programs, dynamic expressions and additional layers need manual conversion.

`Sandbox.CharacterController` creates a Y-up CharacterBody3D with a capsule
and a script-driven `CharacterController` component. In a physics tick,
call `Accelerate` with the desired velocity in metres per second, add
gravity to `Velocity` and call `Move`. Use `Punch` to jump, `ApplyFriction`
to slow down, `TraceDirection` to sweep the capsule or `MoveTo` for a
single displacement. Ground and step behavior uses MoveModeWalk. Set
collision masks explicitly for projects using tag-based collision rules.

`NavMeshAgent.MoveTo` takes a world destination in metres. Supply a baked
Iron navigation region. The agent retains a pending goal while the map
synchronizes. A missing route remains pending until a route becomes
available or you call `Stop`. Use `SetPath` for explicit waypoints or turn
off `UpdatePosition` and read `WishVelocity` to drive your own mover.
Custom link traversal and s&box area lists require manual setup.

For Box2D, implement `Component.ICollisionListener` on a physics body
component using the `Collision2D` start and update overloads and the
`CollisionStop2D` stop overload. Contact positions use pixels. Attach a
`Trigger` to an Area2D and implement `Component.ITriggerListener` with
`TriggerContact2D` for attachment pairs or Node for one event per object.
See `Contacts2DTest.cs` for compound shapes and removal during contact.

For Box3D collisions, implement `Component.ICollisionListener` on a gameplay
component and handle `OnCollisionStart`, `OnCollisionUpdate` and
`OnCollisionStop`. Events identify the two shape attachments. Contacts
provide the point, normal, velocity and impulse. Use
`collision.Other.GetSurface(scene)` to look up the imported surface.

Walk mode uses a native Box3D stair probe to skip allocation of query
resources and result dictionaries for the initial wall check. Descendant
colliders fall back to the hierarchy-aware scene trace. Step height,
floor angle, headroom and landing checks still apply.

On a PhysicsBody3D, set `CollisionUpdateEventsEnabled = false` to
receive just starts and stops. Setting `CollisionEventsEnabled = false`
ends active listener contacts and suppresses further delivery. These
settings leave physical response and native Box3D shape flags unchanged.

For generated 3D triggers, implement `Component.ITriggerListener` and
handle `OnTriggerEnter`, `OnTriggerStay` and `OnTriggerExit`. Use the
`TriggerContact` overload for individual attachment pairs and retained IDs
after a collider is freed. See `ContactsTest.cs` for examples.

The importer binds fixed, hinge, slider, ball, spring, wheel, control and
upright joints after loading the hierarchy. Wheel settings include suspension,
spin motors, steering and travel limits. Control joints use Box3D motor
velocity targets and springs. Upright joints use parallel axes.
`Sandbox.PhysicsFilter` suppresses collisions between linked bodies.
See `JointadvancedTest.cs` for sample definitions and lifecycle tests.
A joint can target another body by GUID or attach to the world. Hinge and
slider motors accept velocity and position targets. Ball joints support
rotation and angular velocity targets, friction, swing and twist limits.
Check warnings for missing endpoints and unsupported motor settings.
See `JointsimportTest.cs` and `ModelimportTest.cs` in the gameplay suite.

The caller owns the detached root until attaching or freeing it. Each
imported child has the root as its scene owner, so `PackedScene.Pack`
can serialize the hierarchy. `Objects` maps original GUIDs to nodes.
Positions in inches convert to metres, with forward, left and up mapped
to -Z, -X and +Y. The importer maps transforms, tags, rigid bodies with
axis locks, gravity and continuous collision settings, triggers, cameras,
point, spot and directional lights, and resolved meshes. Light energy and
spotlight falloff are approximate. Colliders include boxes, spheres,
capsules, hulls and models. Model colliders use the resolved render mesh,
with triangle surfaces for static bodies and one convex hull for moving
bodies or triggers.

`Sandbox.SoundPointComponent` imports as a gameplay component with
`StartSound()`, `StopSound()` and `IsActive`. It follows its owner in 3D
or plays through a nonpositional player for UI and `Force2d` sounds.
`PlayOnStart` runs each time the component becomes enabled. `StopOnNew`
allows a new start to interrupt playback. Repeat intervals run from the
start of a clip, so set `Repeat = false` before stopping permanently.
Sound and distance overrides apply during playback. Distance uses metres.
A mixer name selects the corresponding Iron audio bus or falls back to Master.

`LoadProject` reads raw WAV, Ogg Vorbis and JSON `.sound` files under Assets.
For `.vsnd` references, provide a sibling WAV or Ogg file with the same
base name. The importer reads event clip lists, forward, backward and random
selection, volume and pitch ranges, UI mode, mixer and attenuation distance.
It uses Iron's distance falloff and immediate stops. Custom falloff curves,
acoustic simulation, source mixer graphs and compiled sounds need separate
conversion. Local files have size limits of 1 MiB per event, 16 MiB per
clip and 64 MiB total per import. Paths must be relative and may not traverse
parent directories or symbolic links inside Assets.

To supply an existing `AudioStream`, pass a `resolveSound` callback.
`LoadProject` consults it before local loading for events and individual
clips. `Parse` and `Load` only resolve the component's direct reference
through the callback. Missing sounds produce warnings.

```csharp
var scene = SboxScene.Load("res://room.scene", resolveSound: path =>
    path == "sounds/switch.sound" ? GD.Load<AudioStream>("res://switch.wav") : null);
AddChild(scene.Root);
```

`Sandbox.Prop` imports the model as a mesh with static triangle collision
or a moving convex hull unless explicit renderers or colliders exist.
Tint changes apply to copies of standard materials. The original shared
materials remain unchanged. The `sbox_prop_health` metadata records the
initial health. Positive health adds a `Prop` component that handles damage
and breaking. An explicit scene `Health` value overrides ModelDoc
`prop_data.health`, including zero for an unbreakable object. SceneInformation stores
the title, description, author, group, tags and changes on a metadata node.

`LoadProject` follows nested prefab paths under the project's Assets
folder and the supplied asset mounts. With `Load` or `Parse`, pass a `resolvePrefab` callback that returns
JSON by relative asset path or null if missing. Both string and object
path references are supported. Each import caches the templates. The
importer applies object additions, removals, moves and direct property
overrides, then remaps IDs and references per instance. Missing instance
mappings receive new GUIDs. Paths containing parent traversal, cycles and
excessive nesting are rejected. See `PrefabTest.cs` for repeated instances.

`SboxModels.ResolveTexture` reads 2D VTEX source descriptors using local
images. Supported sources include imagefile JSON, sequences and older
single-input KeyValues2 descriptors. `ResolveTextureSequence(path, index)`
returns ordered frames and looping metadata for a selected sequence.
Compiled `.vtex_c` references need a matching source file or a texture
resolver. Binary-only textures, cube maps, multiple DMX inputs and
advanced processing filters still require conversion.

Version 9 ActionGraph events on enabled components compile to gameplay
nodes during import. They run on the owner’s enabled, start, update, fixed
update, disabled and destroy callbacks. The supported subset follows input
signals to property writes and resolves local components, scene GUIDs and
the game object transform. Typed expressions include property reads,
constants, color and vector constructors, rotations, random values,
distance, dot and cross products, interpolation, movement toward a
target, input actions, analog motion and frame delta. Writable properties
include local and world transforms, model tint, light color and camera
field of view. Positions in
the source graph use inches. Each tinted mesh gets its own material copy.

The `if` node runs the chosen branch before its continuation. The `all`
node starts branches in index order and waits for all to finish before
continuing. `time.delay` and `time.delayobj` use scaled seconds, respect
pause and cancel when the scene changes. The object variant also cancels
if the target is destroyed. Each graph can have 256 invocations pending.
`DroppedExecutionCount` records additional invocations discarded at that
limit. Conditional expressions,
logical AND and OR evaluate only the required inputs. Supported math
includes scalar comparisons, arithmetic, trigonometry and clamping.
Synchronous graphs support `while`, `forrange` and `foreach` over literal
arrays. The latter two expose `body.value` inside the loop, and `foreach`
also exposes `body.index`. Loops share a budget of 1,024 iterations per
invocation. Exhausting the budget stops that invocation, preserves prior
writes and increments `LoopLimitCount`. Custom cancellation tokens,
dependencies between parallel branch writes, loops mixed with delays,
arbitrary enumerables and switch nodes require a script.

Version 9 event-local variables accept Single, Int32, Boolean, Vector3,
Color and Rotation. Both `VarName` links and `var` nodes are supported.
Each event begins with the declared defaults. Numeric variables and
scalar properties accept assignment, addition, subtraction, multiplication,
division, increment and decrement. Vectors and colors also support addition
and subtraction. Only the selected branch changes local values.

Inspect `scene.Warnings` for skipped graphs. Unsupported nodes, persistent variables,
cyclic links and missing targets skip the affected graph. This importer
does not load scripts, invoke arbitrary methods or implement the visual
graph editor. See `ActiongraphTest.cs` for a scene round trip and reference
resolution.

To bind custom scripts, port the behavior to a compiled Iron gameplay
component and register its serialized name before adding the scene to
the tree. Bindings are explicit. Scene data cannot name a script to load.
For example, given a `SwitchDriver` component with a `Node? Target` property,
use the following code on the detached scene.

```csharp
var types = new SboxComponentRegistry()
    .Register<SwitchDriver>("Game.SwitchDriver", (driver, data, imported) =>
    {
        driver.Target = imported.ResolveReference(data.GetProperty("Target"));
    });
int bound = scene.BindComponents(types);
AddChild(scene.Root);
```

To use the standard conversion rules, omit the callback and mark writable
fields or properties on the registered type with `[Property]`. For example,
`[Property(Name = "Target")] public Node? Destination { get; set; }`
resolves an object or component reference. Scalars, enums, GUIDs, colors,
quaternions, vectors and one-dimensional arrays are supported. Lists, sets, dictionaries,
`NetList` and `NetDictionary` can contain supported values, including
nested collections. Use `[Property, DefaultValue(3)]` on an integer
property to supply a fallback for an omitted value. Without
a fallback, omitted members keep their initializers. Vector3
values convert from source inches to Iron metres. Use
`[Property(VectorMode = SboxVectorMode.Direction)]` for axis conversion
alone or `SboxVectorMode.Raw` to keep all three values. Add `[Export]` for
Iron scene serialization. An explicit callback replaces automatic binding.

Binding attaches all registered instances before initializing any of them,
so references can point to later components. On failure the batch removes
the newly attached components and GUIDs. Limit initialization callbacks
to their own component. Changes made to unrelated objects are not reversed.
Unregistered components remain available for inspection in
`UnhandledComponents`. See `RegistryTest.cs` for cyclic references.

`UnhandledComponents` retains the owner and JSON of each unknown component.
Use `scene.ResolveReference(data.GetProperty("Target"))` to look up a
serialized game object or component after the full hierarchy has loaded.
The method returns null for missing nodes. Custom behavior still requires
game code. Scripts, project dependencies, network settings, map contents
and nested property paths need separate
handling. Disabled objects and components are skipped. Unknown components
and unresolved models generate warnings. Individual unrecognized properties
are ignored.

### Inventories, loadouts and ammo

Attach one `BaseInventoryComponent` to a player or container. Give each
item its own scene root with one `BaseInventoryItem` component. Derive
from the item class to implement `OnEquipped`, `OnHolstered`, `OnControl`
and pickup or switching rules. Use a 3D collision body for a world pickup.
The item can live on that body or on its parent.

```csharp
var inventory = this.AddComponent<BaseInventoryComponent>();
inventory.MaxSlots = 6;
inventory.PickupMode = BaseInventoryComponent.PickupBehaviour.Use;
inventory.AutoSwitchOnEmpty = true;
inventory.StartingScenes = new[] { GD.Load<PackedScene>("res://pistol.tscn") };
inventory.UsesLoadout = true;
inventory.ActiveItemChanged += (previous, next) => GD.Print(next?.DisplayName ?? "Empty");
```

Configure a starting loadout before the first tick. `GiveOnStart` defaults
to true. `GiveLoadout()` also works on demand and grants the configured
items and ammo again. Use `StartingItems` for live node templates and
`StartingScenes` for packed scenes. `Pickup` clones a node, packed scene or
scene path. `Add` moves an existing item into the inventory without
selecting it. `PickupWorldItem` checks pickup permission and automatically
selects a first or higher-value item. Choose `Use` for a press controller,
`Touch` for a 3D radius check every quarter second or `None` for scripted
pickup. A dropped item has a two-second pickup delay on its previous owner.

Hotbars use one item per slot, falling back from `PreferredSlot` to the
first free slot. `InventoryBehaviour.Buckets` shares slots by category and
orders each group by ascending `SlotOrder`. Inspect `Items`, `GetSlot`,
`GetSlotItems`, `GetItem<T>()` and `FindEmptySlot()`. `MoveSlot` swaps
occupied hotbar slots. Configure the mode and slot count before adding items.

Use `Switch(item)`, `Switch(item, allowHolster: true)`, `ForceHolster()`
or `SwitchToBest()` for selection. A higher `Value` wins among usable items
that do not report `ShouldAvoid`. Only the equipped item receives
`OnControl`. Enable `ManualPumping` and call `Pump()` to drive it yourself.
Holstered roots are hidden and disabled. Carried 3D collision filters
and rigid-body motion are suspended. `Transfer` checks the destination
before changing ownership, `Drop` returns the item to the scene and
restores its collision settings, and `Remove` destroys its root. Use
these methods for ownership changes. Schedule further inventory mutations
after action callbacks return.

```csharp
var shells = new BaseAmmoResource { Title = "Shells", MaxReserve = 40 };
inventory.StartingAmmo.Add(new BaseInventoryComponent.AmmoGrant(shells, 12));
var pickup = GetNode<Node3D>("ShellBox").AddComponent<BaseAmmoPickup>();
pickup.AmmoType = shells;
pickup.Amount = 8;
```

Share a resource instance or resource path across weapons and pickups.
`GiveAmmo` returns the quantity accepted up to `MaxReserve`. `TakeAmmo`
returns the quantity removed. `SetAmmo` explicitly sets any nonnegative
reserve. Ammo pickups consume no slot and remain in the world when full.

### Replicating inventory state

Put the inventory on a networked holder with the same node path on every
peer. Attach it before spawning the holder, or include it in the holder's
packed scene. The holder needs `NetworkMode.Object` for ongoing updates.
Assign ownership to the connection allowed to request changes. Every peer
that can see the holder receives its inventory contents. Use network
visibility rules if this data should be private.

Read `inventory.Snapshot` for a point-in-time HUD view on either side.
The host synchronizes a single versioned field with the slot mode, capacity,
ordered item IDs and labels, selection and ammo. `ActiveId == Guid.Empty`
means holstered. Use `SnapshotReceived` to redraw on receipt. Set a matching
`BaseAmmoResource.AmmoId` on both peers for ammo created in code, or use
resources with a shared path. `GetAmmo` reads the received reserves.

```csharp
var view = inventory.Snapshot;
if (view.Items.Count > 0)
{
    var item = view.Items[0];
    inventory.RequestSwitch(item.Id, false);
}
```

Call `RequestSwitch(id, allowHolster)`, `RequestMoveSlot(id, from, to)`
or `RequestDrop(id)` from the owning player's SDK-compiled C# code.
These reliable host RPCs use stable IDs. The host checks current ownership,
slot contents and item rules. Clients wait for the next snapshot before
displaying a change. The host runs pickup checks, loadouts, ammo consumption
and item controls. Direct mutations on replicas are ignored.

The client view contains data only. Live `Items`, `ActiveItem` and derived
item scripts belong to the host. Replicate equipped visuals and world
pickups separately. Use the same SDK version on every peer. Inventory
snapshot version 2 adds an item factory key. Version 1 snapshots remain
readable for display.

### Saving inventory and promoting a replica

Assign each item prefab a stable `BaseInventoryItem.ItemKey`. Register
factories in game code and list each supported ammo resource. A factory
must return a fresh detached root with one enabled item component. The
loader never treats a saved key as a scene path or type name.

```csharp
var catalog = new InventoryCatalog();
catalog.ItemFactories.Add("torch", () => torchScene.Instantiate());
catalog.AmmoTypes.Add(batteries);
inventory.MigrationCatalog = catalog;

// Store these bytes in your game's save file.
byte[] bytes = inventory.SaveInventory(catalog);

// Load on the main thread, offline or on the host.
if (!inventory.TryRestoreInventory(bytes, catalog, out var error))
    GD.PushWarning(error);
```

Save an idle authoritative inventory. Load into an active holder. The
version 2, 3 or 4 payload preserves mode, capacity, item IDs, slots, ordering,
labels, values, drop permissions, selection and ammo. Factories supply
icons, preferred slots and custom script state. Save any additional
gameplay state separately. Use a stable ammo ID or resource path. Reserves
must fit each type's `MaxReserve`. The save format allows up to 4 MiB,
4096 slots, 4096 items and 4096 ammo entries. Invalid mappings or reserves
cause `SaveInventory` to throw. Loading checks the data and stages all
factory roots before replacing the old inventory. Restoration skips pickup
rules and automatic starting grants. Keep factories free of side effects
and lifecycle callbacks nonthrowing.

On each potential host, set `MigrationCatalog` before migration. When the
network session raises `OnBecameHost`, the new host uses its last received
snapshot to restore live items. A missing catalog or failed restore leaves
the snapshot readable and the holder read-only. After fixing the catalog
or enabling the holder, call `inventory.TryPromoteReplica(catalog, out var error)`
on the new host to retry.

### Weapon fire and reloading

Use `BaseCombatWeapon` on a dedicated item root. Give the holder a
`Node3D` and a `BaseInventoryComponent`. Aim follows the holder's active
`PlayerController.EyeTransform` or the holder's forward axis. Assign
`AimSource` to use a specific world transform. The host must have the
current aiming pose.

```csharp
var weapon = weaponRoot.AddComponent<BaseCombatWeapon>();
weapon.ItemKey = "tool";
weapon.PrimaryAmmoType = cells;
weapon.ClipMaxSize = 6;
weapon.StartingAmmo = 18;
weapon.Damage = 12;
inventory.PickupWorldItem(weapon);
```

Run pickup on the host. On the owning player, submit the selected ID
from input code. The example assumes both input actions are mapped.

```csharp
var id = inventory.Snapshot.ActiveId;
if (id != Guid.Empty && GameInput.Pressed("attack1"))
    inventory.RequestFirePrimary(id);
if (id != Guid.Empty && GameInput.Pressed("reload"))
    inventory.RequestReload(id);
```

Each reliable owner request carries only the item ID. The host checks
selection and coalesces repeated requests per physics tick. For local
gameplay or AI, call `FirePrimary()` during physics. It returns true for
a fired shot, including misses. The host traces a ray or a sphere for
positive `Radius`, ignores the holder hierarchy, calls `TraceAttack` with
the bullet tag and publishes `Shot`. Distances use metres. `Force` sets
the damage impulse metadata. The receiver decides how to apply it.

`Clip1 = -1` initializes a full magazine. A null ammo type supplies infinite
reserve. Set `UsesClips = false` to spend reserve directly or
`UsesAmmo = false` to fire without spending. A weapon grants starting
ammo once when acquired with an empty reserve. Reload transfers available
rounds after `ReloadTime` seconds of scaled physics time. Incremental mode
loads one round at a time. Holstering cancels the reload. Firing can
interrupt it when `CanCancelReload` is set and a round is available.
An empty trigger starts a reload if `AutoReload` is enabled.

Secondary fire is disabled by default. Configure it before pickup and use
the same settings in the inventory factory. This example gives the second
trigger a two-round magazine and a horizontal fan of five pellets.

```csharp
weapon.SecondaryFire = BaseCombatWeapon.SecondaryMode.Independent;
weapon.SecondaryAmmoType = shells;
weapon.SecondaryClipSize = 2;
weapon.SecondaryDamage = 6;
weapon.SecondaryPellets = 5;
weapon.SecondarySpread = new Vector2(4, 0);
weapon.SecondaryDelay = 0.5f;
```

From the owning player's input code, call `inventory.RequestFireSecondary(id)`
for a mapped action such as `attack2`. Local host code can call
`FireSecondary()` during physics. Each trigger has its own cooldown.
`SecondaryMode.Shared` spends from the primary magazine or its direct
reserve. In independent mode, `SecondaryDefaultClip = -1` starts full.
Set `SecondaryClipSize = -1` to draw directly from the second reserve.
Grant reserve ammo via `GiveAmmo`. The same ammo type can supply both
magazines. Reload fills the primary first and uses the remaining reserve
to top up the secondary. Incremental loading applies to the primary.

Set `Pellets` and `Spread` for the primary trigger. Both triggers accept
1 to 128 pellets and horizontal and vertical spread half-angles from 0
up to but excluding 90 degrees. The host samples an elliptical cone
and spends one round per volley. Each pellet gets a separate trace,
damage dispatch on hit and `Shot` notification. Multiple pellets hitting
one target can trigger multiple damage callbacks. Hits carry the
`bullet` tag, plus `buckshot` for multi-pellet volleys and `secondary`
for the second trigger.

Weapon inventories use snapshot version 3, or version 4 with independent
secondary ammo. HUDs can read `ItemState.Clip1`, `Clip2` and `IsReloading`.
A null `Clip2` means no independent supply. Saving and host migration
preserve both magazine counts and reserves and restart an active reload
with the factory's settings. Cooldown progress and pending input are
transient. Client prediction and audiovisual effects are outside this
implementation.

### Area triggers and damage zones

Attach one `Trigger` component to a monitoring `Area2D` or `Area3D` with
a collision shape. Configure the area's collision mask for the bodies or
monitorable areas you want to detect. Active components on the area or its
descendants can implement `Component.ITriggerListener`.

```csharp
public partial class Checkpoint : Component, Component.ITriggerListener
{
    public void OnTriggerEnter(Node self, Node other) => GD.Print(self.Name, " entered by ", other.Name);
    public void OnTriggerExit(Node other) => GD.Print(other.Name, " left");
}
```

Both callbacks accept either the other node alone or the monitoring area
and the other node. Events correspond to bodies or areas, independent of
their shape count. Use `trigger.Touching` for a snapshot of overlapping nodes.
Re-enabling the component restores existing overlaps without replaying entry
events. Callbacks run inside the native area signals, so defer changes to
physics objects that require an unlocked space.

```csharp
var zone = area.AddComponent<TriggerHurt>();
zone.Damage = 7;
zone.Rate = 0.5f;
zone.DamageTags.Add("heat");
zone.Include.Add("player");
zone.Exclude.Add("safe");
```

`TriggerHurt` adds or reuses the area's `Trigger`. On the host, it calls
`OnDamage` directly on each distinct active `Component.IDamageable` on the
overlapping objects and their ancestors. It bypasses the scene-wide
`TakeDamage` events. The cooldown in seconds is shared by the zone and resets
only when a target is hit. Zero applies damage every physics step. A nonempty
`Include` requires any matching tag on the receiver's owner. A matching
`Exclude` tag always prevents the hit. The hit origin is the area's world
position, with Z set to zero for 2D.

### Health and breakable props

Attach `HealthPool` to a character for a host-side damage receiver. A positive
hit consumes armour and then health. `Heal(amount)` restores living targets up
to `MaxHealth` and returns the amount restored. The game decides what happens
to a dead character. Use `TakeDamage` or `TraceAttack` for cancellable scene
events. Direct calls to `OnDamage` bypass these events.

```csharp
var pool = character.AddComponent<HealthPool>();
pool.Armour = 20;
character.TakeDamage(new DamageInfo(25, attacker, weapon));

var prop = crate.GetOrAddComponent<Prop>();
prop.Health = 40;
prop.OnPropBreak = () => GD.Print("Crate broke");
crate.TraceAttack(new DamageInfo(45, attacker, weapon));
```

`Prop` tracks `LastAttacker` and calls `OnPropTakeDamage` before subtracting
damage. An uncancelled death calls `OnPropBreak` once, clears collision layers
and masks, and queues the owner for deletion. Call `Kill()` to force a break.
Use the callback for custom debris and sounds. Automatic model break pieces,
asset effects and network replication of prop state are unavailable.

Text ModelDoc `prop_data` can also specify `flammable`, `explosive`,
`explosive_damage`, `explosive_radius` (inches converted to metres) and
`explosive_force`. A flammable prop that survives a hit starts taking fire
damage. Hits tagged `impact` ignite it only above half its current health.
Explosive props break on any tagged impact and apply a single blast on the
next physics tick. Game code supplies impact hits.

### Blast and fire damage

Attach `RadiusDamage` to a 3D origin. It fires once on the first physics
tick after enabling. To control timing explicitly, set
`DamageOnEnabled = false` and call `Apply()` during a physics tick.

```csharp
var blast = origin.AddComponent<RadiusDamage>(false);
blast.Radius = 6;
blast.DamageAmount = 80;
blast.DamageTags.Add("explosion");
blast.Attacker = player.GameObject;
blast.Ignore = player.GameObject;
blast.Enabled = true;
```

The blast queries 3D bodies and areas, then hits each active damageable
component on their 3D owners and ancestors once. Damage falls linearly to
zero at the radius, measured in metres from the blast to the receiver's
origin. `Ignore` excludes an entire subtree. Occlusion uses one sight line
to the combined collider bounds of each target. Boxes, spheres, cylinders
and capsules supply their extents. Other shapes contribute their origins.
Triggers and objects tagged `trigger`, `debris`, `player` or `npc` do not
block sight. Set `Occlusion = false` for damage through walls or
`PhysicsForceScale = 0` to suppress rigid-body push. The static
`RadiusDamage.ApplyDamage(world, center, radius, damage)` accepts an
existing `DamageInfo` and preserves it across hits.

Attach `FireDamage` to a burning object or child flame. The nearest owner
with active damageables receives one fifth of `DamagePerSecond` every
0.2 seconds, starting after 0.1 seconds. Hits carry `fire` and `burn`
tags. Disable the component to stop burning. Like `TriggerHurt`, both
components call `OnDamage` on the host and bypass scene-wide damage events.

## Walking game object hierarchies

With `IronGameplay` enabled, import `Iron.Gameplay` to traverse ordinary
nodes as game objects. `node.Children` lists direct children in scene order.
`node.GetNextSibling(enabledOnly: true)` finds the next enabled sibling.
Both skip component nodes and nodes queued for deletion.

```csharp
foreach (var part in player.GetAllObjects(enabled: true))
{
    if (part.Tags.Has("equipment"))
        GD.Print(part.Name);
}
```

`GetAllObjects` yields the starting node first, then snapshots its descendants
in depth-first order. Passing `true` skips branches rooted at a node with
`ProcessMode.Disabled`, including the starting node. Passing `false` includes
disabled branches. Changes after the snapshot do not reorder the remaining
visits. Freed or individually queued nodes are skipped.

`node.Root` returns the highest ancestor directly below the current scene, or
`null` outside that hierarchy. A direct child of the scene has `IsRoot` set to
`true` and is its own root. `part.IsAncestor(player)` and
`player.IsDescendant(part)` both ask whether `part` belongs to the player's
subtree. Both tests include the object itself.

### Moving objects

For a live `Node2D` or `Node3D`, `SetParent` preserves the world transform by
default. Assigning `Parent` keeps the local transform. A null destination places
the object directly under the current scene.

```csharp
weapon.SetParent(hand);
weapon.Parent = holster;
anchor.AddSibling(weapon, before: true);
weapon.SetParent(null);
```

Use the named argument `before:` or call
`Iron.Gameplay.GameObject.AddSibling(anchor, weapon, true)`. A positional call
such as `anchor.AddSibling(weapon, true)` selects Godot's built-in method,
where the boolean controls naming. For detached hierarchies, use
`keepWorldPosition: false`. A move that would create a cycle throws
`InvalidOperationException`.

After a parent change, active components on the moved object receive
`OnParentChanged(Node? oldParent, Node newParent)`. Reordering within the same
parent skips this callback. Moving between active parents preserves component
activation and pending gameplay waits for the whole subtree. Moving under a
disabled parent deactivates components that inherit its process mode and
cancels their waits. These lifecycle guarantees apply to the gameplay helpers.
Direct calls to Godot's `Reparent` still follow native tree exit and entry rules.

### Destruction and temporary effects

Call `node.Destroy()` to queue an owner and its remaining subtree for deletion
at the end of the frame. `node.IsDestroyed` becomes true when destruction
starts and stays true after deletion. `node.DestroyImmediate()` frees the
hierarchy synchronously. Use it only when the tree is unlocked and no code
still needs those objects. Both helpers protect the current scene and tree root.

Before deleting an owner, the gameplay helpers call `OnParentDestroy()` on
the components of its direct child objects, including disabled components.
A child can survive by calling `GameObject.SetParent(null)` in this callback.
The helpers then visit the remaining branches. `Component.DestroyGameObject()`
uses the same path. Direct Godot calls to `QueueFree()` or `Free()` bypass
these rescue callbacks.

For a timed effect, attach a `TemporaryEffect` to the node that should expire.

```csharp
var lifetime = trail.AddComponent<TemporaryEffect>();
lifetime.DestroyAfterSeconds = 0.5f;
lifetime.BecomeOrphan = true;
```

The timer starts each time the component becomes active and uses scaled
update time. By default it waits past the deadline while an active component
on the owner or its descendants implements `Component.ITemporaryEffect` and
reports `IsActive`. Set `WaitForChildEffects = false` to skip that check.
`BecomeOrphan` moves the effect to the current scene when its parent is
destroyed and calls `DisableLooping()` on effect implementations in its
subtree.

Call `NativeEffect.TrackHierarchy(trail)` after assembling the effect to
register native players with `TemporaryEffect`. This attaches one tracker to
each supported node, including the root. Call it again after adding children,
or use `player.GetOrAddComponent<NativeEffect>()` for a single node. To stop
loops explicitly, call `Component.ITemporaryEffect.DisableLoopingEffects(trail)`.

- CPU and GPU particle nodes in 2D and 3D stop emitting when asked to end a
  loop. One-shot bursts finish normally. Only visible particles delay cleanup.
  For looping GPU emitters, the tracker estimates how long the remaining
  particles will live by counting down one lifetime at the emitter's speed.
  A speed of zero pauses that countdown.
- `AnimationPlayer` and all three audio player types report playback state.
  Loop shutdown stops the current looping animation or looping WAV, MP3,
  Ogg Vorbis or playlist playback. Shared resources keep their loop settings.
  One-shot playback continues.
- For custom streams or other effect types, implement
  `Component.ITemporaryEffect` to report activity and handle loop shutdown.

## Cloning nodes and spawning prefabs

With `IronGameplay` enabled and `using Iron.Gameplay;`, call `Clone` on a live
owner node or a `PackedScene`. To spawn from a resource path, use
`Iron.Gameplay.GameObject.Clone`. A missing path returns `null`. The clone
joins the current scene unless you specify a parent.

```csharp
var spawn = new CloneConfig(
    new Transform3D(Basis.Identity, new Vector3(0, 2, 0)),
    parent: this, startEnabled: false, name: "Scout");

var scout = Iron.Gameplay.GameObject.Clone("res://scout.tscn", spawn);
if (scout != null)
{
    scout.Tags.Add("ally");
    scout.ProcessMode = Node.ProcessModeEnum.Inherit;
    var wingmate = scout.Clone(new Vector3(3, 2, 0));
}
```

A nonidentity spawn transform requires a `Node3D` root and is local to the
chosen parent. A live clone inherits the source scale and takes its position
and rotation from the spawn transform. With no transform, it starts at the
parent's origin with identity rotation. A packed scene also keeps its authored
position as an offset and composes its rotation with the spawn rotation.

`startEnabled: false` disables processing. The clone remains visible and
`OnAwake` still runs on tree entry. Set `ProcessMode` to `Inherit` to resume
processing when the parent is active.

Live cloning copies the hierarchy, scripts, tags and serialized properties.
Direct exported node references within the hierarchy point to their copies.
Required components resolve before `OnAwake`. Runtime-only fields and delegates
are not copied. Resources follow Godot's sharing rules. Cloning does not replicate
network state or import s&box prefab variables and editor links.

## Scene traces

Tag a collider with `floor.Tags.Add("walkable")`. A node inherits its ancestors' tags.
During `_PhysicsProcess` on a Node3D, query the default Box3D server in world coordinates.

```csharp
var down = GetWorld3D().Trace.Ray(GlobalPosition, GlobalPosition + Vector3.Down * 5)
    .IgnoreGameObjectHierarchy(this);
var ground = down.Radius(0.2f).WithTag("walkable").Run();
if (ground.Hit)
    GD.Print(ground.Distance, ground.Normal);
var triggers = down.HitTriggersOnly().RunAll();
```

Builders can be reused. `RunAll()` returns one hit per collider, nearest first.
Each additional hit or rejected collider requires another cast. Use `WithMask(ulong)`
for native layer filtering. Overlaps at the start report `StartedSolid`, zero distance
and a zero normal. Pass identical endpoints for stationary tests. A swept box uses full
dimensions, and a capsule uses total height along local Y. Use `Rotated` for a fixed
orientation or `Shape` for a caller-owned Box3D-compatible convex shape. Node filters
apply to scene nodes, so a raw physics RID has no tags or hierarchy. This API queries
physics geometry only.

For 2D use `GetWorld2D().Trace.Circle(8, from, to).WithTag("wall").Run()`.
Positions and full box sizes are in pixels, and `Rotated` takes radians. Box2D
traces support the same mask, tag, hierarchy, trigger and motion-type filters.
A circle, box or capsule query with identical endpoints tests initial overlaps.
Use `Box(bounds, from, to)` or `Size(bounds)` for offset boxes, passing local
`Rect2` or `Aabb` bounds. Rotation also rotates the offset. The result position
tracks the trace origin. The contact point is reported separately.

## World settings and fluid forces

Call `SpaceTrySetRestitutionIterations` with a per-space solver count from 0 to
63, and `SpaceEnableRestitutionPropagation` to control how restitution spreads
through contacts. Both are available on `Box2D` and `Box3D`. `SpaceTryGetBounds`
returns a padded broad-phase rectangle in pixels or box in metres. An empty
space returns zero bounds. Invalid or locked spaces return false.
`Box3D.SpaceTrySetIsotropicInertiaTolerance` takes a value between 0 and 1.
It affects subsequent mass calculations.

### Recording and replaying native physics

For a headless Box3D check, run the preview tool from the Linux package.
The example captures three seconds of physics at 60 Hz. Use
`--export-linux` to check the standalone game. The `replay` result
includes the native frame count, byte count and first divergent frame.
Exit code 3 means the physics state hash differed during playback.

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --replay-frames 180 --strict
```

For C# use the same methods on `Box2D` or `Box3D`. Call from the main
thread between steps with single-threaded physics dispatch. This
example runs inside an async method on a Node3D in an active scene.

```cs
Rid space = GetWorld3D().Space;
if (!Box3D.SpaceStartRecording(space)) return;
for (int i = 0; i < 60; ++i)
    await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
Box3D.SpaceStopRecording(space);
try
{
    if (!Box3D.SpaceTryGetRecordingInfo(space, out var clip) ||
        !Box3D.SpaceReplaySeek(space, clip.Frames) ||
        !Box3D.SpaceTryGetRecordingInfo(space, out var end)) return;
    GD.Print($"Replayed {end.Frame} steps. Diverged = {end.Diverged}");
    for (int i = 0; i < end.Bodies; ++i)
        if (Box3D.SpaceTryGetReplayBodyTransform(space, i, out var pose))
            GD.Print(pose.Origin);
}
finally { Box3D.SpaceClearRecording(space); }
```

Each space owns one in-memory clip. Starting a new capture replaces the
previous clip. Keep captures short because the log grows with each step
and query. Playback uses an independent native world and up to 16 MiB
of additional keyframes. Clearing the clip or freeing its space releases
these resources. A stopped clip begins at frame zero. Use
`SpaceReplayStep`, `SpaceReplayRestart` or `SpaceReplaySeek` with a frame
from zero through `Frames`. Read `Diverged` after stepping. Body indices
can contain gaps after deletion. They belong to the replay and never
identify live nodes. Poses use pixels in 2D and metres in 3D.

The log captures physics operations. Game scripts, networking and
rendering do not run in the playback world. Native snapshots exclude
world-boundary half-spaces. Box2D also excludes contacts that require
the adapter pre-solve callback, including one-way shapes and collision
exceptions. Incompatible changes or material pair edits during capture
can end it early. Check the recorded length. Keep Iron-specific tuning
constant because the native stream may omit changes. Use the stability
cases `world-replay` and `world-replay-guards` for examples.

### Inspecting recorded collision queries

To see which shapes a ray crossed in Peg Drop, request one replay frame
and cast a ray from 10 metres above the origin to 10 metres below it.

```sh
python3 iron_sbox.py examples/peg_drop/pegs.sbproj --replay-frames 180 --inspect-frame 16 --probe-ray 0 10 0 0 -10 0
```

Use Iron world coordinates with Y pointing up. Omit `--probe-ray` to inspect
only the scene's existing queries. Frame numbers start at 1. The
`inspection` object lists up to 64 queries and 16 hits per query, with
full counts in `queryCount` and `hitCount`. Masks and shape identifiers
are hexadecimal strings so JavaScript clients can read every bit.

In C#, seek or step a stopped recording, then read the current query list
on either backend. This example uses Box3D.

```cs
if (Box3D.SpaceTryGetRecordingInfo(space, out var info))
{
    for (int i = 0; i < info.Queries; i++)
    {
        if (!Box3D.SpaceTryGetReplayQuery(space, i, out var q)) continue;
        GD.Print($"{q.Type} returned {q.HitCount} hits");
        for (int j = 0; j < q.HitCount; j++)
        {
            if (!Box3D.SpaceTryGetReplayQueryHit(space, i, j, out var hit)) continue;
            if (q.HasHitGeometry) GD.Print(hit.Point, hit.Normal, hit.Fraction);
            else GD.Print(hit.ShapeId);
        }
    }
}
```

Queries between steps belong to the preceding step in Box2D and the
following step in Box3D. Use zero-based query and hit indices. The
results reflect native callback order before Iron applies its own filters
and sorting. Shape IDs belong to the replay and may refer to deleted
shapes. Ray and shape casts include hit geometry. Overlaps and mover
planes provide identity only. The native mover cast does not expose its
fraction through the query list. Box2D supplies bounds for AABB
overlaps only. Some operations such as static-only overlaps have no
recording hook. See `Stability.ReplayQueries.cs` for the two frame conventions.

Iron's native Box2D recording format extends version 4.1 to preserve
one-way query masks. Its reader treats old 4.1 filters as two-way.
The managed API keeps recordings in memory.

### Predicting Box2D motion

Call `Box2D.BodyPredictTrajectory(body, 120, 1f / 60, impulse, offset, stopOnContact: true)`
on the main thread between steps. Supply the RID of an enabled dynamic
body, impulse in kg·px/s and a world-axis offset from the center of mass
in pixels. Samples include time, transform, velocities and contact
identities. Invalid requests return an empty array. Each call copies the
whole space and runs up to 600 serial steps, so limit preview frequency.

The copy uses native joints, materials, collision filters and current
loads. Area effects and one-way directions stay fixed. Scripts, static
conveyors and event delivery do not run in the preview.

### Imported physics surfaces and traces

`SboxScene.LoadProject` resolves local `.surface` files. When calling
`Parse` or `Load`, pass `resolveSurface: models.ResolveSurface` and a
`resolveSound` callback for local clips. VMAT and terrain material
references supply surface defaults. Explicit collider settings override
the asset. Static mesh colliders use per-face materials. Dynamic hulls
use the first material and triggers skip physical overrides.

Use the scene that owns the hit to resolve a surface during a physics tick.

```csharp
var hit = scene.Root.GetWorld3D().Trace.Ray(start, end).Run();
if (hit.Hit && scene.GetSurface(hit.MaterialId) is { } surface)
{
    GD.Print(surface.Path, " friction ", surface.Friction);
    scene.PlaySurfaceSound(hit, "FootLeft");
}
```

Scene rays and shape casts return the 64-bit material ID. Starting
overlaps report the attachment default. Missing clips and misses return
null from `PlaySurfaceSound`. The sound uses the base surface when a
child omits that event. Playback ends when the clip finishes or after
30 seconds. Each scene resolves up to 1,024 distinct sound paths.

After instantiating a packed copy, call
`SboxScene.ApplySurfaceMaterials(collider)` for each restored collision
shape once it has a body. Per-surface bounce thresholds, fluid drag
and audio categories are metadata only.

### Box3D mesh materials

Use `Box3D.TrySetMeshMaterialSlots(instance, slots)` to assign one byte per
source triangle of a concave polygon or two per heightmap cell, including
holes, in row-major order. The first triangle touches the minimum X/Z
corner. Backfaces use the same slot. Slot zero is the base material.
Override another slot with `TrySetMeshMaterial`, inspect it with
`TryGetMeshMaterial` or restore inheritance with `TryClearMeshMaterial`.
A different slot map rebuilds the attachment. Replacing the shape or
changing its face count clears the map. See `Stability.MeshMaterials3D.cs`.

For a one-sided 2D terrain surface, call `Box2D.TerrainChainShapeCreate`
with an ordered Vector2 array, then `PhysicsServer2D.BodyAddShape` on a
static body. Order floor vertices left to right. Open chains can use a
pair of ghost vertices to join adjacent chunks smoothly. For a closed
path pass `loop: true`. Replace the shape RID to change the path and
free it with `PhysicsServer2D.FreeRid` after use. Use
`Box2D.TrySetTerrainSegmentMaterial` on the body attachment for per-edge
friction, bounce and material IDs. Segment zero joins the first two
vertices. Multi-hit casts return the nearest edge per attachment.
See `Stability.TerrainChain2D.cs` for setup and cleanup.

Use `Box2D.GrooveJointSetLimits` to change a wheel's signed travel range in
pixels from the first groove endpoint toward the second. Disabling limits
allows unbounded axial travel. `GrooveJointTryGetLimits` reads the configured
stops. Creating the groove again restores its original limits.

For finite static shapes use `Box3D.SpaceIntersectStaticPoint` or
`Box3D.SpaceOverlapStaticShape`. `SpaceOverlapStaticAabb` returns broad-phase
candidates, which can include padding. Use a box shape for an exact geometry
test. Static queries skip dynamic and kinematic bodies, areas and infinite
world boundaries.

Use `BodyTrySetSimulationEnabled` on Box2D or Box3D to temporarily exclude
a body from simulation and queries. Attachments and joints survive. Disabling
clears transient motion and one-step forces. Use `BodyTryGetSimulationEnabled`
to check the state. See the BodyEnabled2D and BodyEnabled3D stability tests.

Use `TrySetShapeCollisionFilter` on Box2D or Box3D with a shape reference
and a `BoxCollisionFilter` containing 64-bit category and mask bits and a
signed group index. Read the effective filter and override flag with
`TryGetShapeCollisionFilter`. Use `TryResetShapeCollisionFilter` to resume
inheriting the owner filter. See the ShapeFilter2D and ShapeFilter3D tests.

Use `TrySetShapeEvents` with a body shape instance and `BoxShapeEvents`
to select contacts, hits and sensors for that attachment. Read or clear
the override with `TryGetShapeEvents` and `TryResetShapeEvents`. Contacts
capture their reporting flags at creation. Either participant can request
hit reporting. See the ShapeEvents2D and ShapeEvents3D tests.

Use `Box2D.BodyGetShapeInstance` or `Box3D.BodyGetShapeInstance` to get the
shape handle for a dynamic body. Apply `TryApplyWind` or `TryApplyBuoyancy` to
that handle each physics tick. For 2D use positions in pixels, velocities in
pixels per second and fluid density in kg/m². For 3D use metres, metres per
second and kg/m³. The unit normal points out of the water. Acquire a fresh
handle after replacing the shape.

## Physics joints

For a 2D linear slide, allocate a RID with `PhysicsServer2D.JointCreate()` and
call `Box2D.JointMakePrismatic(joint, anchor, axis, bodyA, bodyB)` on the main
thread. Supply a world-space anchor in pixels and a nonzero direction. The
axis follows body A. Body B slides along it with the initial relative angle
locked. Omit body B to slide a single body against the world. Creation returns
false for invalid input and leaves an existing joint intact.

Use `Box2D.PrismaticJointSetLimits` and `PrismaticJointSetSpring` for signed
stops and a spring target in pixels from the initial position. Set the motor
speed in pixels per second and force cap in kg·px/s² with
`PrismaticJointSetMotor`. The standard bias, maximum bias speed and maximum
linear force parameters also apply. Read settings and motion with
`PrismaticJointTryGetDrive`. The standard 2D joint type enum has no prismatic
entry, so `JointGetType` returns `JointType.Max` for this native joint.
Release the RID with `PhysicsServer2D.FreeRid(joint)` when finished.

Use `Box2D.GrooveJointSetMotor` and `GrooveJointSetSpring` to drive a wheel on a
groove. Motor speed is angular in radians per second. Use `Box3D.SliderJointSetMotor`,
`SliderJointSetSpring` and `SliderJointSetLimits` for linear travel in metres.
Pass an empty second body RID to `PhysicsServer2D.JointMakePin` for a fixed
world pivot. The single body's motor rotates in the positive node direction.
`Box2D.PinJointSetMotor` and `PinJointSetSpring` configure angular drives with
a torque cap. Pin softness divides the initial constraint frequency by
`1 + softness`. Use `Box2D.DistanceJointSetMotor`, `DistanceJointSetLimits`
and `DistanceJointSetSpringForceRange` on a damped spring for a linear drive.
Set the force range in mass times pixels per second squared. Distances use
pixels. Disabling the spring locks the distance to the rest length.
`Box3D.HingeJointSetMotor` and `HingeJointSetSpring` use radians and newton-metres.
`Box3D.JointTryGetReaction` reads net constraint force and torque directly.

Pins and cone-twist joints can use `Box3D.SphericalJointSetMotor` for angular
velocity in frame A and `SphericalJointSetSpring` for a relative quaternion
target. `SphericalJointSetFriction` sets the same motor to zero speed with a
torque cap, replacing any previous motor target.

Use the standard `SliderJoint3D` angular limits for twist about local X. Equal
bounds fix the angle, inverted bounds free the axis and ordered bounds limit it
in radians. A slider still constrains the other rotations. Set limit
softness, restitution and damping independently for the angular and linear
stops. Motion damping and softness adjust drag along and around the axis.
Orthogonal settings adjust how quickly the pivots and axes realign. Motion
restitution is stored for compatibility. Limit restitution controls rebound.

In the editor, add a `WheelJoint3D` at the centre of the wheel. Set Node A
to the chassis and Node B to the wheel body. Local Y is the suspension and
steering axis and local Z is the spin axis. Both bodies and the joint need
unit scale. The node owns its RID. Set `SpinMotorEnabled` and `SpinMotorSpeed`
on the node and use `Box3D.WheelJointTryGetState(axle.GetRid(), out var state)`
for telemetry. See `misc/iron/examples/wheel_stand` for a scene.

For links, springs and winches use `Box3D.DistanceJointCreate`. See
`misc/iron/box3d_distance.md` for a world anchor example and control units.

For a suspension joint created directly through the physics server, create a wheel from two distinct body RIDs and two
rigid local frames. Chassis frame X is the suspension and steering axis. Wheel
frame Z is the spin axis. The frame origins coincide at rest. For a vehicle
with vertical suspension, rotate both local frames so X points up in world
space. The following assumes the bodies have matching initial orientations.

```csharp
var axes = new Basis(Vector3.Back, Mathf.Pi / 2);
var joint = Box3D.WheelJointCreate(chassis, new Transform3D(axes, mount),
    wheel, new Transform3D(axes, Vector3.Zero));
if (!joint.IsValid) throw new System.InvalidOperationException("Invalid wheel joint");
Box3D.WheelJointSetSuspension(joint, true, 4, 0.8f);
Box3D.WheelJointSetSuspensionLimits(joint, true, -0.2f, 0.2f);
Box3D.WheelJointSetSteeringLimits(joint, true, -0.5f, 0.5f);
Box3D.WheelJointSetSteering(joint, true, 0.25f, 5, 0.9f, 60);
Box3D.WheelJointSetSpinMotor(joint, true, 8, 30);
```

Call these methods on the main thread outside a physics step. Suspension travel
is measured in metres, spring rates in Hz, angles in radians, motor speed in
radians per second and torque in newton-metres. Connected bodies start with
mutual collisions disabled. Use `Box3D.WheelJointTryGetState(joint, out var state)`
to read settings, actual spin speed, steering angle and motor torques. Settings
persist when either body leaves its space. Live readings require both bodies
in the same space. Release the joint with `PhysicsServer3D.FreeRid(joint)`.

Use `Box3D.BodySetContactsReportedDepthThreshold(body, metres)` to filter shallow
contacts from direct body state reports. Zero restores all reports. The threshold
does not affect the collision response or contact hit events.

Both servers expose `JointSetEventThresholds` and `SpaceGetJointEvents` for native
joint reactions. Call these from the main thread between physics steps. A zero
threshold requests every awake joint step and `float.MaxValue` disables a threshold.
The returned snapshot contains the joint RID and final reactions for that step.
A peak in an earlier substep can trigger an event even when the final reaction
is lower. Set thresholds again after replacing a 2D joint. The 3D generic 6DOF
solver is separate and does not emit native joint events.

## Layout

| Path | What it is |
| --- | --- |
| `mono_gd/gd_mono.cpp` | Starts the runtime. Editor and desktop builds find `hostfxr` (see below), initialize it with the `GodotPlugins.runtimeconfig.json` and get the `GodotPlugins` entry points. On Android it initializes CoreCLR directly from `libcoreclr.so` with `coreclr_initialize`. `gd_mono_cache.*` caches managed method pointers. |
| `editor/hostfxr_resolver.cpp` | Locates `hostfxr`: `DOTNET_ROOT` (and `DOTNET_ROOT_<ARCH>`), `/etc/dotnet/install_location`, the default install directories, then the `dotnet` executable on `PATH` (`gd_mono.cpp`). |
| `csharp_script.cpp`, `managed_callable.cpp`, `signal_awaiter_utils.cpp`, `glue/runtime_interop.cpp` | The `CSharpScript` language, managed callables and the native side of the interop. |
| `glue/GodotSharp/` | The managed API: `GodotSharp` (generated bindings are written to `GodotSharp/Generated` by the engine), `GodotSharpEditor`, `GodotPlugins` (assembly load contexts and entry points), `Iron.HotReload*`, `Iron.Networking` and `Iron.Mounting` (also packed into GodotSharp, with the Godot integration in `GodotSharp/Iron/Networking` and `GodotSharp/Iron/Mounting`). |
| `editor/Godot.NET.Sdk/` | The `Godot.NET.Sdk` MSBuild SDK (`Sdk/Sdk.props`, `Sdk.targets`, `Android.props`, `iOS.props`, `iOS.targets`), the `Godot.SourceGenerators` and the `Godot.SourceGenerators.Tests` project. The generators are `IIncrementalGenerator`s built against Microsoft.CodeAnalysis 5.12.0, the Roslyn of the .NET 11 SDK, so they need that compiler or a newer one (`Godot.NET.Sdk` already requires the .NET 11 SDK; a generator built against a newer Roslyn than the user's compiler would fail to load, so do not raise the version past the SDK's). Each registers one source output over the compilation (`GeneratorContext`), so they do not cache per syntax node yet; `NativeDependenciesGenerator` is the one with a fine-grained pipeline. |
| `editor/GodotTools/` | The editor plugin: build panel, solution and project handling, IDE integration and the export plugin (`GodotTools/Export/ExportPlugin.cs`, which runs `dotnet publish`). |
| `build_scripts/build_assemblies.py` | Builds and packs all managed assemblies and copies them to `bin/GodotSharp`. |
| `tests/` | C# test harnesses, see below. |
| `thirdparty/` | The `hostfxr` header and the Android cryptography jar. |

## Building

Install a stable .NET 11 SDK (11.0.101 or later in the 11.0 series).
The repository's `global.json` selects the latest installed 11.0 feature band
for the engine, the Borealis renderer and test commands run from the root.
Run `dotnet --version` from the root to check which SDK will build Iron.

Build the engine with scons (the module is on by default), then generate the glue and
build the assemblies. The editor binary is needed for the glue, and `bin/` must be
the same directory that you pass to the build script:

```sh
scons platform=linuxbsd target=editor
bin/<editor binary>.mono --headless --generate-mono-glue modules/mono/glue
python3 modules/mono/build_scripts/build_assemblies.py --godot-output-dir bin \
    --godot-platform linuxbsd --push-nupkgs-local <dir for the nupkgs>
```

`--generate-mono-glue` takes the glue root (`modules/mono/glue`), not the
`Generated` folder inside it. The script needs the .NET 11 SDK. It builds
`GodotSharp`, `Godot.NET.Sdk`, `Godot.SourceGenerators` and `GodotTools`; add
`--werror` to treat warnings as errors in the `GodotSharp` solution (the Iron libraries and the
glue; the SDK and `GodotTools` builds ignore it) and `--no-documentation` to skip the XML docs.
Packages carry the version in `SdkPackageVersions.props` (`4.8.0-iron.0.2.0`). The Iron suffix keeps the local packages separate from upstream Godot in NuGet caches. A project
that fails restore with NU1202 reads a stale cached copy of that version: use a
clean `NUGET_PACKAGES` folder or run `dotnet nuget locals global-packages --clear`.
The editor and `iron build` remove such a stale copy themselves: before they restore they compare
each `.nupkg` in the feed restore will use with the cached one and remove the cached id and version
when they differ (the editor only once per session). `iron build` takes the feeds from the project's
`NuGet.Config` and says in `notes` when it does not list the engine feed. It also writes the missing
`NuGet.Config` of a fresh clone or git worktree of a project that git ignores (`git check-ignore`, so a `.gitignore` higher up in
the repository counts; without git the project's own `.gitignore`; every project made by Iron): MSBuild resolves `Godot.NET.Sdk` only from the sources of a `NuGet.Config`.
Other projects get the engine feed through `-p:RestoreAdditionalProjectSources` and no new file.

**Package IDs are for Iron's local feed only.** The packages `GodotSharp`, `GodotSharpEditor`, `Godot.NET.Sdk`,
`Godot.SourceGenerators` and `GodotTools.IdeMessaging` use the same IDs as the Godot Foundation's packages on nuget.org.
They exist so that projects, tools and add-ons written for Godot's C# API keep working against the engine's local feed
(`--push-nupkgs-local`). Do not push them to nuget.org (or any public feed) under these IDs: they would collide with, or
pass for, the official packages. Before any public package release, publish under `Iron.`-prefixed IDs and alias the
SDK name. The third-party managed assemblies the editor redistributes carry their own licenses, collected in
`bin/GodotSharp/Tools/licenses` by `build_assemblies.py` (see `THIRD_PARTY_NOTICES.md`).

## Platforms

| Platform | Runtime | Notes |
| --- | --- | --- |
| Windows, macOS, Linux | CoreCLR through `hostfxr` | Verified on Linux. Exported games find the runtime next to the game (self-contained publish) or through `hostfxr`. |
| Android | CoreCLR through `libcoreclr.so` and `coreclr_initialize` | Experimental. arm64, arm32 and x86_64 only, there is no CoreCLR runtime pack for x86. Not run on a device here. |
| iOS | NativeAOT (`iOS.props` sets `PublishAot`), packaged as an xcframework | Experimental, needs macOS and Xcode. The minimum iOS version for the native link is `GodotIosMinVersion` (default 15.0, the same as `platform/ios/detect.py`). Not verified here: compile, link and device runs. |
| Web | none | Not a platform. The engine has no Web build (no `platform/web`) and there is no .NET runtime for the browser, so a Web export could not run any game logic. |

## What C# can reach

The bindings generator writes a C# type for every engine class that is registered with `ClassDB` as core or editor API, is
exposed (not `GDREGISTER_INTERNAL_CLASS` or a runtime class) and is enabled; `misc/iron/smoke/exposure` checks that list
against `ClassDB.GetClassList()`. Classes of the GDExtension API are skipped on purpose: the built-in Box2D and Box3D servers
(`Box2DPhysicsServer2D`, `Box3DPhysicsServer3D` and their direct states) are an extension, so C# reaches their extra features
through the `Box2D` and `Box3D` classes (`GodotSharp/Core/BoxPhysics.cs`) and the settings resources `Box2DWorldSettings`,
`Box3DWorldSettings`, `Box2DBodySleepSettings`, `Box3DBodySleepSettings` and `BoxPhysicsCollisionFilter`. The settings resources
are core API on every platform, so the API hash is the same everywhere; the `Box2D` and `Box3D` wrappers need the adapters (desktop
builds with physics enabled) and return `false` or `0` without them. The 3D renderer is queried through `RenderingServer`
(`GetRendererFeatures`, `ViewportGetRenderInfo`) and the `rendering/borealis/*` project settings, see `drivers/borealis/README.md`.

## Hot reload: one compiler per project

A project's C# is recompiled on save and applied to the running game, in the editor and in games run from it. This is on by default
(project setting `dotnet/hot_reload/enabled`, default true). `IRON_CSHARP_HOT_RELOAD` overrides the setting both ways: `0` turns it off,
`1` turns it on. Only the editor binary reads the setting; an exported project never hot reloads unless the variable is `1`, and neither do command-line tool runs (the Iron CLI, `--export-*`, `--import`, `--build-solutions`, `--doctool`), which keep stdout for their own output (a game the CLI starts reads the setting again). A project whose `.csproj` is not found (a prebuilt assembly, a project file outside `res://` without `IRON_CSHARP_PROJECT`)
loads the plain way with a warning, and so does a project with a module initializer (below). Settings reach the game through environment variables; the editor lists the ones it derived in
`IRON_CSHARP_SETTINGS_ENV` so a game it starts recomputes them from its own settings (a change in the Build menu applies to the next run). Only one process compiles a project:

- The editor owns the persistent compiler. When it runs the game (a debugger session), it sends every update (a metadata delta or a new generation
  directory) to the game as `iron_hotreload:*` debugger messages (`Iron.HotReload/Source/SharedReload.cs`, `ReloadHub` in the editor, `FollowerReloadSource` in
  the game). The game applies what it receives and never compiles.
- Several running games each follow the same compiler. A game that connects late (or lost a message) is sent the newest complete generation and the deltas
  made since; a delta that arrives out of order triggers a resync. A game that cannot apply a delta asks the editor for one complete assembly.
- The compiler builds the project once at start-up (warm-up, diagnostics, the `ZHR0001` generator check) and delivers nothing: a game nobody edits is never
  swapped. The game runs the build it started from, and a delta needs the compiler's own image as its baseline, so the first real change is a complete
  assembly (a swap, whatever the edit; `CompileGroup.StructuralOnNextChange`, which starts no compile by itself) and every change after it is a delta where
  possible. The same holds for the editor's compiler and the games that follow it. A first change that fails to compile keeps this pending. The log line
  `C# hot reload: in-process compiler ready` marks the end of the start-up build.
- A compile error is reported once, by the editor. The game keeps running its last good code.
- A game started without an editor, or whose editor does not answer within 10 s, keeps its own compiler (`.build.lock` still serialises such builds).
- Every compilation logs `C# hot reload: compiled <kind> [pid N]`; a game that follows prints `following the editor's compiler ... this process does not compile`.

### A module initializer turns hot reload off

A module initializer (a `[ModuleInitializer]` method, which gives `<Module>` a `.cctor`; one can also come from a source generator or a package) would run while
a reload generation is only staged and could touch live state, so hot reload does not load such an assembly. The game still starts: it loads the normal way, hot
reload is off for the session (the editor's builds, the games it runs and the assembly reload of the editor all follow; `IRON_CSHARP_HOT_RELOAD_DECLINED=1` carries it
to the native side and to those games), and one warning names the assembly and the fix: remove the initializer, or turn `dotnet/hot_reload/enabled` off for the project.
A reload that adds an initializer to an assembly that was loaded through hot reload is rejected with the same message (`ModuleInitializerException`) and the running
generation keeps running; the next save without the initializer applies. `Iron.HotReload.Tests` (`ModuleInitializer`) covers the load and the rejection, `run_live.py`
covers the fallback in a real game (`--module-initializer`).

### What a reload tells you

Like s&box's `hotload_log`, a reload that migrates live objects says what it could not keep: a removed field, a field whose type changed,
a dictionary entry dropped because its key came from a removed type, and types that were slow or large to migrate (candidates for
`[SkipHotload]`). The project setting `dotnet/hot_reload/log_level` (`off`, `warnings` which is the default, `verbose`; the environment variable
`IRON_CSHARP_HOT_RELOAD_LOG` overrides it) picks how much. `warnings` shows warnings, errors and slow types; `verbose` adds informational entries and a
summary line. The game prints each note after the `C# hot reload Applied:` line (`push_warning` for warnings, `push_error` for errors). The notes also travel in the
status message to the editor (`ReloadReport.MigrationNotes`, one more field at the end of `iron_hotreload:status`), which lists them in the MSBuild panel's
problems next to compile diagnostics and in the reload status tooltip. A delta changes no objects and has no notes.

### Edit and Continue additions and assets

- **Lambdas, closures and generics in a delta.** A body edit that adds a lambda, a closure or a state machine adds members to the module, and a
  save that adds anything is a structural build (a new assembly and a swap): CoreCLR on .NET 11 crashes with an AccessViolation once code that a delta
  changed has run and a delta adds members, and no narrower rule held. Random edit sequences (`Iron.HotReload.Compiler.Tests`, `DeltaAddsAreRefused`) crashed it
  for a lambda added after an earlier delta, after an edit of another member or of a lambda in the type's shared `<>c` class, replaced by another in the same member,
  added back after a removal, and a static lambda added to code that had only run; editing, removing and renaming bodies never did. Edits that only change
  bodies stay deltas. The applier refuses the same deltas: `DeltaAdditions` (one file, linked into `Iron.HotReload.Compiler`) is the one definition of what a delta
  log may not contain (a new type, method or field row, and any `AddMethod`/`AddField`/`AddParameter`/... operation), so a delta that is refused here is refused
  there, whoever made it, and the game swaps. A lambda that is replaced or added back without adding a row cannot be told from a body edit in the metadata; only the
  compiler can refuse that one, from the source, and does. `Iron.HotReload.Delta.Tests` makes its deltas with the compiler's own `ModuleState` and checks that
  the ones the compiler refuses to make are refused by the applier when Roslyn makes them anyway. The capabilities a delta needs travel with it
  (`ReloadDelta.RequiredCapabilities`, also over the debugger channel) and the applier in the game refuses with `MissingCapability` what its runtime cannot do.
  Generic methods and members of generic types are patched in place when the runtime reports `GenericUpdateMethod` (CoreCLR does) and refused (`Generic`)
  otherwise. While a debugger is attached every save stays a swap, because the debugger may be doing Edit and Continue itself; the log says why once
  (`IRON_CSHARP_HOT_RELOAD_DELTA_DEBUGGER=allow` applies deltas anyway).
- **Assets in a game the editor runs.** The editor tells the game which `res://` files changed and the game reloads those it has loaded, in place
  (`Resource::reload_from_file`, the `scene:reload_cached_files` debugger message that Godot's live editing already used for reimports): the same object keeps
  its identity, so every reference sees the new data. Three things send paths: a reimport (textures, meshes, audio, anything with an importer), the editor
  saving a resource or scene (`EditorNode::_resource_saved`, which covers the inspector, the scene editor and `ResourceSaver.Save` in a tool script), and the editor
  finding a loaded file changed on disk (`resources_reload`). A resource the game has not loaded is skipped. A reloaded `PackedScene` instantiates its new
  content, but scenes already instanced are not re-instanced. Scripts are not reloaded this way (C# code has the hot reload above). A game started without
  the editor does not reload assets; Panorama has its own reload.

### Projects the game references, embedded resources and the compile cache

The in-process compiler compiles more than the game's own project (`Iron.HotReload.Compiler/CompileGroup.cs`, ported in design from s&box's
`CompileGroup`):

- **Referenced projects.** The `ProjectReference` graph of the game is evaluated once (`dotnet msbuild`, one evaluation per project) and every C# project whose
  assembly the referencing project consumes (sibling class libraries, add-ons) gets its own incremental compiler, built in dependency order. The compiled
  image of a library stands in for its `.dll` when a dependent compiles, so a change in a library is type-checked against everything that uses it, a new
  member in a library rebuilds the projects above it, and a body edit in a library is a delta for that library alone. One file watcher covers every project.
  A save that needs a new assembly swaps in the assemblies of all changed projects together; a project whose deltas only live in the running process is
  emitted again so the swap cannot lose them. If a project fails, the projects that depend on it wait and nothing is delivered; what the others compiled in the
  meantime arrives with the next good save. Adding or removing a `ProjectReference` while the game runs is reported (restart the game): the graph is read once.
  The startup line says how many projects the compiler has (`...; N project(s))`).
- **Embedded resources.** `EmbeddedResource` items (a `.resx` as the `.resources` file MSBuild makes from it, `LogicalName` honoured, culture-specific
  satellite resources left out) are embedded as manifest resources, so `GetManifestResourceStream` and `ResourceManager` work in a compiled image exactly as in a
  `dotnet build` one. Changing a resource file is a complete build (never a delta); a resource file that is gone is an error (`ZHR0003`). A source file that exists but cannot be read fails the compile (`ZHR0005`) instead of building without it
  (s&box 81484367). The files of a failed compile stay pending until one succeeds, so a file left in error is read again even when the next save names others.
  A project that lists analyzers but loads no generator because their files are missing reports `ZHR0001`, and the editor then builds with `dotnet build`.
- **Compile cache.** A structural compile is kept under `<project>/.godot/mono/hotreload-cache` as one checksummed file, found only by a SHA-256 of every input:
  the sources, the metadata of every reference (and the compiled image of a referenced project), the compilation options, the analyzers and the generators
  that loaded, analyzer config and additional files, embedded resources and the compiler build. An unchanged project therefore starts without running
  generators or the emitter: the image and the generated sources are read back and the compilation that deltas need is rebuilt from them (a Godot test project's first compile went from about 3.5 s to 0.7 s; MSBuild is still evaluated). Anything else, including a damaged file, is a miss. A compile in which a generator
  failed is not stored. The cache holds at most 256 MB (`CompilerOptions.CacheLimitBytes`), least recently used entries go first. Only structural compiles are stored,
  so a start after body-only edits compiles once.

## Mounts

Mounts make the content of games the player owns usable in your game, the way s&box does it: a mount finds a game on
disk and exposes its files as resources under `mount://<ident>/<path>`. The library is `Iron.Mounting` (engine
independent, ported from s&box's `Sandbox.Mounting`, see `THIRD_PARTY_NOTICES.md`); the Godot integration is
`Mounts` in `GodotSharp/Iron/Mounting`. There is no Steam client: a mount finds its game through the path in `mounts.json`
or the install manifests of Steam, GOG and Epic (see Finding installed games), and `SteamAppId` is data only (store link, art URLs).

### Writing a mount

Subclass `BaseGameMount` in the game assembly or an add-on assembly that references `Iron.Mounting` (they are found
automatically; the class needs a public parameterless constructor):

```csharp
using Iron.Mounting;

public sealed class RustMount : BaseGameMount
{
    private MountFileSystem? _files;

    public override string Ident => "rust";                  // lowercase, unique: mount://rust/...
    public override string Title => "Rust";
    public override long? SteamAppId => 252490;              // data only, optional

    protected override void Initialize(InitializeContext context)
    {
        // Runs when the mount is found, in parallel with other mounts. Detect the game; do not index yet.
        _files = context.GetFileSystem(SteamAppId!.Value);   // from mounts.json "path", else the Steam install manifests
        IsInstalled = _files is not null;
    }

    protected override async Task Mount(MountContext context)
    {
        // Runs on first use of the mount, possibly on a worker thread. Register every resource, then report success.
        foreach (var file in _files!.FindFile("textures", "*.png", recursive: true))
            context.Add(ResourceType.Texture, file, new FileLoader(_files, file));
        IsMounted = true;
    }

    protected override void Shutdown() => _files = null;     // when disabled, refreshed or after a failed Mount
}

internal sealed class FileLoader(MountFileSystem files, string path) : MountResourceLoader
{
    protected override object? Load() => files.ReadAllBytes(path);   // bytes, an Image, or a Godot Resource
}
```

`Initialize` detects the game and sets `IsInstalled`. Enabling a mount is cheap: its `Mount` runs on first use
(`Resources`, `GetByPath`, `GetAll`, `RootFolder`, `PrepareAsync()`), and every caller waits for that one indexing.
If `Mount` throws or returns without setting `IsMounted = true`, the mount ends in `MountState.Failed` (`State`,
`Errors` say why), `Shutdown` runs, and enabling it again retries. `MountResourceLoader.ResolveChild` lets a resource
offer resources derived from it (the clips of a model) without listing them while mounting. `MountResourceLoader` is
s&box's `ResourceLoader`, renamed because Godot has a `ResourceLoader`.

### Paths and resources

`mount://<ident>/<path>` works with `ResourceLoader`, `GD.Load` and in scenes. Idents and paths ignore case; use `/`.

What a loader returns (`MountResourceLoader.Load`) is turned into a Godot resource by what the file is
(`ResourceType`), so `ResourceLoader.Load("mount://...")` gives something usable in a scene:

| What the loader returns | What `ResourceLoader.Load` gives |
| --- | --- |
| A `Resource` the mount built (a `Mesh`, a `Material`, a `PackedScene`, ...) | That resource |
| An `Image`, or bytes of a `ResourceType.Texture` file: PNG, JPEG, WebP, BMP, TGA, KTX (if the build has it), SVG, DDS | `ImageTexture` |
| DDS: BC1 to BC7 (block compressed formats stay compressed, with the mip chain when the file has all of it), BGRA/RGBA/BGR/RGB565/alpha/luminance and half and full float formats | `ImageTexture` (`MountTextureLoader`, header reader `DdsFile`) |
| Bytes of a `ResourceType.Sound` file: WAV, Ogg Vorbis, MP3 | `AudioStreamWav`, `AudioStreamOggVorbis` or `AudioStreamMP3` |
| Bytes of a `ResourceType.Model`, `Scene` or `PrefabFile` file: GLB, self contained glTF (data URIs), Wavefront OBJ with its MTL | `PackedScene` (glTF by Godot's `GltfDocument` from memory; OBJ by `ObjModelReader`, one surface per material, `map_Kd` textures resolved next to the model) |
| `MountModelData`: raw geometry, the surfaces with vertices, normals, UVs, colors, indices and a `MountMaterialData` each (s&box mounts do the same with `Model.Builder`) | `PackedScene` with a `MeshInstance3D` holding an `ArrayMesh` (`MountMeshBuilder.ToMesh` gives the mesh itself) |
| `MountSkeletonData`, `MountAnimationData`, `MountAnimationGraphData` (loaders of `AnimationSkeleton`, `AnimationClip`, `AnimationGraph`) | A `PackedScene` whose root is a `Skeleton3D`, an `Animation`, an `AnimationNodeStateMachine` (see "Rich models and animation") |
| JSON text or UTF-8 bytes of a `ResourceType.GameResource` (an object or array) | A plain `Resource` with the parsed JSON in `get_meta("data")` (`Dictionary` or `Array`; numbers are `int` when whole) and `get_meta("mount_path")`. Strings such as `"mount://rust/items/axe.json"` stay strings: load them with `ResourceLoader`. A game resource that is not JSON keeps the `bytes` or `text` metadata |
| A `Node` tree | `PackedScene` (the nodes are packed with `PrefabBuilder` and freed) |
| `MountMaterialData` | `StandardMaterial3D` |
| A `string`, or any other bytes | A plain `Resource` with the data in its metadata: `get_meta("text")` or `get_meta("bytes")`, and `get_meta("mount_path")` |

`ResourceLoader.GetResourceType` says `Texture2D`, `AudioStream`, `PackedScene` (models, scenes, prefabs, skeletons), `Material`,
`Animation`, `AnimationNodeStateMachine` or `Resource`. A glTF that names external `.bin` or image files cannot be read, because a mount is not a directory Godot can open:
use a GLB or embed them. An OBJ keeps its axes (both are Y up); its triangle winding and texture v are converted to Godot's.

Scenes and prefabs are made in code, as in s&box: derive `MountSceneLoader<TMount>` and return the root of the nodes from
`BuildScene()` (`Title`, `GetThumbnail()` and `OnSceneUnloaded()` are there as in `SceneLoader<T>`), or build a prefab with
`new PrefabBuilder().WithName("props/crate.prefab").WithMetadata("Title", "Crate").Create(root)` and return it;
`PrefabBuilder.GetMetadata(prefab, "Title")` reads the metadata back.
A loader runs on the thread pool, but packing a scene needs the main thread (it talks to the rendering server), so `Create` called there hands the packing to the main thread, which `ResourceLoader.Load` services while it waits.

`Mounts.Load` returns the same resource for the same mount resource while it is alive (one per loader), as s&box does, so bytes-based textures, sounds and models are not rebuilt per call. A `ResourceLoader` threaded request that finishes after its mount was disabled or refreshed fails instead of being cached under a path that no longer resolves. The main thread services loader work only while it is inside `Mounts.Load` or `ResourceLoader.Load`; code that loads scene mounts on thread-pool tasks while the main thread blocks in `Task.Wait` (anything that needs the rendering server, such as `PackedScene.Pack`, needs the main thread) cannot make progress, so await such loads or load them with `ResourceLoader.LoadThreadedRequest`.

Without going through the engine: `Mounts.Exists(path)`, `Mounts.Load(path, out error)`, `Mounts.ReadAllBytes(path)`,
`ReadAllBytesAsync`, `ReadAllText`, `Mounts.GetLoader(path)`, `Mounts.GetMetadata(path)` (name, title, type, flags; `MountResourceInfo`). A path of a mount that is not enabled does not exist.

### Rich models and animation

`MountModelData` can carry more than surfaces; `MountMeshBuilder.ToNode` (what `ResourceLoader` uses) builds it into one
`MeshInstance3D` named after the model with these children:

- `Skeleton` (`Skeleton3D`) when `Skeleton` is set. `MountSkeletonData` lists `MountBoneData` (name, parent index, rest position,
  rotation quaternion and scale, parents first). A surface's `Bones` (four bone indices per vertex) and `Weights` (four weights) skin
  the mesh; the mesh instance gets the skeleton path and a `Skin` made from the rest pose.
- `Collision` (`StaticBody3D`) when `Collision` is set: `MountCollisionShape.Box`, `ConvexHull` and `TriangleMesh`, each a
  `CollisionShape3D`, with a `PhysicsMaterial` from `Friction` and `Bounce`. It is left out when the loader's `Flags` has
  `ResourceFlags.Effect` (an effect is not solid, as in s&box).
- `Lod1`, `Lod2`, ... (`MeshInstance3D`) for `Lods`: each level has its surfaces and the `Distance` it takes over from the level before.
  Godot's visibility ranges switch them (`VisibilityRangeBegin`/`End`), so no renderer support for mesh LODs is needed.
- `AnimationPlayer` with the model's `Animations` in its default library.  Clip names must be unique and free of `/ : , [`. Tracks name a bone and a property (`MountTrackKind` position,
  rotation or scale) and are addressed as `Skeleton:bone`, so a clip from any mount resource works on any model built this way.

`MountMaterialData` also has `NormalTexture` (green up, with `NormalScale`; the builder computes tangents, so the surface needs UVs),
`RoughnessTexture`, `MetallicTexture` and `AmbientOcclusionTexture` (each the red channel; unpack ORM images in the mount),
`EmissionTexture`, `EmissionColor` and `EmissionEnergy`. Texture paths resolve like `AlbedoTexture`.

Standalone resources: a loader of `ResourceType.AnimationSkeleton` returns `MountSkeletonData` (scene with a `Skeleton3D`),
`AnimationClip` returns `MountAnimationData` (an `Animation`), `AnimationGraph` returns `MountAnimationGraphData` (states that play named
clips, transitions with a cross fade; an `AnimationNodeStateMachine` for an `AnimationTree`). `MountAnimationBuilder` gives the same
conversions, plus `ToLibrary` for an `AnimationLibrary`. s&box's graph format is the mount's business; only what a state machine can
express is carried. GameResource references are not fixed up: values stay as the mount wrote them.
Tests: `misc/iron/test_mounts.py` (`skinned-*`, `pbr-*`, `animation-*`, `game-resource*`) and `RichModelTests`.

### Flags and tags

`MountResourceLoader.Flags` (`DeveloperOnly`, `NeverRagdoll`, `Effect`) and `Tags` are read by `MountResourceQuery`, which lists a mount's
resources: `Text` words must all match the path, title or a tag, `tag:name` and `flag:name` words match exactly (one flag name; `none`, numbers and lists match nothing), `Type` restricts the kind,
and developer-only resources are left out unless `IncludeDeveloperOnly` is set (as s&box's browsers hide them). `Mounts.Find(ident, query)`
and `BaseGameMount.Find(query)` run it; `MountResourceInfo` carries `Flags` and `Tags`. The Mounts dock filter field takes the same words, has a
Developer check box, and shows flags and tags in the row tooltip. `Effect` also decides whether a built model gets collision. `NeverRagdoll`
is only reported: nothing in the engine builds ragdolls from mounts. Tests: `QueryTests`, and `dock-*` checks in `test_mounts_editor.py`.

### Enabling mounts and `mounts.json`

A mount is mounted when it is installed and enabled. Enabled means, in order: the player's choice in
`user://mounts.json`, then the project setting `mounts/enabled` (a `PackedStringArray` of idents), then
`mounts/enable_installed_by_default` (`bool`, off by default; on makes every installed mount enabled, as in s&box).

```json
{
  "mounts": {
    "rust": { "enabled": true, "path": "/games/rust" },
    "hl2": { "enabled": false }
  }
}
```

`enabled` is absent when the player has not chosen. `path` is the install directory given to the mount through
`InitializeContext.GetFileSystem()`; it wins over every store. Entries of mounts that are not loaded are kept.
`Mounts.SetEnabled(ident, bool)` and `Mounts.SetPath(ident, path)` apply a choice and save the file; a file that cannot
be parsed is logged and ignored until something is saved over it.

### The player's menu

`MountsMenu.Create()` (`Iron/Mounting/MountsMenu.cs`) returns a small `Control` to put in your own settings screen: one row per mount
with a check box (**enabled**), the **status** and a field for the **install path**. Choices go through `Mounts.SetEnabled` and
`Mounts.SetPath`, so they are saved in `user://mounts.json`. The rows follow the mounts (an assembly that loads, a game that is
found, a mount enabled in code) for as long as the control is in the tree. The install path is trimmed before it is saved. `Mounts.GetStatus(ident)` is the same status without the UI: `MountStatus.NotInstalled`,
`Installed`, `Mounting` (indexing is running right now), `Mounted` (enabled; it is indexed on first use) or `Failed` (the row's tooltip lists `BaseGameMount.Errors`), and `Mounts.GetPath(ident)` is the path the
player gave. Tests: `misc/iron/test_mounts.py` (`menu-*`).

### Finding installed games

A mount author never asks for a path: `context.GetFileSystem(appId)` (Steam), `context.GetFileSystem(InstallStore.Gog, "1207658924")`
and `context.GetFileSystem(InstallStore.Epic, "AppName")` answer with a read-only filesystem rooted at the install, or null.
The `path` of the mount's `mounts.json` entry always wins; otherwise `MountHost.InstallLocator` is asked, which the Godot
integration sets to `InstallLocators.Create()`: Steam, then GOG, then Epic, reading only the files the stores leave on disk (no
store client or API):

- **Steam**: every library in `steamapps/libraryfolders.vdf` (both file formats) of the Steam directory, found as the Steam
  client finds it: Linux (native `~/.local/share/Steam` and `~/.steam/steam`, Flatpak, Snap), macOS (`~/Library/Application
  Support/Steam`), Windows (the registry's `SteamPath`, `Program Files (x86)\Steam`, `Program Files\Steam`). The game is
  `steamapps/common/<installdir>` of `steamapps/appmanifest_<appid>.acf`. The VDF reader (`Vdf`) is tolerant.
- **GOG**: the folder that holds `goggame-<id>.info`, one level below GOG Galaxy's `Games` folder, `GOG Games` and Heroic's
  `Games/Heroic`, and on Windows the installer's registry key. GOG Galaxy's own database is not read.
- **Epic**: the launcher's `*.item` manifests (`AppName` or `CatalogItemId` is the app id) on Windows and macOS, and legendary's
  and Heroic's `installed.json` on Linux.

`InstallLocators.Create(new InstallEnvironment(...))` builds the locators for another machine layout, which is how the tests
use fake library trees. Set `host.InstallLocator` yourself to replace them.

### Drop-in mounts

A third-party mount does not have to be referenced by the game. Put its package, one folder per mount, in a `mounts/` folder:

```
mounts/rust-extras/RustExtras.dll    the assembly that declares the mount (it references Iron.Mounting) and its dependencies
mounts/rust-extras/thumbs/...        content of the mount: thumbs/ and ThirdPartyNotices.txt are its ProjectFileSystem
```

`Mounts.DropInDirectories` lists where Iron looks, if they exist: `mounts/` in the project folder, next to the executable, and
`user://mounts` in the user data folder. At startup every assembly in them that references `Iron.Mounting` is loaded in a load
context of its own (`MountHost.LoadDropIns`; other files are dependencies and are found beside it, anything the process has loaded
already, such as Iron.Mounting, is shared) and its mounts follow the rules of the built-in ones: the same idents, `mounts.json`,
`mounts/enabled` and `enable_installed_by_default`. A mount finds its folder as `ProjectFileSystem`. If two packages hold an assembly of the same name (the same package in two of the folders, or two mods with one assembly name), the first in folder order is loaded and the other is skipped with an error in the log. The same holds for any other registration of a second mount with an ident that exists: only a hot reload of the mount's own assembly (a copy of the same name in another collectible load context) replaces it, anything else is refused with an error naming both assemblies. A drop-in assembly stays
loaded until the process ends and a package added later is picked up by the next start.

### Command line

A game or dedicated server launch line controls mounts with engine flags (`=` is needed, a bare word would be taken for a scene):
`--mount=rust,hl2` mounts them for this run before the main scene is ready, `--unmount=rust` unmounts, `--mounts-save` with
either remembers the choice in `mounts.json`, `--mounts-list` prints the mounts as one `IRON_MOUNTS {json}` line and quits, and
`--mounts-thumbs=rust [--mounts-thumbs-out=dir]` writes the thumbnails of a mount (s&box's `mount`, `unmount` and
`mount_generatethumbs`) and quits. `MountCommandLine` parses them. The Iron CLI runs a child engine with them:
`iron mounts list`, `iron mounts mount <ident>...`, `iron mounts unmount <ident>...` (both remembered in `mounts.json`) and
`iron mounts thumbs <ident> [--out dir]` (drawing models needs a display, so use `xvfb-run -a` on a headless machine). The
project must be built.

### The API

`Mounts` (static, starts itself when the game assembly loads; `Mounts.Install()` starts it earlier): `Host`, `All`,
`GetInfo()` (`MountInfo`: ident, title, available, mounted, state), `Get(ident)`, `IsEnabled`, `SetEnabled` (the player's choice, saved),
`SetMounted(ident, bool)` (for the session only, s&box's `SetMountState` without saving), `MountAsync(ident)` (enable for this run and wait
for the index, s&box's `Directory.Mount`), `SetPath`, `Refresh`, `Reload()`, `StateChanged`, `MountsChanged`, `AddListener(IMountEvents)`,
and the resource calls above. `MountUtility` has `IsMountPath`, `TryParse` and `FindLoader`. `MountHost` is the engine-independent core (register assemblies, settings, policy), what
the tests drive. `BaseGameMount` members for UI: `Ident`, `Title`, `IsInstalled`, `IsMounted`, `State`, `Errors`,
`SteamAppId`, `StoreUrl`, `CapsuleUrl`, `PortraitUrl`, `HeroUrl`, `LogoUrl`, `Resources`, `RootFolder` (a tree of
`ResourceFolder`), `GetAll(ResourceType)`, `PrepareAsync()`.

Mounts are discovered in every loaded assembly that references `Iron.Mounting`, including ones loaded later. When the
game assembly reloads (editor, hot reload), its mounts are shut down and registered again, and the ones that were
enabled come back enabled with their settings. The `ResourceFormatLoader` for `mount://` is `GodotPlugins.MountResourceFormatLoader`: it
cannot live in `GodotSharp.dll` because Godot does not attach a script to a subclass of an engine class that is
declared in that assembly. Iron.Mounting is shared between the engine and the game load context (as is Iron.Networking), so
`BaseGameMount` is one type on both sides.

`mounts.json` also reads the shapes of s&box's `config/mounts.json`, so a file can be copied over: an object by ident with
`Enabled` and `Path`, and the older list of idents (all enabled). It is written in the shape above.

### Disabled mounts and the resource cache

`ResourceLoader` keeps a loaded resource by its path for as long as someone holds it. s&box destroys what a mount loaded when
the mount is disabled, refreshed or removed; Iron does the equivalent: the resources a mount made (the `ImageTexture`, the
`PackedScene`, the stream) are taken out of `ResourceLoader`'s cache when the mount shuts down (their `resource_path` becomes
empty). References that are held stay valid, they are reference counted, so a scene that is running keeps working. Loading the
path again builds a new resource when the mount is enabled and fails when it is not, and `ResourceLoader.Exists` says false.
A mount whose game assembly is replaced by a hot reload is shut down too, so nothing of the old assembly is served from the cache.
`MountSceneLoader` also calls `OnSceneUnloaded()` then, `PrefabBuilder.Destroy(scene)` does the eviction by hand.

### Games the player does not own

A scene that refers to `mount://ident/...` should still load for a player who does not have the game. When the mount is not
installed, not enabled or failed to mount, `ResourceLoader.Load` gives a placeholder and logs one warning that names the mount (once
until it is enabled), instead of failing the scene: a magenta and black checkerboard texture (and a material showing it, for
`.vmat` and `.material`), a scene holding an empty mesh (models, scenes, prefabs, skeletons), silent audio, an empty animation, or
a plain `Resource` for any other extension. The kind is chosen from the file extension, as the mount that would know the type is
not there. Placeholders carry the ident in the `missing_mount` metadata and take `ResourceLoader.Exists` to false as before. Enabling
the mount takes them out of `ResourceLoader`'s cache (their `resource_path` is emptied), so the next load builds the real resource.
A file that is not in an enabled mount still fails, and `Mounts.Load` never returns a placeholder (`Mounts.LoadOrFallback` does).
The project setting `mounts/missing_fallback` (default on) turns the placeholders off, so loads of these paths fail again.
Tests: `misc/iron/test_mounts.py` (`fallback-*`, and one warning per mount).

### Mounts in a networked game

Mounted files are never sent to clients: they belong to another game, and a client that owns it already has them (s&box commit
71829bf4 does the same, a snapshot names the mounted file and the receiver reads it from its own mounts). Instead the host tells
joining clients which mounts it uses, with its version of each. The host publishes the `$mounts` table (ident to
`BaseGameMount.ContentVersion`): the mounts its current scene refers to (found from the `mount://` dependencies of the scene and the
scenes and resources it includes) plus the ones the game adds with `NetworkMounts.Require("ident")`, for resources it loads from code.
It is read again for each joining client and survives host migration.

A joining client checks the table before it loads the host's scene. A mount that is installed is enabled for the session
(`Mounts.SetMounted`, the player's `mounts.json` is left alone). The others are listed in `NetworkMounts.Missing` as `MissingMount`
(ident, host version, local version, reason `NotInstalled`, `FailedToMount` or `VersionMismatch`), one warning names them, and
`NetworkMounts.Decide` is asked: return `false` to leave the game (the disconnect reason names the mounts), `true` or leave it
unset to continue; a client that continues loads the scene with the placeholders above. The engine side is `INetworkMounts`,
implemented by `GodotNetworkWorld`; a world without it treats every mount as not installed. Only the join is checked, not mounts
the host adds later. Tests: `Iron.Networking.Tests` (`MountTests.cs`) and `python3 misc/iron/test_networking.py --suite mounts`
(a host with a game mount and clients that have it, lack it and refuse).

### The editor dock

The editor has a **Mounts** dock (`GodotTools/Mounting/MountsDock.cs`, next to the MSBuild panel; the dock is where s&box's `MountAsset`
and `EditorUtility.Mounting` live). It lists every mount found in the project and its add-ons with whether the game is installed, mounting,
mounted or failed; **Enabled** is the player's choice (`user://mounts.json`, for every project) and **Project** adds the mount to the `mounts/enabled` project
setting (saved with the project, so the game requires it; the missing and not installed ones are warned about at startup, as s&box does).
**Install Path...** sets where the game is installed (`mounts.json` `path`) and **Refresh** detects the game and indexes it again. Select a mount to browse its
resources as a folder tree, or filter by name and type; **Instantiate** (or a double click, or dragging) adds the selected scene or model
to the edited scene as an instance of its `mount://` path, **Inspect** loads the resource into the inspector and **Copy Path** copies the path.
Dragging carries the paths in the format the FileSystem dock uses, so the scene tree and the viewports take them where they take files.

**Open as Scene** asks for a `.tscn` in the project, saves a copy of the selected mounted scene or model there and opens it, so it can be
edited (a mount's scene has no file to open). The copy is a scene of its own, not an instance; textures and materials it uses stay
`mount://` references. Mounted resources are also offered by **Quick Open** and by the **Quick Load** of resource properties (a texture
property lists the mounted textures), for the mounts that are already indexed (`MountState.Ready`; opening a dialog never indexes a mount, so
one that is enabled and not used yet shows up after something used it). The editor's own File menu Quick Open, Quick Open Scene and
Instantiate dialogs do not list them (they open project files). `EditorInterface.AddQuickOpenSource(callable)` is the hook
(it returns path-to-class names for the dialog's base types; the paths load through `ResourceLoader` and are not kept in the history).
Tests: `misc/iron/test_mounts_editor.py` (`quick-open-*`, `open-*`).

### Thumbnails and third-party notices

`MountUtility.GetPreviewTexture(path)` (or `GetPreviewTexture(loader)`) returns a 256x256 RGBA8 `ImageTexture` at once: a transparent
placeholder that is updated in place when the picture is ready (`MountUtility.PreviewReady` fires; `GetPreviewTextureAsync`
awaits it, `PeekPreviewTexture` never starts work, `GetPreviewSource` says where it came from). `MountResourceInfo.GetThumbnail()`
is the same for a listed resource. The source, in order: the loader's `IThumbnailProvider`, a thumbnail the mount ships, the
disk cache, then generation. Textures are decoded and fitted onto a transparent square; models, scenes and prefabs are rendered
by a `SubViewport` with its own `World3D` (camera framed on the bounds, one light). That needs a display server that can draw:
in a headless editor `MountUtility.CanPreview` is false for them, nothing is rendered and the dock shows the resource type
icon. Textures and shipped thumbnails work headless. Generation runs two at a time. `misc/iron/test_mounts_render.py` draws them with a real renderer under `xvfb-run`.

A mount ships thumbnails in `BaseGameMount.ThumbsFileSystem`, by default `res://mounts/<ident>/thumbs/<resource path>.png`
(`ProjectFileSystem` is `res://mounts/<ident>`); a mount can set either in `Initialize`. The disk cache is
`<editor cache dir>/mounts/thumbs` (`MountUtility.ThumbnailCacheDirectory`, set by the editor; unset means memory only), keyed by
a hash of mount ident, path, content version and the generator version. The content version is the loader's or the mount's
`ContentVersion` when given, else a digest of the loaded content (bytes, text, model data and material data), so a changed file is a
new entry. Content with no data to hash (a node tree, a scene, a loaded engine object) has no version: such a thumbnail is made
again in each run and is not kept on disk, unless the mount or loader sets `ContentVersion`. The cache keeps at most 4096 files,
the least recently used go first. A thumbnail that failed is tried again by a request after 30 seconds; drawing a model waits for the editor to draw
(at most 10 seconds of frames, a frame that blocked in the first Borealis draw counts one second) and then draws again until Borealis
reports no shader or pipeline compiling (`Iron.Rendering.Renderer3DStatus.ShadersPending`, set by the Borealis host), so a stand-in
picture is never kept; after 120 seconds of compiling, or with an editor that does not draw (a minimized window), it makes none.
`MountUtility.GenerateThumbs(ident, directory, types...)` and `GenerateThumb(path, directory)` write the PNGs for a mount to
ship; `ClearThumbnailCache()` empties both caches. The editor registers an `EditorResourcePreviewGenerator` for loaded
`mount://` resources; it does not generate from a path (the editor caches those by file modification time, which a `mount://`
path does not have). The editor's preview thread does not run in a headless editor.

`BaseGameMount.ThirdPartyNotices` (virtual; by default the text of `res://mounts/<ident>/ThirdPartyNotices.txt` when the file
exists) is s&box's `Directory.GetThirdPartyNotices`; `Mounts.GetThirdPartyNotices(ident)` returns it. The dock lists thumbnails
beside resources and in drag previews, shows the selected resource's picture, and a **Third-Party Notices...** button when the
mount has notices.

## Hot reload from game code

Game types take part in a reload without registering anything with the host (the persistent host registrations refuse types of a reloadable assembly):

- `IHotloadManaged` (`Destroyed`, `Created`, `Persisted`, `Failed`, as in s&box) works for every object the migration touches, Godot nodes and resources included. `Destroyed` runs while the replacement is prepared (the old object must not change), the others after the reload committed. `Persisted` runs once for an object that stays as it is: a `GodotObject` root of a persistent assembly, anything a host adapter keeps. A plain object of a persistent type that is reached is rejected, as before. If a reload is rejected after `Destroyed` ran on live objects, they get no `Created`/`Persisted`/`Failed` (the old objects stay in use).
- A static, parameterless method marked `[BeforeReload]` runs on the engine thread before the reload pauses managed work (stop worker threads, flush state). A method marked `[ReloadFailed]` runs after a reload that already ran the before hooks and did not swap (no safe point, rejected and rolled back), to restart what the before hook stopped; it does not run when the reload faulted and the process must restart. Both are searched in the outgoing generation on every reload and never stored, so they cannot keep it alive. A reload that waits for a safe point is retried, so a before/failed pair can repeat: write hooks to be idempotent. A hook that throws is reported and does not stop the reload. Delta saves (Edit and Continue) run no hooks.

Tests: `Iron.HotReload.Tests` (hook order and failure), `Iron.HotReload.Migration.Tests` (`IHotloadManaged` through an adapter), and `run_live.py` (a `Node3D` implementing `IHotloadManaged` in a real swap).

## Hot reload and generated metadata

Edit and Continue deltas (method-body edits) skip the source generators. Two generators read method bodies, so their output describes the last full build once a delta ran:

- `NativeDependenciesGenerator` (`Iron.NativeDependencies.*` assembly metadata). Export and the build-profile detection call `CollectNativeDependencies`, which always runs a full `ExportRelease` MSBuild build of the sources on disk and reads that assembly; deltas never reach it. Code that reads a loaded assembly must use `Iron.HotReload.GeneratedMetadata.ReadNativeDependencies`, which flags the list as a lower bound (`IsLowerBound`, `IsComplete` false) once a delta was applied. The in-process compiler skips this generator, so its images carry no manifest at all, which `NativeDependencyManifest` already reads as unresolved.
- `ReloadMetadataGenerator` (`ReloadLambdaOwner`, `ReloadStateMachineLayout`). A strict reload does not trust them for a method a delta patched (`DeltaPatches.IsPatched`). The compiler service re-runs body-reading generators in the first structural compile after deltas, and `CompileResult.GeneratedMetadataStale` is set from a delta until then.
- The debugger status message (`iron_hotreload:status`) carries a trailing field with `ReloadReport.GeneratedMetadataStale`, so the editor knows that a running debug player diverged from the build on disk.

## Networking: statistics, simulation, console and profiler

`Connection.Stats` (and `Networking.LocalStats`, `Networking.HostStats`) return a `ConnectionStats`: `Ping`, `Jitter`, `PacketLoss`, and bytes and messages in and out, as totals and per second over the last second. Every transport is wrapped by `MeteredTransport`, so the traffic numbers are the same on ENet, WebSocket and WebRTC; ping, jitter and loss come from the transport where it measures them (ENet). `Ping` is -1 when the transport has not measured a round-trip time yet (it is not 0 ms, and the simulated lag is not added to it; `Connection.Ping` reads 0 then). A host has numbers for each client, a client only for the host, and `Connection.Local.Stats` covers everything the machine sends and receives. `Networking.MessageStatistics` counts messages and bytes per protocol message type (`Hello`, `Delta`, `Rpc`, `Message`, ...) since the session started.

`Networking.FakeLag`, `FakeJitter` (both milliseconds), `FakePacketLoss` and `FakePacketDuplication` (percent) simulate a bad network and can change while a session runs. They apply to what this machine sends: reliable packets are only delayed, and keep their order; unreliable ones can also be dropped, duplicated or overtake each other. Ping in the stats includes the lag set on this machine (a peer's own lag is not visible to it, because it is applied above the transport), and jitter includes the measured variation of that delay. `Networking.AddEmptyConnection(name)` (host only) adds an active connection with no peer behind it, to fill a lobby for load tests; it is invisible to clients, so it cannot own network objects (`NetworkObject.AssignOwnership` and spawning with it as `Owner` are refused with an error, and so is a client's request), and `Connection.Kick` removes it.

`ServerConsole` commands work in any game that reads them, not only on a dedicated server. Start the game with `--net-console` (or call `NetworkConsole.Start()`) and type into its standard input: `status`, `netstats` (stats per connection and per message type), `netsim lag 100 jitter 20 loss 5 dup 2` or `netsim off`, `disconnect`, and on a host `addempty 20`, `kick`, `ban` and the other host commands (`help` lists them). A dedicated server starts the console by itself.

While the editor's Network Profiler runs, the game sends it the traffic of each protocol message type five times a second as rows named `Iron/<type>` in its RPC table (`GodotNetworkProfiler`). The bandwidth numbers above the table already include Iron's traffic.

## Networking: bandwidth and interpolation delay

State sync is cheap for idle objects and bounded for busy ones. Measured by `BandwidthTests.cs` (loopback, 305 objects of which 5 move): reads of synchronized members per tick fall from 305 to about 42 with dormancy, the state bytes per tick stay the same (acknowledged idle state was never resent), 100 objects changing every tick cost 164 KB/s unbudgeted and 8.6 KB/s with `SendRate = 8`, and `MaxOutgoingMessagesPerTick = 1` cuts 5 state packets per tick to 1.

- **Dirty tracking.** The host and the owners skip an object for a connection once that connection acknowledged everything of it and nothing changed since, so settled objects cost one comparison per tick and connection.
- **Dormancy.** An object whose synchronized state did not change for `Networking.DormancyDelay` seconds (default 1, 0 turns it off) is dormant (`NetworkObject.IsDormant`): its members are read only every 8th network tick. A noticed change, an ownership change, a value the host relays or `NetworkObject.Wake()` wakes it. A change to a sleeping object can therefore reach proxies up to 8 ticks (133 ms at 60 Hz) later; call `Wake()` before changing it when that matters. This applies to client-authored objects too (a player who stood still for a second and then moves). Members are plain fields and properties that are polled, so Iron cannot see a write without reading, unlike s&box, whose property setters mark the object dirty.
- **Send budget.** `Networking.SendRate` (kilobytes per second per connection, default 5120) and `Networking.MaxOutgoingMessagesPerTick` (state packets per connection and tick, default 1024) bound what one tick sends. When the budget runs out, the next tick serves the objects that waited longest first, so nothing starves; the unsent values stay pending. Reliable messages, RPCs and spawns are not limited. Unlike s&box there are no snapshot clusters: packets are still split at 1100 bytes.
- **Compression.** ENet connections use zstd (`Networking.Compression`, default true). ENet compresses the whole connection, so the host and its clients must use the same setting; set it from shared game code before hosting or joining. WebSocket and WebRTC are not compressed. `test_networking.py --suite compression` sends state-like packets over a compressed and a plain ENet link and compares ENet's own wire byte counters (27 % of the plain size for that synthetic payload; real deltas full of random floats compress less).
- **Interpolation delay.** `Networking.InterpolationTime` is no longer fixed at 0.1 s. It is `2 / UpdateRate` (33 ms at 60 Hz) plus the measured arrival jitter of the senders, which grows at once with a late packet and shrinks by 5 % of a second per second. Assign a value above 0 to pin it, 0 to return to automatic; reading it gives the delay in use. Jitter is measured from the sender's timestamps, so `FakeLag` is absorbed and `FakeJitter` shows. The delay is estimated per sender (the connection a value arrives from, so on a host each client, on a client the host): one client on a bad link delays only its own objects, and reading `InterpolationTime` gives the longest delay in use. The update rate is the host's: it publishes `UpdateRate` in the lobby table and clients send and expect snapshots at that rate whatever they set.

`FakeLag`, `FakeJitter`, `FakePacketLoss`, `FakePacketDuplication`, `InterpolationTime`, `DormancyDelay`, `SendRate` and `UpdateRate` on `Networking` are the defaults of every network system in the process. Each `NetworkSystem` has a `NetworkTuning` (`Tuning`) whose unset values follow them and whose set values apply to that system only, so a host and a client in one process (the editor, tests) can differ.

## Networking: join passwords, encryption and chat

**Passwords.** The lobby password never crosses the network. The host opens every connection with a random challenge and the password's salt; the joiner answers in `Hello` with an HMAC of the challenge keyed with the PBKDF2 hash of the password (`JoinAccess.MakeProof`), and the host checks it against the verifier it stores. A challenge is used once, so a recorded proof cannot be replayed. The proof key is the verifier's hash, so whoever holds the verifier can compute a proof without knowing the password. It is therefore not in the lobby table every player receives: a host handoff sends it to the successor only, and a lobby that shares addresses for host loss (`ShareAddressesForHostMigration`) sends it, on its own reliable message, to the players who announced a migration port (the ones that can take over a lost host) and again when the password changes. The migration port is the client's own claim, so in a lobby with a password the host honours it only from players that proved the password in `Hello` (a player that got in with an invite code alone is never a successor, its port is set to 0). Those players can let others in, so they are trusted as much as a host; other players hold nothing a proof can be made from. Wire protocol 10 (9 added the handoff's auto switch flag, 8 the challenge); older clients and hosts are refused by the protocol version check.

**Encryption.** `LobbyConfig.Encrypted = true` (dedicated server: `--server-encrypt`, with `--server-cert=<path> --server-key=<path>`) serves ENet over DTLS (`ENetConnection.DtlsServerSetup`) or WebSocket over TLS. Players connect to `LobbyInformation.ConnectTarget`, which is `dtls://host:port` or `wss://host:port` for such a lobby (LAN discovery carries the flag). The server certificate is `LobbyConfig.Security.CertificatePath`/`KeyPath` (default `user://iron_server.crt` and `.key`); if the files do not exist a self-signed RSA 2048 certificate for the name `iron-server` is generated on first use (valid for years, key file readable by the owner only) and reused after that; the host reads the certificate's validity period when it starts: a generated certificate that has expired is replaced by a new one (clients that pinned the old one need the new `.crt`), a certificate you supply that has expired or is not valid yet stops the host with an error saying so, instead of every client failing the TLS handshake. WebRTC is always encrypted (DTLS) and needs no setting (`Encrypted` with WebRTC is refused when hosting). Packets, the password proof, invite codes and voice are all inside the encrypted channel.

Trust model, honestly: a self-signed certificate encrypts but proves nothing unless the client already knows it. `Networking.Security` says what a client accepts for `dtls://` and `wss://` targets: by default only certificates the system trusts (so a self-signed server is refused), `TrustedCertificatePath` pins one certificate (copy the server's `.crt` to the players; the name it is checked against is `TrustedCertificateName`, default `iron-server`), and `AllowUnverified` accepts anything, which stops eavesdropping but not a man in the middle. A plain client cannot connect to an encrypted lobby and the other way round. Encrypted lobbies do not hand the game to another host when the host leaves, because the successor would have a different certificate.

**Chat.** `Chat.Say(text)` sends a line to the host, which sanitizes it (control, zero-width and bidirectional override characters are removed), cuts it to `Chat.MaxMessageLength` (256), drops it if the player spoke less than `Chat.RateLimit` (0.66 s) ago, passes it to the optional `Chat.Filter` (return the text to send or `null` to drop it), and sends it to every player. The host announces joins and leaves; `Chat.Broadcast(text)` (host) and the console's `say <text>` send a notice, `Chat.AddText(text)` shows a line locally. Every machine keeps the last `Chat.HistoryLimit` (100) lines of the session in `Chat.History` and raises `Chat.Received(ChatEntry)` for each; `ChatEntry.IsNotice` marks lines without a sender. `Chat.Enabled = false` drops everything. Ported from s&box `Systems/Chat/Chat.cs`; there is no chat panel, games draw the history themselves.

## Networking: host changes, lobby discovery and lip sync

**Host timeout.** A client measures silence at the start of the network poll and records the completion of incoming host callbacks. This lets a slow client resume after a blocking handler without immediately electing a new host. A blocked host can still stop sending heartbeats. Set `Networking.HostTimeout` above the longest expected host stall. The session integration test uses the default ten seconds, while `--host-loss` uses three seconds to exercise recovery.

**Host migration fixes (s&box review).** Reviewed against Iron's direct successor handoff (tests in `MigrationTests.cs`; the list is also in `NetworkSystem.Migration.cs`). Ported because the bug can happen here: `aa1b4067` (ownership only moves forward: a successor that took ownership of an object after the leaving host wrote its snapshot keeps it, `NetworkObject.IsOwnershipAheadOf`), `29163308` and `14ecf7ef` (a host that is handing over refuses newcomers with "The lobby is changing host", instead of welcoming a player into a session about to close that the successor never heard of) and `c6ee240c` (a join snapshot asks `INetworkVisible` once per object, so what the joiner was told and what the host sends it cannot disagree). Not applicable, with the reason: `dd0e73d8` (a peer ahead of the host's ownership version: every ownership change goes through the host, and the host's create message resets a client after a handoff), `eb291edd` (collections are sent whole by polling and every snapshot path captures first, also for dormant objects: a test shows a change made while dormant is in the join snapshot), `e4d33aa5` (the delta sequence is one counter per system that never resets) and `473fb06d` (`StartHost` is synchronous, there is no lobby answer that can arrive during a scene load). A successor lists the game's lobby data (`LobbyConfig.Data` and `Networking.SetData`, which live in the replicated lobby table) in its LAN reply and directory entry, and a successor that listens before it is host (`BecomingHost`) answers a `Hello` with "changing host, try again" instead of leaving it unanswered.

**`LobbyConfig.AutoSwitchToBestHost`.** s&box marks its flag obsolete ("the host only changes when the current host leaves"); Iron implements the behaviour its name promises. The host measures every player's link (`Connection.Stats`: ping plus 10 ms per percent of packet loss). A player with a host migration port whose score stays at most half of the median, and at least 50 ms below it, for `AutoSwitchDelay` seconds (default 30) gets the game through the normal handoff, and the old host reconnects as a new player (new connection id, its objects follow their `NetworkOrphaned` mode). Honest limit: a star topology only sees each player's link to the host, so "best" means the player whose link to the current host is clearly better than most; it never triggers with fewer than two players besides the host, on transports that do not measure latency, or in dedicated, encrypted or `DestroyWhenHostLeaves` lobbies. The option rides along in the handoff, so the new host keeps it, but the new host does not switch again (from its side the old host would look best and the game would bounce back); the hold ends when that host hands the game over. The wire protocol is 9.

**Lobby discovery.** `LobbyConfig.Game` is the game's identity; the LAN reply carries it, the lobby's map comes from its scene. `Networking.QueryLobbies(new LobbyFilter { Game = "com.studio.game", Map = "res://arena.tscn", HideFull = true })` (also `HidePasswordProtected` and `Data` key/value matches) filters what LAN discovery and the directory return. For the internet there is no hosted service: run `misc/iron/lobby_directory.py` (standard library only; `--ttl`, `--max-lobbies`, `--max-per-ip`, `--trust-forwarded` behind a TLS proxy) wherever players can reach it and set `Networking.LobbyDirectory = "http://host:8787"` (dedicated server: `--server-directory=<url>`, `--server-game=<id>`). A public, not hidden lobby then registers itself when it is created, refreshes three times per entry lifetime and removes itself on `Disconnect`; `QueryLobbies` merges the directory's lobbies with the LAN ones (an unreachable directory only leaves its lobbies out). The protocol is five JSON requests documented at the top of the script (register, refresh and remove with a per-entry bearer token, list with query filters); the directory lists the address the request came from, so a host can only list itself, and it cuts and cleans all text. `LobbyDirectoryClient` is public for custom server browsers; whatever a directory returns is untrusted, so the client bounds its size and cleans every string. Entries are in memory; a directory restart relists lobbies within one refresh. Tests: `DirectoryTests.cs` (client, publisher and `Networking` wiring against the real script) and `misc/iron/test_lobby_directory.py` (the script itself, over HTTP); the engine session suite checks the game filter over real LAN discovery. A player who becomes host through a handoff or after a host loss lists the lobby it now hosts (LAN and directory, the game id travels in the handoff and the lobby table); the old host delists it. The script closes a connection after a bad `Content-Length` and drops clients that stall for 10 s.

**Voice lip sync.** `IronVoice.GetMouthOpen(connection)` and `IronVoice.MouthOpen` (0 to 1) follow the loudness of the voice as it plays (`VoiceLipSync`: RMS times `MorphScale`, default 3, smoothed over `MorphSmoothTime`, default 0.1 s, closing in silence). Set `IronVoice.Face` to a `MeshInstance3D` and the blend shape `MouthBlendShape` (default `mouth_open`) is driven every frame. s&box runs the Oculus lip-sync library for 15 visemes; Iron has one value, which is enough for a jaw or a simple mouth blend shape and is not a phoneme analysis. `LipSync = false` turns the value off. Tests: `VoiceTests.cs` (the smoothing, scale, cap and closing) and the engine `voice` suite (a played tone opens the mouth and moves the blend shape).

## Tests

Run the harnesses from the repository root with the stable .NET 11 SDK.
The hot reload, mounting and networking suites run directly on a clean checkout.
For the native dependency tests, generate SDK metadata first if you haven't
built the managed assemblies yet.

```sh
python3 modules/mono/build_scripts/build_assemblies.py --generate-sdk-metadata-only
```

The source generator tests also need the generated GodotSharp glue (see Building).
The Python runners take
`--engine <binary>`; without it they use `$IRON_ENGINE`, else the newest `bin/iron.*.editor*.mono` (the
shared default is `misc/iron/engine_defaults.py`). The macOS-only packaging and new-project smoke scripts
still need `--engine`.
The console harnesses print a PASS marker. Be careful with arguments: the
`Iron.HotReload.Migration.Tests` and `Iron.HotReload.Compiler.Tests` harnesses take a test
**name filter** as their first argument, not a path, so a path makes them run
0 tests and still pass. Run them without arguments.

| Suite | How to run |
| --- | --- |
| Source generators (xunit; includes user code with C# 14/15 syntax: `field`, extension blocks, partial properties, null-conditional assignment) | `dotnet test modules/mono/editor/Godot.NET.Sdk/Godot.SourceGenerators.Tests` |
| Hot reload | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Tests` (the optional argument is the project root, default `modules/mono/tests/Iron.HotReload.Tests`) |
| Hot reload migration | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Migration.Tests [name filter] [--verbose]` |
| Hot reload compiler | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Compiler.Tests [name filter]`. The `RealProject` suite is skipped unless `IRON_COMPILER_TEST_PROJECT` points at a restored `.csproj`. |
| Hot reload deltas | `dotnet run -c Release --project modules/mono/tests/Iron.HotReload.Delta.Tests`, which also applies a real delta and then a strict reload (internal switches: `--suite`, `--emit-fixture`) |
| Mounts and networking in the engine (a host that owns a game mount and three clients: with it, without it, and one that refuses; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite mounts` |
| Mounts in the engine (CLI, flags, drop-ins, Steam discovery) | `python3 misc/iron/test_mounts_cli.py` |
| Networking (sessions, dormancy, send budget, interpolation delay, stats, simulated conditions, empty connections, console commands, join password challenges, encrypted lobby settings, chat, host migration fixes, auto switch to the best host, voice lip sync, lobby filters and the lobby directory client) | `dotnet run -c Release --project modules/mono/tests/Iron.Networking.Tests` |
| Reference lobby directory (HTTP, real server process) | `python3 misc/iron/test_lobby_directory.py` |
| Networking between engine processes (`--suite session` by default; `dedicated-server`, `voice`, ...) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono [--suite ...]` |
| Compressed and plain ENet links in one engine process (same packets, ENet wire byte counters; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite compression` |
| Network console driven over stdin on a real ENet connection (netstats, netsim, addempty, kick, disconnect; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite net-tools` |
| Encrypted transports in one engine process (self-signed certificate generated and reused, an expired generated one replaced and an expired user one refused; DTLS and TLS clients that pin it or accept anything connect, system-trust, wrong-certificate and plain clients are refused; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite encryption` |
| Network Profiler frames read by a fake editor debugger (per message type rows, off when the profiler is stopped; prints `NET_TEST_PASS`) | `python3 misc/iron/test_networking.py --engine bin/<editor binary>.mono --suite net-profiler` |
| Mounts (engine independent: discovery, install detection, `mounts.json`, lifecycle, failures, indexing, concurrency, thumbnail folders, notices, content versions, the Steam, GOG and Epic locators over fake library trees, a drop-in mount assembly, the mount command-line flags; prints `IRON_MOUNTING_PASS`) | `dotnet run -c Release --project modules/mono/tests/Iron.Mounting.Tests` |
| Mounts against the engine (`mount://` models (GLB, glTF, OBJ, raw geometry, nodes, skinned models with collision, LODs, animation and PBR maps), skeleton, clip, graph and game resources, tags and flags, scenes and prefabs, DDS (BC1, BC3, BC5, BC7, uncompressed) and the other texture formats, Ogg, MP3, WAV and text through `ResourceLoader`, thumbnails (shipped, generated, cached on disk, model fallback) and notices, cache eviction when a mount is disabled or refreshed, both project settings, `user://mounts.json` round trip across two processes, assembly reload replacing a mount; prints `MNT_TEST_PASS`) | `python3 misc/iron/test_mounts.py --engine bin/<editor binary>.mono [--runs 3]` |
| Mounts through the real hot reload (the game assembly that declares a mount is saved while it runs: a swap replaces the mount, keeps its settings, evicts its cached resources and lets the old load context unload; a delta keeps the mount; prints `MNT_HR_TEST_PASS`) | `python3 misc/iron/test_mounts_hot_reload.py --engine bin/<editor binary>.mono` |
| Mounts dock initialising in a headless editor, including thumbnails, notices and drag previews; fails on any `ERROR:` line or leak warning in the output (prints `MNT_EDITOR_TEST_PASS`) | `python3 misc/iron/test_mounts_editor.py --engine bin/<editor binary>.mono` |
| Thumbnails drawn by a real renderer under `xvfb-run` (models, bad textures, disabling a mount mid-draw; fails on any `ERROR:` line or leak warning; skipped without `xvfb-run`; prints `MNT_RENDER_TEST_PASS`) | `python3 misc/iron/test_mounts_render.py --engine bin/<editor binary>.mono` |
| Delta smoke against the engine | `python3 modules/mono/tests/Iron.HotReload.Delta.Tests/smoke/run_smoke.py --engine bin/<editor binary>.mono` |
| Live hot reload against the engine | `python3 modules/mono/tests/hotreload/run_live.py --engine bin/<editor binary>.mono [--sequence body,error,field]`. `--defaults` runs without `IRON_CSHARP_HOT_RELOAD` and with `log_level=verbose` (default on, migration summary printed); `--disabled` runs with `IRON_CSHARP_HOT_RELOAD=0` and requires no hot reload; `--inherited` starts the game with the variables an editor exports while its own setting is off (it follows its setting); `--no-source` deletes the `.csproj` and requires a plain load with a warning; `--library` makes it a two-project solution whose saves edit the referenced library (compiled, watched and swapped with the game) |
| Assets hot reload (the editor reimports a texture, saves a material and finds a changed scene while the game it runs holds them; prints `HRA_TEST_PASS`) | `python3 misc/iron/test_hot_reload_assets.py --engine bin/<editor binary>.mono` |
| One compiler per project (the editor builds, the games it runs only apply what it sends over the debugger channel; two games; a compile error; a game without an editor; asserts one compilation per save; prints `HRS_TEST_PASS`) | `python3 misc/iron/test_hot_reload_shared.py --engine bin/<editor binary>.mono [--instances N]` |
| iOS package restore (any OS, needs network) | `python3 misc/iron/check_ios_dotnet_restore.py` |
| Exposure smoke (every engine class has a C# type, every Iron subsystem is reachable; the windowed run needs `xvfb-run`) | `python3 misc/iron/smoke/exposure/run.py --engine bin/<editor binary>.mono` |
| Native dependency analyzer, export manifest and optimization | `dotnet run -c Release --project misc/iron/native_dependency_tests` (prints four `*_PASS` lines; needs `modules/mono/SdkPackageVersions.props` and `Godot.SourceGenerators/Generated`, both written by `--generate-sdk-metadata-only` or the assembly build) |
| Reload source, pump and build watcher | `dotnet run -c Release --project modules/mono/tests/hotreload/SourceTests` (prints `ALL PASS`; the Watcher checks start real `dotnet build` processes) |
| Occluder sidedness (renders, needs a display and the `csharp` build next to the binary) | `xvfb-run -a python3 modules/raycast/tests/run_sidedness.py --engine bin/<editor binary>.mono` |
| Physics binding types and the Box2D shape-pair test (prints `IRON_SHAPE_PAIR_PASS`) | `cmake -S misc/iron/physics_tests -B /tmp/iron-physics-tests -DIRON_GODOT_CPP_BUILD=bin/iron-physics/<platform>-<arch>-<precision>/physics-bindings && cmake --build /tmp/iron-physics-tests && ctest --test-dir /tmp/iron-physics-tests --output-on-failure` |
| Missing-assembly handling | `python3 misc/iron/test_missing_mono_assemblies.py --engine bin/<editor binary>.mono` |

The engine's own doctest suite (`bin/<editor binary>.mono --headless --test`)
does not cover the managed code. There is no test project for `GodotTools`.
