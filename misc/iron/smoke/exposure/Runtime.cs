using Godot;
using Iron.Networking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

// Exposure smoke: every engine class has a C# type and every Iron subsystem is reachable from C#.
// Arguments after "--": "render" (a window with the opengl3 driver: the renderer draws and reports 3D statistics) or
// "headless" (the headless display server uses the dummy renderer, which draws nothing and reports every renderer feature as unavailable).
public partial class Runtime : Node
{
    // Engine classes that are registered but have no generated C# type, and why. Anything else without a type is a gap.
    // Classes of the GDExtension API (API_EXTENSION) are skipped by the bindings generator by design: the built-in Box2D
    // and Box3D adapters use the same extension ABI as add-ons, and C# reaches them through Box2D and Box3D (BoxPhysics.cs).
    private static readonly HashSet<string> AdapterClasses = new()
    {
        "Box2DPhysicsServer2D", "Box2DDirectBodyState2D", "Box2DDirectSpaceState2D",
        "Box3DPhysicsServer3D", "Box3DPhysicsDirectBodyState3D", "Box3DPhysicsDirectSpaceState3D",
    };

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private Task ProcessFrames(int count) => Frames(SceneTree.SignalName.ProcessFrame, count);
    private Task PhysicsFrames(int count) => Frames(SceneTree.SignalName.PhysicsFrame, count);
    private async Task Frames(StringName signal, int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), signal);
    }

    public override async void _Ready()
    {
        try
        {
            string mode = OS.GetCmdlineUserArgs().FirstOrDefault() ?? "headless";
            Check(mode is "render" or "headless", "unknown mode " + mode);
            // (c) The runtime is .NET 11.
            Check(System.Environment.Version.Major == 11, "runtime is " + System.Environment.Version);
            ClassCoverage();
            PhysicsSubsystem();
            await PhysicsQueries();
            await RenderingSubsystem(mode == "render");
            PanoramaSubsystem();
            McpSubsystem();
            AudioAndInput();
            WorldNodes();
            NavigationSubsystem();
            await NetworkingSubsystem();
            GD.Print("IRON_EXPOSURE_PASS: classes, physics, renderer, Panorama, MCP, SoundSmith, world nodes, navigation, audio, input, networking, .NET " + System.Environment.Version);
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.Print("IRON_EXPOSURE_FAIL: " + error);
            GetTree().Quit(1);
        }
    }

    // (a) Every exposed, enabled engine class has a generated C# type.
    private static void ClassCoverage()
    {
        var generated = new HashSet<string>();
        var assembly = typeof(GodotObject).Assembly;
        foreach (var type in assembly.GetTypes().Where(t => t.Namespace == "Godot"))
        {
            var native = type.GetCustomAttribute<GodotClassNameAttribute>(inherit: false);
            generated.Add(native?.Name ?? type.Name);
        }

        var missing = new List<string>();
        var adapters = new List<string>();
        int checkedCount = 0, internalCount = 0, editorCount = 0;
        foreach (string name in ClassDB.GetClassList())
        {
            if (!ClassDB.IsClassEnabled(name)) continue;
            if (!ClassDB.IsClassExposed(name)) { internalCount++; continue; } // GDREGISTER_INTERNAL_CLASS and runtime classes.
            switch (ClassDB.ClassGetApiType(name))
            {
                case ClassDB.ApiType.Core:
                    checkedCount++;
                    if (!generated.Contains(name)) missing.Add(name);
                    break;
                case ClassDB.ApiType.Editor:
                    // Generated into GodotSharpEditor, which a running game does not load.
                    editorCount++;
                    break;
                default:
                    adapters.Add(name);
                    break;
            }
        }
        Check(missing.Count == 0, "engine classes without a C# type: " + string.Join(", ", missing));
        var unexpected = adapters.Where(a => !AdapterClasses.Contains(a)).ToList();
        Check(unexpected.Count == 0, "unexpected extension-API classes: " + string.Join(", ", unexpected));
        Check(AdapterClasses.All(a => ClassDB.ClassExists(a)), "a Box adapter class is not registered");
        Check(checkedCount > 700, "only " + checkedCount + " core classes checked");
        // The Box settings classes are core API on every platform, so they are generated.
        foreach (string name in new[] { "Box2DWorldSettings", "Box3DWorldSettings", "Box2DBodySleepSettings", "Box3DBodySleepSettings", "BoxPhysicsCollisionFilter" })
        {
            Check(generated.Contains(name) && ClassDB.ClassGetApiType(name) == ClassDB.ApiType.Core, name + " is not core API");
        }
        GD.Print($"classes: {checkedCount} core classes have C# types; {editorCount} editor-API classes (GodotSharpEditor), {internalCount} internal, {adapters.Count} GDExtension adapter classes skipped");
    }

    private static void DriftCheck(Type wrapper, GodotObject server)
    {
        var names = wrapper.GetFields(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(StringName))
            .Select(f => (StringName)f.GetValue(null)!)
            .ToList();
        Check(names.Count > 30, wrapper.Name + ": only " + names.Count + " StringNames found");
        var absent = names.Where(n => !server.HasMethod(n)).Select(n => n.ToString()).ToList();
        Check(absent.Count == 0, wrapper.Name + " calls methods the server lacks: " + string.Join(", ", absent));
    }

    private void PhysicsSubsystem()
    {
        // Settings classes exist on every platform and keep their values.
        var world2 = new Box2DWorldSettings { Substeps = 6, SleepingEnabled = false };
        Check(world2.Substeps == 6 && !world2.SleepingEnabled, "Box2DWorldSettings does not keep its values");
        var world3 = new Box3DWorldSettings { Substeps = 5 };
        Check(world3.Substeps == 5, "Box3DWorldSettings does not keep its values");
        var sleep2 = new Box2DBodySleepSettings();
        var sleep3 = new Box3DBodySleepSettings();
        var filter = new BoxPhysicsCollisionFilter();
        Check(sleep2 != null && sleep3 != null && filter != null, "settings resources");

        // The wrappers reach the adapters on the default spaces.
        Check(PhysicsServer2D.Singleton.GetClass() == "Box2DPhysicsServer2D", "Box2D is not the default 2D server");
        Check(PhysicsServer3D.Singleton.GetClass() == "Box3DPhysicsServer3D", "Box3D is not the default 3D server");
        DriftCheck(typeof(Box2D), PhysicsServer2D.Singleton);
        DriftCheck(typeof(Box3D), PhysicsServer3D.Singleton);
        var space2 = GetViewport().World2D.Space;
        var space3 = GetViewport().World3D.Space;
        Check(Box2D.SpaceGetSubsteps(space2) >= 1, "Box2D.SpaceGetSubsteps");
        Check(Box3D.SpaceGetSubsteps(space3) >= 1, "Box3D.SpaceGetSubsteps");
        Check(Box2D.SpaceIsMutable(space2), "Box2D.SpaceIsMutable outside a step");
        Check(Box3D.SpaceIsMutable(space3), "Box3D.SpaceIsMutable outside a step");
        Check(!Box2D.SpaceIsMutable(new Rid()), "Box2D.SpaceIsMutable accepts an invalid space");
        Check(Box3D.SpaceTryGetAllowedPenetration(space3, out float penetration) && penetration >= 0, "Box3D.SpaceTryGetAllowedPenetration");
        Check(Box2D.SpaceTryGetTimeToSleep(space2, out float timeToSleep) && timeToSleep >= 0, "Box2D.SpaceTryGetTimeToSleep");
        var testSpace = PhysicsServer3D.SpaceCreate();
        try
        {
            world3.ContactRecycleRadius = 0.023f;
            world3.ContactMaxSeparation = 0.087f;
            world3.ContactDefaultBias = 0.45f;
            Check(world3.ApplyToSpace(testSpace), "Box3D contact settings apply");
            using var captured = new Box3DWorldSettings();
            Check(captured.CaptureFromSpace(testSpace), "Box3D contact settings capture");
            Check(Mathf.IsEqualApprox(captured.ContactRecycleRadius, 0.023f), "Box3D contact recycle radius");
            Check(Mathf.IsEqualApprox(captured.ContactMaxSeparation, 0.087f), "Box3D maximum separation");
            Check(Mathf.IsEqualApprox(captured.ContactDefaultBias, 0.45f), "Box3D default bias");
        }
        finally
        {
            PhysicsServer3D.FreeRid(testSpace);
        }
        var counters = Box2D.SpaceGetCounters(space2);
        var profile = Box2D.SpaceGetProfile(space2);
        GD.Print($"physics: Box2D substeps {Box2D.SpaceGetSubsteps(space2)} bodies {counters.BodyCount}, Box3D substeps {Box3D.SpaceGetSubsteps(space3)}");
        Check(profile.Solve >= 0 && profile.Collide >= 0 && profile.Step >= 0 && profile.SolverSetup >= 0 && profile.SensorHits >= 0, "Box2D.SpaceGetProfile has negative timings");
    }

    private async Task PhysicsQueries()
    {
        // Bodies created straight on the physics server, no nodes.
        var space = GetViewport().World3D.Space;
        var shape = PhysicsServer3D.BoxShapeCreate();
        PhysicsServer3D.ShapeSetData(shape, new Vector3(10, 0.5f, 10));
        var body = PhysicsServer3D.BodyCreate();
        PhysicsServer3D.BodySetMode(body, PhysicsServer3D.BodyMode.Static);
        PhysicsServer3D.BodySetSpace(body, space);
        PhysicsServer3D.BodyAddShape(body, shape);
        PhysicsServer3D.BodySetState(body, PhysicsServer3D.BodyState.Transform, new Transform3D(Basis.Identity, new Vector3(0, -0.5f, 0)));
        await PhysicsFrames(3);

        var state = PhysicsServer3D.SpaceGetDirectState(space);
        var ray = state.IntersectRay(PhysicsRayQueryParameters3D.Create(new Vector3(0, 5, 0), new Vector3(0, -5, 0)));
        Check(ray.Count > 0 && Math.Abs(ray["position"].AsVector3().Y) < 0.01f, "PhysicsServer3D ray query");
        var query = new PhysicsShapeQueryParameters3D { Shape = new SphereShape3D { Radius = 0.5f }, Transform = new Transform3D(Basis.Identity, new Vector3(0, 0.2f, 0)) };
        Check(state.IntersectShape(query).Count > 0, "PhysicsServer3D shape query");
        var cast = new PhysicsShapeQueryParameters3D { Shape = new SphereShape3D { Radius = 0.25f }, Transform = new Transform3D(Basis.Identity, new Vector3(0, 3, 0)), Motion = new Vector3(0, -6, 0) };
        var fraction = state.CastMotion(cast);
        Check(fraction.Length == 2 && fraction[0] > 0 && fraction[0] < 1, "PhysicsServer3D CastMotion");
        Check(Box3D.SpaceIntersectRay(space, new Vector3(0, 5, 0), new Vector3(0, -5, 0), out var hit) && Math.Abs(hit.Position.Y) < 0.01f, "Box3D.SpaceIntersectRay");
        Check(Box3D.SpaceOverlapShape(space, new SphereShape3D { Radius = 0.5f }, new Transform3D(Basis.Identity, new Vector3(0, 0.2f, 0))).Length > 0, "Box3D.SpaceOverlapShape");
        PhysicsServer3D.FreeRid(body);
        PhysicsServer3D.FreeRid(shape);

        var sphere = PhysicsServer3D.SphereShapeCreate();
        var floatingBody = PhysicsServer3D.BodyCreate();
        try
        {
            PhysicsServer3D.ShapeSetData(sphere, 0.5f);
            PhysicsServer3D.BodySetMode(floatingBody, PhysicsServer3D.BodyMode.Rigid);
            PhysicsServer3D.BodySetSpace(floatingBody, space);
            PhysicsServer3D.BodyAddShape(floatingBody, sphere);
            PhysicsServer3D.BodySetParam(floatingBody, PhysicsServer3D.BodyParameter.Mass, 1f);
            var attachment = Box3D.BodyGetShapeInstance(floatingBody, 0);
            var wind = Vector3.Right * 20;
            Check(!Box3D.TryApplyWind(attachment, wind, float.NaN, 0), "Box3D accepted nonfinite wind drag");
            Check(!Box3D.TryApplyBuoyancy(attachment, Vector3.Zero, Vector3.Up, 10, Vector3.Zero, 0, 0), "Box3D accepted a zero water normal");
            Check(!Box3D.TryApplyBuoyancy(attachment, Vector3.Up, Vector3.Up, -1, Vector3.Zero, 0, 0), "Box3D accepted negative density");
            Check(Box3D.TryApplyWind(attachment, wind, 1, 0), "Box3D wind rejected");
            Check(Box3D.TryApplyBuoyancy(attachment, Vector3.Up, Vector3.Up, 10, Vector3.Zero, 0, 0), "Box3D buoyancy rejected");
            await PhysicsFrames(1);
            var motion = PhysicsServer3D.BodyGetState(floatingBody, PhysicsServer3D.BodyState.LinearVelocity).AsVector3();
            Check(motion.X > 0 && motion.Y > 0, $"Box3D wind and buoyancy velocity {motion}");
            PhysicsServer3D.BodyRemoveShape(floatingBody, 0);
            PhysicsServer3D.BodyAddShape(floatingBody, sphere);
            Check(!Box3D.TryApplyWind(attachment, wind, 1, 0), "Box3D applied wind to a replacement shape");
        }
        finally
        {
            PhysicsServer3D.FreeRid(floatingBody);
            PhysicsServer3D.FreeRid(sphere);
        }

        // 2D through the nodes.
        var floor = new StaticBody2D { Position = new Vector2(0, 100) };
        floor.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(400, 20) } });
        AddChild(floor);
        await PhysicsFrames(3);
        Check(GetViewport().World2D.DirectSpaceState.IntersectRay(PhysicsRayQueryParameters2D.Create(new Vector2(0, 0), new Vector2(0, 300))).Count > 0, "2D ray query");
        Check(Box2D.SpaceIntersectRay(GetViewport().World2D.Space, new Vector2(0, 0), new Vector2(0, 300), out var hit2) && Math.Abs(hit2.Position.Y - 90) < 1, "Box2D.SpaceIntersectRay");
        floor.QueueFree();
        GD.Print("physics queries: ray, shape, cast and Box wrappers hit the static body");
    }

    private async Task RenderingSubsystem(bool render)
    {
        string method = RenderingServer.GetCurrentRenderingMethod();
        string driver = RenderingServer.GetCurrentRenderingDriverName();
        string adapter = RenderingServer.GetVideoAdapterName();
        Check(method == "gl_compatibility" || (!render && method == "dummy"), "rendering method " + method);
        Check(!render || driver == "opengl3", "rendering driver " + driver);
        Check(adapter != null, "RenderingServer.GetVideoAdapterName");
        var features = RenderingServer.GetRendererFeatures();
        Check(features.Count > 20, "RenderingServer.GetRendererFeatures returned " + features.Count + " entries");
        foreach (string supported in new[] { "lights_directional", "area_lights", "shadows_directional", "mesh_skinning", "multimesh", "gpu_particles_3d", "decals", "glow", "ssao", "ssil", "ssr", "auto_exposure", "depth_of_field" })
            Check(features.ContainsKey(supported) && features[supported].AsBool() == render, "renderer feature " + supported);
        foreach (string unsupported in new[] { "sdfgi", "shader_material_translation" })
            Check(features.ContainsKey(unsupported) && !features[unsupported].AsBool(), "renderer feature " + unsupported + " must be reported unsupported");
        GD.Print($"renderer: {method} / {driver} / {adapter}, {features.Count} features");
        var settings = new[] { "rendering/borealis/shadow_filter", "rendering/borealis/max_shadowed_directional_lights", "rendering/borealis/reflection_resolution" };
        foreach (string setting in settings)
            Check(ProjectSettings.HasSetting(setting), "missing project setting " + setting);
        Check(ProjectSettings.GetSetting("rendering/borealis/max_shadowed_directional_lights").AsInt32() == 2, "default of max_shadowed_directional_lights");

        if (!render) return;
        // A lit 3D scene with a shadow, drawn by the Borealis renderer into its own viewport.
        var viewport = new SubViewport { Size = new Vector2I(160, 120), RenderTargetUpdateMode = SubViewport.UpdateMode.Always, OwnWorld3D = true };
        var camera = new Camera3D();
        camera.LookAtFromPosition(new Vector3(0, 3, 6), Vector3.Zero);
        viewport.AddChild(camera);
        var sun = new DirectionalLight3D { ShadowEnabled = true, RotationDegrees = new Vector3(-50, 30, 0) };
        viewport.AddChild(sun);
        viewport.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(20, 20) } });
        viewport.AddChild(new MeshInstance3D { Mesh = new BoxMesh(), Position = new Vector3(0, 0.5f, 0) });
        viewport.AddChild(new MeshInstance3D { Mesh = new SphereMesh(), Position = new Vector3(2, 0.5f, 0) });
        AddChild(viewport);
        int objects = 0, primitives = 0, calls = 0, shadowCalls = 0;
        for (int frame = 0; frame < 30 && (objects == 0 || calls == 0 || shadowCalls == 0); frame++)
        {
            await ToSignal(RenderingServer.Singleton, "frame_post_draw");
            var rid = viewport.GetViewportRid();
            objects = RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Visible, RenderingServer.ViewportRenderInfo.ObjectsInFrame);
            primitives = RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Visible, RenderingServer.ViewportRenderInfo.PrimitivesInFrame);
            calls = RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Visible, RenderingServer.ViewportRenderInfo.DrawCallsInFrame);
            shadowCalls = RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Shadow, RenderingServer.ViewportRenderInfo.DrawCallsInFrame);
        }
        Check(objects >= 3 && primitives > 0 && calls > 0, $"3D render info is empty: objects {objects} primitives {primitives} calls {calls}");
        Check(shadowCalls > 0, "3D shadow render info is empty");
        GD.Print($"render info: {objects} objects, {primitives} primitives, {calls} draw calls, {shadowCalls} shadow draw calls");
        viewport.QueueFree();
    }

    private void PanoramaSubsystem()
    {
        Check(Engine.HasSingleton("PanoramaServer"), "PanoramaServer singleton");
        Check(PanoramaServer.GetPanelTypes().Contains("Label"), "PanoramaServer.GetPanelTypes");
        Check(PanoramaServer.GetSupportedCssProperties().Count > 10, "PanoramaServer.GetSupportedCssProperties");
        Check(PanoramaServer.GetMenuKitFiles().Length > 0, "PanoramaServer.GetMenuKitFiles");
        var validation = PanoramaServer.ValidateLayout("res://missing_layout.xml");
        Check(validation.ContainsKey("ok"), "PanoramaServer.ValidateLayout");
        var view = new PanoramaView();
        Check(view.IsClass("Control") || view.IsClass("Node") , "PanoramaView");
        view.Free();
        Check(new PanoramaGameMenu() is { } menu && Free(menu), "PanoramaGameMenu");

        // The menu settings: read, apply to a scratch file, reset the controls.
        var settings = PanoramaServer.GetMenuSettings();
        foreach (string section in new[] { "video", "audio", "controls", "gameplay" })
            Check(settings.ContainsKey(section), "menu settings lack " + section);
        const string path = "user://exposure_smoke_settings.cfg";
        var video = settings["video"].AsGodotDictionary();
        Check(PanoramaServer.ApplyMenuSettings(new Godot.Collections.Dictionary { ["video"] = video }, path) == Error.Ok, "PanoramaServer.ApplyMenuSettings");
        Check(Godot.FileAccess.FileExists(path), "ApplyMenuSettings did not save the settings file");
        Check(PanoramaServer.ResetMenuControls(path) == Error.Ok, "PanoramaServer.ResetMenuControls");
        DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));
        GD.Print("panorama: " + PanoramaServer.GetPanelTypes().Length + " panel types, menu settings round trip");
    }

    private static bool Free(GodotObject obj)
    {
        obj.Free();
        return true;
    }

    private static void McpSubsystem()
    {
        Check(Engine.HasSingleton("MCPServer") && Engine.HasSingleton("MCPBridge"), "MCP singletons");
        Check(!McpServer.IsRunning(), "the MCP server must not run unless started");
    }

    private static void AudioAndInput()
    {
        var smith = new SoundSmith();
        smith.SetSampleRate(44100);
        smith.SetChannels(1);
        smith.SetTempo(1.0f);
        var output = smith.Process(new float[2048]);
        Check(output != null, "SoundSmith.Process");

        var stream = new AudioStreamInteractive { ClipCount = 2 };
        Check(stream.ClipCount == 2, "AudioStreamInteractive");

        Check(AudioServer.BusCount >= 1, "AudioServer.BusCount");
        Check(AudioServer.GetMixRate() > 0, "AudioServer.GetMixRate");
        Check(AudioServer.GetBusName(0) == "Master", "AudioServer.GetBusName");

        Check(!Input.IsKeyPressed(Key.A) && !Input.IsActionPressed("ui_accept"), "Input state");
        Check(Input.GetConnectedJoypads() != null, "Input.GetConnectedJoypads");
        Input.ActionPress("ui_accept");
        Check(Input.IsActionPressed("ui_accept"), "Input.ActionPress");
        Input.ActionRelease("ui_accept");
        Check(Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down") == Vector2.Zero, "Input.GetVector");
    }

    private void WorldNodes()
    {
        var water = new WaterVolume3D { Size = new Vector3(4, 2, 4), FluidDensity = 1000 };
        Check(water.Size == new Vector3(4, 2, 4), "WaterVolume3D.Size");
        var smoke = new VolumetricSmoke3D { Radius = 3, Resolution = 16 };
        Check(smoke.Radius == 3, "VolumetricSmoke3D.Radius");
        var breakable = new BreakableBody3D { Health = 5 };
        Check(breakable.Health == 5, "BreakableBody3D.Health");
        var partition = new WorldPartition3D { CellSize = 64, Enabled = false };
        Check(partition.CellSize == 64, "WorldPartition3D.CellSize");
        var origin = new FloatingOrigin { Threshold = 500 };
        Check(origin.Threshold == 500, "FloatingOrigin.Threshold");
        var scape = new WorldScape3D();
        Check(scape.GetClass() == "WorldScape3D", "WorldScape3D");
        AddChild(water);
        AddChild(smoke);
        AddChild(breakable);
        AddChild(partition);
        AddChild(origin);
        foreach (Node node in new Node[] { water, smoke, breakable, partition, origin })
            node.QueueFree();
        scape.Free();
        GD.Print("world nodes: WaterVolume3D, VolumetricSmoke3D, BreakableBody3D, WorldPartition3D, FloatingOrigin, WorldScape3D");
    }

    private static void NavigationSubsystem()
    {
        var map = NavigationServer3D.MapCreate();
        Check(map.IsValid, "NavigationServer3D.MapCreate");
        Check(Math.Abs(NavigationServer3D.MapGetCellSize(map) - 0.25f) < 1e-4f, "NavigationServer3D.MapGetCellSize default");
        Check(NavigationServer3D.MapGetPath(map, Vector3.Zero, Vector3.One, true).Length == 0, "NavigationServer3D.MapGetPath on an empty map");
        Check(NavigationServer3D.GetMaps().Count >= 1, "NavigationServer3D.GetMaps");
        NavigationServer3D.FreeRid(map);
    }

    private static async Task NetworkingSubsystem()
    {
        // ENet listens on UDP: ask the OS for a free port instead of guessing one.
        int port;
        using (var probe = new System.Net.Sockets.UdpClient(0))
        {
            port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }
        Networking.CreateLobby(new LobbyConfig { Name = "exposure", Port = port, MaxPlayers = 4, Hidden = true });
        Check(Networking.IsActive && Networking.IsHost, "Networking.CreateLobby did not start a host session");
        Check(Networking.MaxPlayers == 4 && Networking.ServerName == "exposure", "lobby data");
        await Networking.DisconnectAsync();
        Check(!Networking.IsActive, "Networking.Disconnect left the session active");
        GD.Print("networking: lobby created on port " + port + " and closed");
    }
}
