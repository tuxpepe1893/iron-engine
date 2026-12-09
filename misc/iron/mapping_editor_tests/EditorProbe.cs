using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

/// <summary>
/// Runs inside the editor (misc/iron/test_mapping_editor.py: --headless --editor on the test project) and drives the
/// mapping editor's move modes the way a mapper does: it presses the panel's buttons and sends mouse and key events to
/// the 3D viewport. Prints <c>MAP_EDITOR_OK name</c> lines and <c>MAP_EDITOR_DONE</c>.
/// </summary>
[Tool]
public partial class EditorProbe : Node3D
{
    private bool _failed;
    private Node _plugin = null!;
    private Control _surface = null!;
    private Camera3D _camera = null!;
    private PolygonMeshInstance3D _box = null!;
    private PolygonMeshInstance3D _target = null!;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Check(string name, bool ok, string detail = "")
    {
        if (ok)
            Print($"MAP_EDITOR_OK {name}");
        else
        {
            _failed = true;
            Print($"MAP_EDITOR_FAIL {name}: {detail}");
        }
    }

    private async Task Frames(int count)
    {
        for (var i = 0; i < count; i++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public override void _Ready()
    {
        if (!Engine.IsEditorHint())
            return;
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
            Print($"MAP_EDITOR_FAIL exception: {e}");
            _failed = true;
        }
        Print("MAP_EDITOR_DONE");
        GetTree().Quit(_failed ? 1 : 0);
    }

    // ----- Finding things in the editor -----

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

    private void Press(string text) => FindButton(text).EmitSignal(BaseButton.SignalName.Pressed);

    // The mode buttons of the selection section; the 3D editor has a Transform menu of its own.
    private void PressMode(string text) => EditorNodes().OfType<Button>().First(b => b.Text == text && b.ToggleMode && b.IsVisibleInTree() && b.TooltipText.Length > 20).EmitSignal(BaseButton.SignalName.Pressed);

    private void PressTool(string tooltip) => EditorNodes().OfType<Button>().First(b => b.TooltipText == tooltip && b.ToggleMode).EmitSignal(BaseButton.SignalName.Pressed);

    private Vector3 Fields()
    {
        var spins = EditorNodes().OfType<SpinBox>().Where(s => s.IsVisibleInTree() && s.GetLineEdit().TooltipText.StartsWith("Moves the selection")).ToArray();
        return new Vector3((float)spins[0].Value, (float)spins[1].Value, (float)spins[2].Value);
    }

    private void SelectPositionSpace(int index)
    {
        var option = EditorNodes().OfType<OptionButton>().First(o => o.ItemCount == 2 && o.GetItemText(0) == "Global" && o.GetItemText(1) == "Local");
        option.Select(index);
        option.EmitSignal(OptionButton.SignalName.ItemSelected, index);
    }

    private void SelectElements(int tool, params int[] ids) => _plugin.Call("_set_element_selection", _box, tool, ids);

    private int[] AllVertices() => Enumerable.Range(0, _box.PolygonMesh.GetVertexCount()).ToArray();

    private Vector3 World(PolygonMeshInstance3D node, int vertex) => node.GlobalTransform * node.PolygonMesh.GetVertexPosition(vertex);

    private Aabb WorldBounds(PolygonMeshInstance3D node)
    {
        var box = new Aabb(World(node, 0), Vector3.Zero);
        for (var v = 1; v < node.PolygonMesh.GetVertexCount(); v++)
            box = box.Expand(World(node, v));
        return box;
    }

    private void Undo() => EditorInterface.Singleton.GetEditorUndoRedo().GetHistoryUndoRedo(EditorInterface.Singleton.GetEditorUndoRedo().GetObjectHistoryId(_box)).Undo();

    private void Redo() => EditorInterface.Singleton.GetEditorUndoRedo().GetHistoryUndoRedo(EditorInterface.Singleton.GetEditorUndoRedo().GetObjectHistoryId(_box)).Redo();

    // ----- Input to the 3D viewport -----

    private Vector2 Screen(Vector3 world) => _camera.UnprojectPosition(world);

    private void Send(InputEvent e) => _surface.EmitSignal(Control.SignalName.GuiInput, e);

    private void Mouse(Vector2 position, bool pressed, bool motion = false)
    {
        if (motion)
            Send(new InputEventMouseMotion { Position = position, GlobalPosition = position, ButtonMask = pressed ? MouseButtonMask.Left : 0 });
        else
            Send(new InputEventMouseButton { Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = pressed, ButtonMask = pressed ? MouseButtonMask.Left : 0 });
    }

    private void Key(Key key, bool pressed) => Send(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = pressed });

