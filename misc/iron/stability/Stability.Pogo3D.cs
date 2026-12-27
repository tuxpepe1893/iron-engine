using Godot;
using System.Threading.Tasks;
using P3 = Godot.PhysicsServer3D;

public partial class Stability
{
	private async Task Pogo3D()
	{
		var space = Space();
		P3.SpaceSetActive(space, true);
		var support = Body(space, Sphere(.1f));
		var character = Body(space, Sphere(.2f), Vector3.Up * .5f);
		P3.BodySetMode(character, P3.BodyMode.Rigid);
		P3.BodySetParam(character, P3.BodyParameter.GravityScale, 0f);
		P3.BodySetParam(character, P3.BodyParameter.Mass, 1f);
		P3.BodySetParam(character, P3.BodyParameter.LinearDampMode, (int)P3.BodyDampMode.Replace);
		P3.BodySetParam(character, P3.BodyParameter.LinearDamp, 0f);
		P3.BodySetState(character, P3.BodyState.CanSleep, false);
		var frame = Transform3D.Identity;
		Require(!Box3D.PogoJointCreate(character, frame, character, frame).IsValid &&
			!Box3D.MoverJointCreate(support, frame, character, frame.Scaled(Vector3.One * 2)).IsValid,
			"Invalid character joint accepted");
		var pogo = Own(Box3D.PogoJointCreate(support, frame, character, frame));
		var mover = Own(Box3D.MoverJointCreate(support, frame, character, frame));
		Box3DPogoState Spring()
		{
			Require(Box3D.PogoJointTryGetState(pogo, out var state), "Missing pogo state");
			return state;
		}
		Box3DMoverState Drive()
		{
			Require(Box3D.MoverJointTryGetState(mover, out var state), "Missing mover state");
			return state;
		}
		Require(pogo.IsValid && mover.IsValid && Spring() is { Live: true, CurrentLength: .5f, Hertz: 0 } &&
			Drive() is { Live: true, MaxForce: 0 }, "Unexpected character joint defaults");
		Require(!Box3D.PogoJointSetSpring(pogo, -1, 4, 1) &&
			!Box3D.PogoJointSetNormal(pogo, Vector3.Zero) &&
			!Box3D.PogoJointSetForceLimits(pogo, -1, 1) &&
			!Box3D.MoverJointSetVelocity(pogo, Vector3.Up, 1) &&
			!Box3D.MoverJointSetVelocity(mover, Vector3.Up, float.NaN) &&
			!Box3D.PogoJointMake(pogo, support, frame, character, frame, float.NaN, 0),
			"Invalid controls changed character joints");

		var command = new Vector3(2, 10, 0);
		Require(Box3D.PogoJointSetNormal(pogo, Vector3.Up) &&
			Box3D.PogoJointSetForceLimits(pogo, 5000, 5000) &&
			Box3D.PogoJointSetSpring(pogo, 1.5f, 4, 1) &&
			Box3D.MoverJointSetVelocity(mover, command, 5), "Character setup failed");
		await Frames(5);
		Require(Spring() is { CurrentLength: > .5f, Speed: > 0 } &&
			Box3D.JointTryGetReaction(mover, out var reaction) && reaction.Force.DistanceTo(Vector3.Right * 5) < .05f,
			$"Pogo length or planar force cap failed: {Spring()}, {Drive()}");
		await Frames(55);
		Require(Mathf.Abs(Spring().CurrentLength - 1.5f) < .02f &&
			Drive().ActualVelocity.DistanceTo(Vector3.Right * 2) < .02f, "Mover interfered with suspension height");

		P3.BodySetSpace(character, default);
		Require(!Spring().Live && !Drive().Live && Spring().Impulse == 0 && Drive().Velocity == command &&
			Box3D.PogoJointSetSpring(pogo, 1, 4, 1) && Box3D.MoverJointSetVelocity(mover, command, 100),
			"Detached character lost settings");
		P3.BodySetSpace(character, space);
		Require(Spring() is { Live: true, RestLength: 1, DampingRatio: 1, MaxTension: 5000, MaxCompression: 5000 } &&
			Drive() is { Live: true, MaxForce: 100 }, "Character settings did not survive recreation");
		await Frames(60);
		Require(Mathf.Abs(Spring().CurrentLength - 1) < .02f, "Pogo failed to retract");

		// Rotate the character plane from XZ to YZ. The mover must leave X velocity untouched.
		var rotated = new Transform3D(new Basis(Vector3.Back, Mathf.Pi * .5f), Vector3.Zero);
		Require(Box3D.PogoJointSetSpring(pogo, 1, 0, 1) && Box3D.MoverJointSetFrames(mover, frame, rotated) &&
			Box3D.MoverJointSetVelocity(mover, new Vector3(-2, -1, 0), 100), "Plane change failed");
		await Frames(10);
		Require(Drive().ActualVelocity.DistanceTo(Vector3.Down) < .02f &&
			P3.BodyGetDirectState(character).LinearVelocity.DistanceTo(new Vector3(2, -1, 0)) < .02f,
			$"Mover drove the wrong plane: {Drive()}");

		P3.JointClear(pogo);
		P3.JointClear(mover);
		Require(Box3D.PogoJointMake(pogo, default, frame, character, frame, .02f, -.25f) &&
			Box3D.MoverJointMake(mover, default, frame, character, frame) &&
			Spring() is { Live: true, Impulse: .02f, Speed: -.25f } && Drive().Live, "World attachment or warm start failed");
		var before = Spring().CurrentLength;
		Require(Box3D.PogoJointSetFrames(pogo, new Transform3D(Basis.Identity, Vector3.Up * .25f), frame) &&
			Mathf.Abs(Spring().CurrentLength - before + .25f) < .001f, "Pogo support frame was reversed");
		Release(character);
		Require(!Box3D.PogoJointTryGetState(pogo, out _) && !Box3D.MoverJointTryGetState(mover, out _),
			"Freed body retained active character joints");
	}
}
