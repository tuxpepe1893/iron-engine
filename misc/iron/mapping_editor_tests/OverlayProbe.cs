using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Runs inside a visible editor on Xvfb with Borealis (misc/iron/test_mapping_editor.py) and sets up what the mapping editor
/// draws over the 3D viewport: the translucent fill of the selected faces (Selection Overlay) and the red outline of bad faces.
/// The window cannot be read back from inside the editor, so the probe asks the test for screenshots: it prints
/// <c>MAP_OVERLAY_SHOT name</c> and waits for the file name.png in the folder MAP_OVERLAY_DIR, and it prints the window
/// pixels of the points to look at as <c>MAP_OVERLAY_POINT name x y</c>. The test reads the pixels.
/// </summary>
[Tool]
public partial class OverlayProbe : Node3D
{
    private bool _failed;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private async Task Frames(int count)
    {
        for (var i = 0; i < count; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public override void _Ready()
    {
        if (Engine.IsEditorHint())
            _ = Run();
    }

    private async Task Run()
    {
        try
        {
            await Frames(20);
            await RunChecks();
        }
        catch (Exception e)
        {
            Print($"MAP_OVERLAY_FAIL exception: {e}");
            _failed = true;
        }
        Print("MAP_OVERLAY_DONE");
        GetTree().Quit(_failed ? 1 : 0);
    }

    private static IEnumerable<Node> Descendants(Node root)
    {
        foreach (var child in root.GetChildren())
        {
            yield return child;
            foreach (var d in Descendants(child))
                yield return d;
        }
    }

    private static IEnumerable<Node> EditorNodes() => Descendants(EditorInterface.Singleton.GetBaseControl().GetTree().Root);

    private Button FindButton(string text) => EditorNodes().OfType<Button>().First(b => b.Text == text && b.IsVisibleInTree());

    private void PressTool(string tooltip) => EditorNodes().OfType<Button>().First(b => b.TooltipText == tooltip && b.ToggleMode).EmitSignal(BaseButton.SignalName.Pressed);

    // Asks the test for a screenshot of the screen as it is now.
    private async Task Shot(string name)
    {
        await Frames(10);
        var path = System.IO.Path.Combine(OS.GetEnvironment("MAP_OVERLAY_DIR"), name + ".png");
        Print("MAP_OVERLAY_SHOT " + name);
        while (!System.IO.File.Exists(path))
            await Frames(1);
    }

    private static void Point(string name, Vector2 window) => Print($"MAP_OVERLAY_POINT {name} {(int)MathF.Round(window.X)} {(int)MathF.Round(window.Y)}");

    private async Task RunChecks()
    {
        var plugin = EditorNodes().First(n => n.GetClass() == "MappingEditorPlugin");
        var root = EditorInterface.Singleton.GetEditedSceneRoot();
        var box = new PolygonMeshInstance3D { Name = "Box", PolygonMesh = PolygonMesh.CreateBox(new Aabb(new Vector3(-1, -1, -1), new Vector3(2, 2, 2))) };
        var bad = new PolygonMeshInstance3D { Name = "Bad", Position = new Vector3(3.5f, 0, 0), PolygonMesh = PolygonMesh.CreateBox(new Aabb(new Vector3(-1, -1, -1), new Vector3(2, 2, 2))) };
        foreach (var node in new[] { box, bad })
        {
            root.AddChild(node);
            node.Owner = root;
        }
        // Lifting one corner of a face off its plane makes the faces around it non-planar: bad faces.
        var lifted = bad.PolygonMesh.GetFaceVertices(0)[0];
        bad.PolygonMesh.SetVertexPosition(lifted, bad.PolygonMesh.GetVertexPosition(lifted) + bad.PolygonMesh.GetFaceNormal(0) * 0.4f);

        var viewport = EditorNodes().First(n => n.GetClass() == "Node3DEditorViewport");
        var camera = Descendants(viewport).OfType<Camera3D>().First();
        var surface = Descendants(viewport).OfType<Control>().First(c => c.GetSignalConnectionList(Control.SignalName.GuiInput).Count > 0);
        await Frames(10);
        for (var i = 0; i < 6; i++)
            surface.EmitSignal(Control.SignalName.GuiInput, new InputEventMouseButton { Position = surface.Size / 2, ButtonIndex = MouseButton.WheelDown, Pressed = true });
        await Frames(30);
        // Window position of a world point.
        Vector2 Window(Vector3 world) => surface.GetGlobalRect().Position + camera.UnprojectPosition(world);

        EditorNodes().OfType<Button>().First(b => b.Text == "Mapping" && b.ToggleMode).ButtonPressed = true;
        EditorInterface.Singleton.GetSelection().Clear();
        EditorInterface.Singleton.GetSelection().AddNode(box);
        await Frames(5);
        PressTool("Face");
        await Frames(3);

        // The face the camera sees: the top, its center, and a point on it that no wireframe line crosses.
        var top = Enumerable.Range(0, box.PolygonMesh.GetFaceCount()).First(f => box.PolygonMesh.GetFaceNormal(f).DistanceTo(Vector3.Up) < 0.01f);
        var inside = Window(new Vector3(0.3f, 1, 0.2f));
        plugin.Call("_set_element_selection", box, 3, new[] { top });
        Point("inside", inside);
        Point("away", Window(new Vector3(-0.3f, -1, 0.2f)));
        var check = FindCheck("Selection Overlay");
        check.ButtonPressed = true;
        await Shot("overlay-on");
        check.ButtonPressed = false;
        await Shot("overlay-off");
        check.ButtonPressed = true;

        // Bad faces: the red outline runs along the edge of a bad face; the healthy box has none.
        EditorInterface.Singleton.GetSelection().Clear();
        EditorInterface.Singleton.GetSelection().AddNode(bad);
        plugin.Call("_set_element_selection", box, 3, Array.Empty<int>());
        var corners = bad.PolygonMesh.GetFaceVertices(0);
        var from = bad.GlobalTransform * bad.PolygonMesh.GetVertexPosition(corners[1]);
        var to = bad.GlobalTransform * bad.PolygonMesh.GetVertexPosition(corners[2]);
        Point("bad-edge", Window((from + to) / 2));
        Point("healthy-edge", Window(new Vector3(0, 1, 1)));
        await Shot("bad-face");
    }

    private CheckBox FindCheck(string text) => EditorNodes().OfType<CheckBox>().First(c => c.Text == text && c.IsVisibleInTree());
}