    // Press at one place, drag to another, release.
    private void Drag(Vector2 from, Vector2 to, bool release = true)
    {
        Mouse(from, false, true);
        Mouse(from, true);
        for (var i = 1; i <= 4; i++)
            Mouse(from.Lerp(to, i / 4f), true, true);
        if (release)
            Mouse(to, false);
    }

    // World length of some pixels at a point, as the plugin sizes its handles.
    private float PixelSize(Vector3 point, float pixels)
    {
        var depth = -_camera.GlobalTransform.Basis.Z.Dot(point - _camera.GlobalPosition);
        var screen = Screen(point);
        return (_camera.ProjectPosition(screen + new Vector2(pixels, 0), depth) - _camera.ProjectPosition(screen, depth)).Length();
    }

    private bool Near(Vector3 a, Vector3 b, float tolerance = 0.02f) => a.DistanceTo(b) < tolerance;

    private static PolygonMeshInstance3D MakeBox(string name, Vector3 position, float half)
    {
        var mesh = PolygonMesh.CreateBox(new Aabb(new Vector3(-half, -half, -half), new Vector3(half, half, half) * 2));
        return new PolygonMeshInstance3D { Name = name, Position = position, PolygonMesh = mesh };
    }

    // ----- The checks -----

    private async Task RunChecks()
    {
        _plugin = EditorNodes().First(n => n.GetClass() == "MappingEditorPlugin");
        Check("plugin", true);
        var root = EditorInterface.Singleton.GetEditedSceneRoot();
        _box = MakeBox("Box", new Vector3(0.5f, 0, 0), 1f);
        _target = MakeBox("Target", new Vector3(4, 0, 0), 1.5f);
        foreach (var node in new[] { _box, _target })
        {
            root.AddChild(node);
            node.Owner = root;
        }
        var viewport = EditorNodes().First(n => n.GetClass() == "Node3DEditorViewport");
        _camera = Descendants(viewport).OfType<Camera3D>().First();
        _surface = Descendants(viewport).OfType<Control>().First(c => c.GetSignalConnectionList(Control.SignalName.GuiInput).Count > 0);
        GetTree().Root.Size = new Vector2I(1600, 900);
        await Frames(10);

        // Zoom the view out so everything is on screen in the narrow viewport.
        for (var i = 0; i < 12; i++)
            Send(new InputEventMouseButton { Position = new Vector2(170, 350), ButtonIndex = MouseButton.WheelDown, Pressed = true });
        await Frames(30);

        var toggle = EditorNodes().OfType<Button>().First(b => b.Text == "Mapping" && b.ToggleMode);
        toggle.ButtonPressed = true;
        EditorInterface.Singleton.GetSelection().Clear();
        EditorInterface.Singleton.GetSelection().AddNode(_box);
        await Frames(5);

        await PivotChecks();
    }

    private async Task PivotChecks()
    {
        PressTool("Vertex");
        await Frames(2);
        SelectElements(1, AllVertices());
        await Frames(2);
        SelectPositionSpace(1);
        // In the space of the pivot the fields show the center of the selection, (0.5, 0, 0), minus the pivot.
        Check("pivot-fields-start", Near(Fields(), Vector3.Zero), $"{Fields()}");
        Press("Next Pivot");
        Check("pivot-next", Near(Fields(), new Vector3(1, 1, 1)), $"{Fields()}");
        Press("Next Pivot");
        Check("pivot-next-again", Near(Fields(), new Vector3(-1, 1, 1)), $"{Fields()}");
        Press("Previous Pivot");
        Check("pivot-previous", Near(Fields(), new Vector3(1, 1, 1)), $"{Fields()}");
        Undo();
        Check("pivot-undo", Near(Fields(), new Vector3(-1, 1, 1)), $"{Fields()}");
        Redo();
        Check("pivot-redo", Near(Fields(), new Vector3(1, 1, 1)), $"{Fields()}");
        Press("Center Pivot");
        Check("pivot-center", Near(Fields(), Vector3.Zero), $"{Fields()}");
        Press("Pivot To World Origin");
        Check("pivot-world-origin", Near(Fields(), new Vector3(0.5f, 0, 0)), $"{Fields()}");
        Press("Clear Pivot");
        Check("pivot-clear", Near(Fields(), Vector3.Zero), $"{Fields()}");

        // Pivot mode: hold Space and click a vertex of another mesh.
        PressMode("Pivot");
        var corner = Enumerable.Range(0, 8).Select(v => World(_target, v)).OrderBy(p => p.DistanceTo(_camera.GlobalPosition)).First();
        var inside = Screen(corner).MoveToward(Screen(_target.GlobalPosition), 3);
        Key(Godot.Key.Space, true);
        Mouse(inside, false, true);
        Mouse(inside, true);
        Mouse(inside, false);
        Key(Godot.Key.Space, false);
        Check("pivot-pick-vertex", Near(Fields(), new Vector3(0.5f, 0, 0) - corner), $"{Fields()} corner {corner} at {inside}");
        Undo();
        Check("pivot-pick-undo", Near(Fields(), Vector3.Zero), $"{Fields()}");
        await GizmoChecks();
        await MoveModeChecks();
    }

