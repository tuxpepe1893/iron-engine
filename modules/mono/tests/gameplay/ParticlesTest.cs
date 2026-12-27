using Godot;
using Iron.Gameplay;
using System;
using System.Threading.Tasks;

public partial class ParticlesTest : Node
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private async Task Ticks(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    public override async void _Ready()
    {
        try
        {
            var sprite = new GradientTexture2D();
            var scene = SboxScene.Parse("""
                {"GameObjects":[
                  {"Name":"Spray","Components":[
                    {"__type":"Sandbox.ParticleConeEmitter","Burst":0,"Rate":500,"ConeAngle":31.4,"ConeNear":1,"ConeFar":50,
                     "Duration":3,"Loop":true,"__guid":"7bd118c9-538f-46df-a10f-3f1b415af710"},
                    {"__type":"Sandbox.ParticleSpriteRenderer","Texture":"disc.vtex","Scale":2},
                    {"__type":"Sandbox.ParticleEffect","MaxParticles":5000,
                     "Lifetime":{"Type":"Range","Evaluation":"Seed","Constants":"1,2,0,0"},
                     "StartVelocity":{"Type":"Range","Evaluation":"Seed","Constants":"100,200,0,0"},
                     "ApplyShape":true,"Scale":{"Type":"Curve","Evaluation":"Life","CurveA":{
                       "rangey":"0,3","frames":[{"x":0,"y":0},{"x":0.5,"y":1},{"x":1,"y":0}]}},
                     "ApplyAlpha":true,"Alpha":{"Type":"Curve","CurveA":[{"x":0,"y":1},{"x":1,"y":0}]},
                     "ApplyColor":true,"Gradient":{"Type":"Range","ConstantA":"1,1,0,1","ConstantB":"1,0.2,0,1"}}]},
                  {"Name":"Sparks","Components":[
                    {"__type":"Sandbox.ParticleEffect","MaxParticles":12,"Lifetime":{"Type":"Range","Constants":"10,4,0,0"},
                     "Force":true,"ForceDirection":"0,0,-900","Collision":true,"CollisionRadius":2,"Bounce":0.1,
                     "Friction":{"Type":"Range","Constants":"0.4,0,0,0"},"Damping":1},
                    {"__type":"Sandbox.ParticleSpriteRenderer","Texture":"disc.vtex","Additive":true,"Shadows":true},
                    {"__type":"Sandbox.ParticleBoxEmitter","Burst":10000,"Delay":0.1,"Loop":false,"Size":"10,20,30"}]},
                  {"Name":"Parent","Components":[
                    {"__type":"Sandbox.ParticleEffect","Lifetime":1,"LocalSpace":1},
                    {"__type":"Sandbox.ParticleSpriteRenderer"}],
                   "Children":[{"Name":"Child","Components":[
                     {"__type":"Sandbox.ParticleSphereEmitter","Burst":1,"Loop":false,"Radius":10,"OnEdge":true},
                     {"__type":"Sandbox.ParticleRingEmitter","Burst":2,"Loop":false,"Radius":20,"RateOverDistance":10}]}]}
                ]}
                """, resolveParticleTexture: path => path == "disc.vtex" ? sprite : null);
            Check(scene.Warnings.Count == 0, string.Join(", ", scene.Warnings));
            AddChild(scene.Root);
            var spray = scene.Root.GetNode("Spray").GetComponent<ParticleEffect>();
            var cone = spray.GameObject.GetComponent<ParticleConeEmitter>();
            var layer = spray.GameObject.GetComponent<ParticleSpriteRenderer>();
            Check(cone == scene.Objects[Guid.Parse("7bd118c9-538f-46df-a10f-3f1b415af710")] &&
                cone.Effect == spray && cone.ConeAngle == 31.4f && Mathf.IsEqualApprox(cone.ConeNear, .0254f),
                "Component order, GUID, cone settings");
            Check(spray.MaxParticles == 5000 && spray.Particles.Lifetime == 2 &&
                spray.Material.LifetimeRandomness == .5 && spray.Material.ColorInitialRamp != null &&
                spray.Material.ScaleCurve is CurveTexture curve && Mathf.IsEqualApprox(curve.Curve.Sample(.5f), 3) &&
                spray.Material.AlphaCurve != null, "Lifetime, gradient, alpha and shape curves");
            Check(layer.Material.AlbedoTexture == sprite && layer.Material.VertexColorUseAsAlbedo &&
                layer.Material.BillboardMode == BaseMaterial3D.BillboardModeEnum.Particles &&
                layer.Sprite.Size.IsEqualApprox(Vector2.One * .0508f) &&
                spray.Particles.DrawPass1 == layer.Sprite, "Sprite material and draw pass");

            var sparks = scene.Root.GetNode("Sparks").GetComponent<ParticleEffect>();
            var box = sparks.GameObject.GetComponent<ParticleBoxEmitter>();
            Check(box.Size.IsEqualApprox(new Vector3(20,30,10) * SboxScene.MetresPerInch) &&
                sparks.Material.Gravity.IsEqualApprox(Vector3.Down * (900 * SboxScene.MetresPerInch)) &&
                sparks.Material.CollisionMode == ParticleProcessMaterial.CollisionModeEnum.Rigid &&
                Mathf.IsEqualApprox(sparks.Material.CollisionFriction, .2f) &&
                Mathf.IsEqualApprox(sparks.Material.CollisionBounce, .1f) &&
                sparks.GameObject.GetComponent<ParticleSpriteRenderer>().Material.BlendMode == BaseMaterial3D.BlendModeEnum.Add,
                "Box, collision and additive rendering");
            var parent = scene.Root.GetNode("Parent").GetComponent<ParticleEffect>();
            var child = scene.Root.GetNode<Node3D>("Parent/Child");
            Check(parent.Particles.LocalCoords && child.GetComponent<ParticleSphereEmitter>().Effect == parent &&
                child.GetComponent<ParticleRingEmitter>().Effect == parent, "Descendant emission target");
            await Ticks(3);
            Check(spray.TotalEmitted > 0 && sparks.TotalEmitted == 0 && parent.TotalEmitted == 3, "Rate, delay, shared bursts");
            cone.DisableLooping();
            var count = spray.TotalEmitted;
            child.Position = Vector3.Right * 2.55f;
            await Ticks(8);
            Check(spray.TotalEmitted == count && sparks.TotalEmitted == 12 && !box.Emit() &&
                parent.TotalEmitted == 13, "Capacity, suspension or distance emission");
            cone.ResetEmitter();
            await Ticks(2);
            Check(spray.TotalEmitted > count, "Emitter reset");
            GD.Print("IRON_GAMEPLAY_PARTICLES_PASS");
            GetTree().Quit();
        }
        catch (Exception e) { GD.PushError(e.ToString()); GetTree().Quit(1); }
    }
}
