using Godot;
using Iron.Gameplay;
using System;

public partial class NavimportTest : Node
{
    private NavMeshAgent _agent;
    private Node3D _actor;
    private int _tick;
    private bool _sawPath;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    public override void _Ready()
    {
        try
        {
            var mesh = new NavigationMesh();
            mesh.SetVertices(new Vector3[] { new(-2, 0, -2), new(2, 0, -2), new(2, 0, 2), new(-2, 0, 2) });
            mesh.AddPolygon(new[] { 0, 1, 2, 3 });
            AddChild(new NavigationRegion3D { NavigationMesh = mesh });
            var scene = SboxScene.Parse("""
                {"RootObject":{"Name":"Walker","Components":[{
                    "__type":"Sandbox.NavMeshAgent","__guid":"d539dd22-e932-481a-b04c-404247945fb7",
                    "Height":64,"Radius":16,"MaxSpeed":120,"Acceleration":50,
                    "Separation":0.25,"UpdatePosition":false,"UpdateRotation":true
                }]}}
                """);
            var source = (NavMeshAgent)scene.Objects[Guid.Parse("d539dd22-e932-481a-b04c-404247945fb7")];
            Check(scene.Warnings.Count == 0 && Mathf.IsEqualApprox(source.Acceleration, 1.27f) &&
                Mathf.IsEqualApprox(source.MaxSpeed, 3.048f) && Mathf.IsEqualApprox(source.Height, 1.6256f) &&
                Mathf.IsEqualApprox(source.Radius, 0.4064f) && source.Separation == 0.25f, "Imported units and settings");
            var packed = new PackedScene();
            Check(packed.Pack(scene.Root) == Error.Ok, "Pack navigation component");
            scene.Root.Free();
            var copy = packed.Instantiate();
            AddChild(copy);
            _actor = copy.GetNode<Node3D>("Walker");
            _agent = _actor.GetComponent<NavMeshAgent>();
            Check(_agent.Active && !_agent.UpdatePosition && _agent.UpdateRotation, "Discover active agent after packing");
            _agent.Separation = 0;
            _agent.SetPath(new[] { Vector3.Right, Vector3.Right + Vector3.Forward });
            var path = _agent.GetPath();
            path[0] = Vector3.Zero;
            Check(_agent.GetLookAhead(1.5f).IsEqualApprox(Vector3.Right + Vector3.Forward * 0.5f), "Path copy and corner lookahead");
        }
        catch (Exception e) { Fail(e); }
    }

    private void Fail(Exception e)
    {
        GD.PushError(e.ToString());
        GetTree().Quit(1);
    }

    public override void _PhysicsProcess(double delta)
    {
        try
        {
            if (++_tick == 5)
            {
                Check(_agent.AgentPosition.X > 0 && _actor.GlobalPosition.IsZeroApprox() && _agent.Velocity.X > 0 &&
                    _agent.Velocity.X < 0.2f && (-_actor.GlobalBasis.Z).IsEqualApprox(Vector3.Right), "Accelerate independently and face movement");
                _agent.Enabled = false;
                Check(!_agent.IsNavigating && !_agent.TargetPosition.HasValue && _agent.Velocity.IsZeroApprox(), "Disable cancels movement");
                _agent.Enabled = true;
                _agent.UpdatePosition = true;
                _agent.Acceleration = 30;
                _agent.Separation = 0.25f;
                _agent.SetAgentPosition(Vector3.Zero);
                _agent.NavigationLayers = 2; // No region serves this layer.
                _agent.MoveTo(Vector3.Forward);
                Check(_agent.IsPathPending, "Deferred navigation query");
            }
            else if (_tick > 5)
            {
                if (_tick == 10)
                {
                    Check(_agent.IsPathPending && !_agent.IsNavigating && _agent.Velocity.IsZeroApprox() &&
                        _agent.TargetPosition == Vector3.Forward, "Retain destination until a route exists");
                    _agent.NavigationLayers = 1;
                }
                _sawPath |= _agent.IsNavigating && _agent.WishVelocity.Z < 0;
                if (_tick >= 110) throw new Exception("Navigation did not finish");
                if (_agent.TargetPosition.HasValue) return;
                Check(_sawPath && _actor.GlobalPosition.DistanceTo(Vector3.Forward) < 0.01f &&
                    _agent.Velocity.IsZeroApprox(), "Navigation map arrival");
                _agent.MoveTo(Vector3.Zero);
                _agent.Stop();
                Check(!_agent.IsPathPending && !_agent.TargetPosition.HasValue, "Cancel pending request");
                GD.Print("IRON_GAMEPLAY_NAVIMPORT_PASS");
                GetTree().Quit();
            }
        }
        catch (Exception e) { Fail(e); }
    }
}