    private Vector3[] Snapshot(PolygonMeshInstance3D node) => Enumerable.Range(0, node.PolygonMesh.GetVertexCount()).Select(v => World(node, v)).ToArray();

    private static bool Same(Vector3[] a, Vector3[] b) => a.Length == b.Length && a.Zip(b).All(p => p.First.DistanceTo(p.Second) < 0.01f);

    // The corner of the target that a drag snaps to: its top front corner nearest the box.
    private Vector3 TargetCorner() => World(_target, Enumerable.Range(0, 8).OrderBy(v => World(_target, v).DistanceTo(new Vector3(2.5f, 1.5f, 1.5f))).First());

    // The handle of the transform gizmo that moves along Z, and where a drag from it with a pixel offset goes.
    private (Vector2 From, Vector2 Dir) ZHandle(Vector3 center)
    {
        var dir = (Screen(center + Vector3.Back * 0.1f) - Screen(center)).Normalized();
        return (Screen(center) + dir * 90, dir);
    }

    private async Task GizmoChecks()
    {
        // Dragging the gizmo in the pivot mode moves the pivot and leaves the geometry.
        Press("Clear Pivot");
        PressMode("Pivot");
        var before = Snapshot(_box);
        var (from, dir) = ZHandle(WorldBounds(_box).GetCenter());
        Drag(from, from + dir * 30);
        await Frames(1);
        var fields = Fields();
        Check("pivot-gizmo-drag", Mathf.Abs(fields.Z) > 0.05f && Mathf.Abs(fields.X) < 0.01f && Mathf.Abs(fields.Y) < 0.01f && Same(before, Snapshot(_box)), $"{fields}");
        Undo();
        Check("pivot-gizmo-undo", Near(Fields(), Vector3.Zero), $"{Fields()}");

        // In the transform mode an installed pivot follows the elements it is dragged along with.
        PressMode("Transform");
        Press("Next Pivot");
        var pivotFields = Fields();
        var center = WorldBounds(_box).GetCenter();
        (from, dir) = ZHandle(new Vector3(-0.5f, -1, -1));
        Drag(from, from + dir * 30);
        await Frames(1);
        var moved = WorldBounds(_box).GetCenter() - center;
        Check("pivot-follows-translation", moved.Z > 0.05f && Near(Fields(), pivotFields), $"moved {moved} fields {Fields()} was {pivotFields}");
        Undo();
        Check("pivot-follows-undo", Near(Fields(), pivotFields) && Near(WorldBounds(_box).GetCenter(), center), $"{Fields()} {WorldBounds(_box).GetCenter()}");

        // Alt+Right turns the selection about the pivot: the vertex on it stays put.
        var corner = World(_box, Enumerable.Range(0, 8).OrderBy(v => World(_box, v).DistanceTo(new Vector3(-0.5f, -1, -1))).First());
        before = Snapshot(_box);
        Send(new InputEventKey { Keycode = Godot.Key.Right, PhysicalKeycode = Godot.Key.Right, Pressed = true, AltPressed = true });
        var after = Snapshot(_box);
        Check("rotate-about-pivot", !Same(before, after) && after.Any(p => Near(p, corner)) && before.Zip(after).Count(p => !Near(p.First, p.Second)) >= 4, $"{corner}");
        Undo();
        Press("Clear Pivot");

        // Set Origin To Pivot in the object tool: the origin goes to the pivot, the geometry stays.
        PressTool("Object");
        await Frames(2);
        before = Snapshot(_box);
        var position = _box.Position;
        Press("Next Pivot");
        Press("Set Origin To Pivot");
        Check("set-origin-to-pivot", Near(_box.GlobalPosition, new Vector3(-0.5f, -1, -1)), $"{_box.GlobalPosition}");
        Check("set-origin-keeps-geometry", Same(before, Snapshot(_box)));
        Undo();
        Check("set-origin-undo", Near(_box.Position, position) && Same(before, Snapshot(_box)), $"{_box.Position}");
        Undo();
        PressTool("Vertex");
        await Frames(2);
        SelectElements(1, AllVertices());
        await Frames(2);
    }

    private async Task MoveModeChecks()
    {
        // Resize: drag the +X face of the box around the selection out; the -X face stays.
        PressMode("Resize");
        var before = Snapshot(_box);
        var bounds = WorldBounds(_box);
        var face = new Vector3(bounds.End.X, bounds.GetCenter().Y, bounds.GetCenter().Z);
        var wanted = face + Vector3.Right * 0.5f;
        Drag(Screen(face), Screen(wanted));
        await Frames(1);
        var resized = WorldBounds(_box);
        Check("resize-drag", Mathf.Abs(resized.End.X - wanted.X) < 0.02f && Mathf.Abs(resized.Size.Y - bounds.Size.Y) < 0.01f && Mathf.Abs(resized.Size.Z - bounds.Size.Z) < 0.01f, $"{resized} from {bounds}");
        Check("resize-keeps-opposite-face", Mathf.Abs(resized.Position.X - bounds.Position.X) < 0.01f, $"{resized.Position.X} {bounds.Position.X}");
        Undo();
        Check("resize-undo", Same(before, Snapshot(_box)));

        // Escape cancels a drag in progress.
        Drag(Screen(face), Screen(wanted), release: false);
        var during = WorldBounds(_box);
        Key(Godot.Key.Escape, true);
        Mouse(Screen(wanted), false);
        Check("resize-cancel", Mathf.Abs(during.End.X - wanted.X) < 0.02f && Same(before, Snapshot(_box)), $"{during}");

        // A right-click cancels it too.
        Drag(Screen(face), Screen(wanted), release: false);
        during = WorldBounds(_box);
        Send(new InputEventMouseButton { Position = Screen(wanted), GlobalPosition = Screen(wanted), ButtonIndex = MouseButton.Right, Pressed = true, ButtonMask = MouseButtonMask.Left | MouseButtonMask.Right });
        Check("resize-right-cancel", Mathf.Abs(during.End.X - wanted.X) < 0.02f && Same(before, Snapshot(_box)), $"{during}");
        Mouse(Screen(wanted), false);

        // With vertex snapping on, the face goes to the vertex of the target under the cursor.
        var snapTo = TargetCorner();
        var cursor = Screen(snapTo).MoveToward(Screen(_target.GlobalPosition), 3);
        FindButton("Vertex Snapping").ButtonPressed = true;
        Drag(Screen(face), cursor);
        await Frames(1);
        Check("resize-vertex-snap", Mathf.Abs(WorldBounds(_box).End.X - snapTo.X) < 0.02f && Mathf.Abs(WorldBounds(_box).Size.Y - bounds.Size.Y) < 0.01f, $"{WorldBounds(_box)} corner {snapTo}");
        Undo();

        // Shear: drag the X bar at the end of the Y arrow by one unit. The box is two tall, so the top slides one and the bottom
        // minus one.
        PressMode("Shear");
        var origin = bounds.GetCenter();
        var tip = origin + Vector3.Up * PixelSize(origin, 60);
        Drag(Screen(tip), Screen(tip + Vector3.Right));
        await Frames(1);
        var sheared = Snapshot(_box);
        var expected = before.Select(p => p + Vector3.Right * (p.Y - origin.Y)).ToArray();
        Check("shear-drag", Same(sheared, expected), $"{sheared[0]} expected {expected[0]}");
        Check("shear-keeps-center", Near(WorldBounds(_box).GetCenter(), origin), $"{WorldBounds(_box).GetCenter()}");
        Undo();
        Check("shear-undo", Same(before, Snapshot(_box)));

        // Dragging with the gizmo snaps to the vertex too: along Z the selection goes to the corner's Z.
        PressMode("Transform");
        var (from, _) = ZHandle(origin);
        Drag(from, cursor);
        await Frames(1);
        var snapped = WorldBounds(_box).GetCenter();
        Check("translate-vertex-snap", Mathf.Abs(snapped.Z - snapTo.Z) < 0.02f && Mathf.Abs(snapped.X - origin.X) < 0.01f && Mathf.Abs(snapped.Y - origin.Y) < 0.01f, $"{snapped} corner {snapTo}");
        Undo();
        FindButton("Vertex Snapping").ButtonPressed = false;

        // The position fields move the selection.
        var spin = EditorNodes().OfType<SpinBox>().First(b => b.IsVisibleInTree() && b.GetLineEdit().TooltipText.StartsWith("Moves the selection"));
        SelectPositionSpace(0);
        spin.Value += 2;
        Check("position-field", Near(WorldBounds(_box).GetCenter(), origin + Vector3.Right * 2), $"{WorldBounds(_box).GetCenter()}");
        Undo();
        await Task.CompletedTask;
    }
}
