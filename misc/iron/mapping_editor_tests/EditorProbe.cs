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

        // Turning the node about the pivot (and undoing it) moves the node itself but keeps the pivot, which is a point
        // the rotation leaves in place: the second turn still uses it, and so does Set Origin To Pivot.
        for (var turn = 0; turn < 2; turn++)
        {
            Send(new InputEventKey { Keycode = Godot.Key.Right, PhysicalKeycode = Godot.Key.Right, Pressed = true, AltPressed = true });
            await Frames(2);
        }
        Press("Set Origin To Pivot");
        Check("object-rotate-keeps-pivot", Near(_box.GlobalPosition, new Vector3(-0.5f, -1, -1)), $"{_box.GlobalPosition}");
        Undo();
        Undo();
        Undo();
        await Frames(2);
        Press("Set Origin To Pivot");
        Check("object-undo-keeps-pivot", Near(_box.GlobalPosition, new Vector3(-0.5f, -1, -1)), $"{_box.GlobalPosition}");
        Undo();
        Undo();

        // A move of the node (what the editor's transform gizmo does) drops the pivot: it is a world position and would
        // be left behind, so Set Origin To Pivot would move the origin to a point the node has left.
        Press("Next Pivot");
        var stale = _box.GlobalPosition;
        _box.GlobalPosition += new Vector3(0, 0, 3);
        await Frames(2);
        var movedCenter = WorldBounds(_box).GetCenter();
        Press("Set Origin To Pivot");
        Check("object-pivot-resets-on-node-move", Near(_box.GlobalPosition, movedCenter) && !Near(_box.GlobalPosition, new Vector3(-0.5f, -1, -1)), $"{_box.GlobalPosition} center {movedCenter}");
        Undo();
        Undo();
        _box.GlobalPosition = stale;
        await Frames(2);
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
        await TextureLockChecks();
        await SelectionChecks();
        await CopyChecks();
        await MirrorChecks();
        await ExchangeChecks();
        await AnalysisChecks();
        await DecalChecks();
        await ShortcutChecks();
    }

    // ----- Helpers of the checks below -----

    private CheckBox FindCheck(string text) => EditorNodes().OfType<CheckBox>().First(c => c.Text == text && c.IsVisibleInTree());

    private void SetCheck(string text, bool on) => FindCheck(text).ButtonPressed = on;

    private SpinBox[] SpinsWithTip(string tip) => EditorNodes().OfType<SpinBox>().Where(b => b.IsVisibleInTree() && b.GetLineEdit().TooltipText == tip).ToArray();

    private void KeyWith(Key key, bool ctrl = false, bool alt = false, bool shift = false) =>
        Send(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true, CtrlPressed = ctrl, AltPressed = alt, ShiftPressed = shift });

    private void SelectNodes(params Node[] nodes)
    {
        var selection = EditorInterface.Singleton.GetSelection();
        selection.Clear();
        foreach (var node in nodes)
            selection.AddNode(node);
    }

    private void SelectElementsOf(PolygonMeshInstance3D node, int tool, params int[] ids) => _plugin.Call("_set_element_selection", node, tool, ids);

    private static int FaceWithNormal(PolygonMeshInstance3D node, Vector3 normal) =>
        Enumerable.Range(0, node.PolygonMesh.GetFaceCount()).First(f => node.PolygonMesh.GetFaceNormal(f).DistanceTo(normal) < 0.01f);

    private static Vector2[] Uvs(PolygonMeshInstance3D node, int face) => node.PolygonMesh.GetFaceUvs(face).ToArray();

    private static bool SameUvs(Vector2[] a, Vector2[] b) => a.Length == b.Length && a.Zip(b).All(p => p.First.DistanceTo(p.Second) < 1e-3f);

    private IEnumerable<PolygonMeshInstance3D> MappingMeshes() => Descendants(EditorInterface.Singleton.GetEditedSceneRoot()).OfType<PolygonMeshInstance3D>();

    private bool Selected(Node node) => EditorInterface.Singleton.GetSelection().GetSelectedNodes().Contains(node);

    private Aabb FacesBounds(PolygonMeshInstance3D node, params int[] faces)
    {
        var points = faces.SelectMany(f => node.PolygonMesh.GetFaceVertices(f)).Select(v => World(node, v)).ToArray();
        return points.Skip(1).Aggregate(new Aabb(points[0], Vector3.Zero), (box, p) => box.Expand(p));
    }

    // ----- Texture lock options -----

    private async Task TextureLockChecks()
    {
        // The vertex tool has every vertex of the box selected. Sliding the box along Z slides the texture of its +X face.
        var settings = EditorInterface.Singleton.GetEditorSettings();
        var face = FaceWithNormal(_box, Vector3.Right);
        var uvs = Uvs(_box, face);
        var bounds = WorldBounds(_box);
        var (from, dir) = ZHandle(bounds.GetCenter());
        Drag(from, from + dir * 30);
        await Frames(1);
        Check("texture-lock-component", WorldBounds(_box).GetCenter().Z - bounds.GetCenter().Z > 0.05f && SameUvs(uvs, Uvs(_box, face)));
        Undo();
        SetCheck("Lock Component", false);
        Drag(from, from + dir * 30);
        await Frames(1);
        Check("texture-unlock-component", WorldBounds(_box).GetCenter().Z - bounds.GetCenter().Z > 0.05f && !SameUvs(uvs, Uvs(_box, face)));
        Undo();
        SetCheck("Lock Component", true);

        // Moving follows Lock Component alone.
        SetCheck("Texture Lock", false);
        SetCheck("Lock Scale", false);
        Drag(from, from + dir * 30);
        await Frames(1);
        Check("texture-lock-move-ignores-others", SameUvs(uvs, Uvs(_box, face)) && WorldBounds(_box).GetCenter().Z - bounds.GetCenter().Z > 0.05f);
        Undo();

        // Resizing follows Lock Scale: stretching the box along X stretches the texture of its +Y face, or keeps its density.
        PressMode("Resize");
        var top = FaceWithNormal(_box, Vector3.Up);
        uvs = Uvs(_box, top);
        var handle = new Vector3(bounds.End.X, bounds.GetCenter().Y, bounds.GetCenter().Z);
        Drag(Screen(handle), Screen(handle + Vector3.Right * 0.5f));
        await Frames(1);
        Check("texture-unlock-scale", WorldBounds(_box).Size.X > bounds.Size.X + 0.4f && !SameUvs(uvs, Uvs(_box, top)));
        Undo();
        SetCheck("Lock Scale", true);
        Drag(Screen(handle), Screen(handle + Vector3.Right * 0.5f));
        await Frames(1);
        Check("texture-lock-scale", WorldBounds(_box).Size.X > bounds.Size.X + 0.4f && SameUvs(uvs, Uvs(_box, top)));
        Undo();
        PressMode("Transform");

        // The keyboard follows the same options: an arrow nudge moves (Lock Component), Alt+arrow rotates (Texture Lock).
        var every = Enumerable.Range(0, _box.PolygonMesh.GetFaceCount()).ToArray();
        bool Unchanged(Vector2[][] before) => every.All(f => SameUvs(before[f], Uvs(_box, f)));
        var all = every.Select(f => Uvs(_box, f)).ToArray();
        SetCheck("Lock Component", true);
        KeyWith(Godot.Key.Up);
        Check("nudge-lock-component", !Near(WorldBounds(_box).GetCenter(), bounds.GetCenter()) && Unchanged(all));
        Undo();
        SetCheck("Lock Component", false);
        KeyWith(Godot.Key.Up);
        Check("nudge-unlock-component", !Near(WorldBounds(_box).GetCenter(), bounds.GetCenter()) && !Unchanged(all));
        Undo();
        SetCheck("Lock Component", true);
        SetCheck("Texture Lock", true);
        KeyWith(Godot.Key.Right, alt: true);
        Check("rotate-lock-texture", !Near(WorldBounds(_box).Size, bounds.Size) && Unchanged(all), $"{WorldBounds(_box).Size}");
        Undo();
        SetCheck("Texture Lock", false);
        KeyWith(Godot.Key.Right, alt: true);
        Check("rotate-unlock-texture", !Near(WorldBounds(_box).Size, bounds.Size) && !Unchanged(all));
        Undo();
        SetCheck("Texture Lock", true);

        SetCheck("Lock Scale", false);
        Check("texture-lock-saved", !(bool)settings.GetProjectMetadata("mapping", "texture_lock_scale", true));
        SetCheck("Lock Scale", true);
        Check("texture-lock-saved-on", (bool)settings.GetProjectMetadata("mapping", "texture_lock_scale", false));
    }

    // ----- Selection options -----

    private async Task SelectionChecks()
    {
        var root = EditorInterface.Singleton.GetEditedSceneRoot();
        // Bad faces: lifting one corner of a box off the plane of its face makes that face non-planar.
        var bad = MakeBox("Bad", new Vector3(-8, 0, 4), 0.5f);
        var slab = new PolygonMeshInstance3D { Name = "Slab", Position = new Vector3(-8, 0, -4), PolygonMesh = PolygonMesh.CreateBox(new Aabb(new Vector3(-1, -0.5f, -1.5f), new Vector3(2, 1, 3))) };
        var twin = MakeBox("Twin", new Vector3(8, 0, 4), 1f);
        var wedge = new PolygonMeshInstance3D { Name = "Wedge", Position = new Vector3(8, 0, -4), PolygonMesh = PolygonMesh.CreateWedge(new Aabb(new Vector3(-1, -1, -1), new Vector3(2, 2, 2))) };
        foreach (var node in new[] { bad, slab, twin, wedge })
        {
            root.AddChild(node);
            node.Owner = root;
        }
        var corner = bad.PolygonMesh.GetFaceVertices(0)[0];
        bad.PolygonMesh.SetVertexPosition(corner, bad.PolygonMesh.GetVertexPosition(corner) + bad.PolygonMesh.GetFaceNormal(0) * 0.3f);
        await Frames(2);

        PressTool("Face");
        SelectNodes(bad);
        await Frames(2);
        SelectElementsOf(bad, 3, 1);
        await Frames(2);
        Press("Select Bad Faces");
        Press("Delete");
        var left = Enumerable.Range(0, bad.PolygonMesh.GetFaceCount()).ToArray();
        Check("select-bad-faces", left.Length == 5 && left.All(f => bad.PolygonMesh.IsFacePlanar(f, 0.001f)), $"{left.Length} faces left");
        Undo();

        // Select similar in the face tool: the two faces of the slab with the area of the selected one.
        SelectNodes(slab);
        await Frames(2);
        SelectElementsOf(slab, 3, FaceWithNormal(slab, Vector3.Up));
        await Frames(2);
        Press("Select Similar");
        Press("Delete");
        left = Enumerable.Range(0, slab.PolygonMesh.GetFaceCount()).ToArray();
        Check("select-similar-faces", left.Length == 4 && left.All(f => Mathf.Abs(slab.PolygonMesh.GetFaceArea(f) - 6) > 0.1f), $"{left.Length} faces left");
        Undo();

        // The top and bottom of the slab match in area; Similar Normal drops the bottom, Similar Material a bottom with another material.
        SetCheck("Similar Normal", true);
        SelectElementsOf(slab, 3, FaceWithNormal(slab, Vector3.Up));
        await Frames(2);
        Press("Select Similar");
        Press("Delete");
        Check("select-similar-normal", slab.PolygonMesh.GetFaceCount() == 5, $"{slab.PolygonMesh.GetFaceCount()} faces left");
        Undo();
        SetCheck("Similar Normal", false);
        var bottom = FaceWithNormal(slab, Vector3.Down);
        slab.PolygonMesh.SetFaceMaterial(new[] { bottom }, new StandardMaterial3D());
        SetCheck("Similar Material", true);
        SelectElementsOf(slab, 3, FaceWithNormal(slab, Vector3.Up));
        await Frames(2);
        Press("Select Similar");
        Press("Delete");
        Check("select-similar-material", slab.PolygonMesh.GetFaceCount() == 5, $"{slab.PolygonMesh.GetFaceCount()} faces left");
        Undo();
        SetCheck("Similar Material", false);
        slab.PolygonMesh.SetFaceMaterial(new[] { bottom }, null);

        // Select similar in the object tool: every mesh with a box's counts, not the wedge.
        PressTool("Object");
        SelectNodes(_box);
        await Frames(2);
        Press("Select Similar");
        var boxes = new Node[] { _box, _target, bad, slab, twin };
        Check("select-similar-objects", boxes.All(Selected) && !Selected(wedge));
        SelectNodes(_box);
        await Frames(2);
        KeyWith(Godot.Key.O, ctrl: true, alt: true);
        Check("shortcut-select-similar", Selected(twin) && !Selected(wedge));

        // Backface selection: a quad turned away from the camera is picked with the option on, not with it off.
        var forward = -_camera.GlobalTransform.Basis.Z;
        var right = _camera.GlobalTransform.Basis.X;
        var centerPoint = _camera.GlobalPosition + forward * 8;
        var away = new PolygonMeshInstance3D { Name = "Away", GlobalTransform = new Transform3D(new Basis(right, forward, right.Cross(forward)), centerPoint), PolygonMesh = PolygonMesh.CreatePlane(new Aabb(new Vector3(-1, 0, -1), new Vector3(2, 0, 2))) };
        root.AddChild(away);
        away.Owner = root;
        PressTool("Face");
        foreach (var option in new[] { false, true })
        {
            SetCheck("Backface Selection", option);
            SelectNodes(away);
            await Frames(2);
            SelectElementsOf(away, 3);
            var click = Screen(centerPoint);
            Mouse(click, false, true);
            Mouse(click, true);
            Mouse(click, false);
            await Frames(2);
            Press("Delete");
            var faces = away.PolygonMesh.GetFaceCount();
            Check(option ? "backface-selection-on" : "backface-selection-off", faces == (option ? 0 : 1), $"{faces} faces left");
            if (option)
                Undo();
        }
        Check("backface-selection-saved", (bool)EditorInterface.Singleton.GetEditorSettings().GetProjectMetadata("mapping", "backface_selection", false));
        SetCheck("Selection Overlay", false);
        Check("selection-overlay-saved", !(bool)EditorInterface.Singleton.GetEditorSettings().GetProjectMetadata("mapping", "selection_overlay", true));
        SetCheck("Selection Overlay", true);
        away.QueueFree();
        SelectNodes(_box);
        await Frames(2);
    }

    // ----- Face copy and paste -----

    private async Task CopyChecks()
    {
        PressTool("Face");
        SelectNodes(_box);
        await Frames(2);
        var faces = new[] { FaceWithNormal(_box, Vector3.Right), FaceWithNormal(_box, Vector3.Up) };
        SelectElements(3, faces);
        await Frames(2);
        var count = _box.PolygonMesh.GetFaceCount();
        Press("Copy Faces");
        Check("copy-faces", DisplayServer.ClipboardGet().Contains("mesh_faces"), DisplayServer.ClipboardGet());
        Press("Paste Faces");
        Check("paste-faces", _box.PolygonMesh.GetFaceCount() == count + 2, $"{_box.PolygonMesh.GetFaceCount()}");
        Undo();
        Check("paste-undo", _box.PolygonMesh.GetFaceCount() == count);
        Redo();
        Check("paste-redo", _box.PolygonMesh.GetFaceCount() == count + 2);
        Undo();
        SelectElements(3, faces);
        await Frames(2);
        KeyWith(Godot.Key.V, ctrl: true);
        Check("paste-shortcut", _box.PolygonMesh.GetFaceCount() == count + 2);
        Undo();

        // Paste Special: three copies, each 4 up from the one before, the first where the faces were.
        var source = FacesBounds(_box, faces);
        SpinsWithTip("Number of copies Paste Special makes.")[0].Value = 3;
        SpinsWithTip("Added to the position of every copy, in meters.")[1].Value = 4;
        SelectElements(3, faces);
        await Frames(2);
        IEnumerable<PolygonMeshInstance3D> Pasted() => MappingMeshes().Where(n => n.Name.ToString().StartsWith("Pasted Mesh")).OrderBy(n => n.Name.ToString());
        Press("Paste Special");
        var copies = Pasted().ToArray();
        Check("paste-special-copies", copies.Length == 3 && copies.All(c => c.PolygonMesh.GetFaceCount() == 2), $"{copies.Length}");
        Check("paste-special-placement", copies.Length == 3 && Near(WorldBounds(copies[0]).GetCenter(), source.GetCenter()) && Near(WorldBounds(copies[2]).GetCenter(), source.GetCenter() + Vector3.Up * 8), copies.Length == 3 ? $"{WorldBounds(copies[0])} {source}" : "");
        Check("paste-special-selected", copies.All(Selected));
        Undo();
        Check("paste-special-undo", !Pasted().Any());

        // Grouped copies are children of one node; a rotation turns every copy a further 90 degrees about Y.
        SetCheck("Group Copies", true);
        SpinsWithTip("Added to the rotation of every copy, in degrees.")[1].Value = 90;
        SelectNodes(_box);
        SelectElements(3, faces);
        await Frames(2);
        Press("Paste Special");
        var group = EditorInterface.Singleton.GetEditedSceneRoot().GetChildren().OfType<Node3D>().FirstOrDefault(n => n.Name.ToString().StartsWith("Paste Group"));
        copies = group?.GetChildren().OfType<PolygonMeshInstance3D>().ToArray() ?? Array.Empty<PolygonMeshInstance3D>();
        Check("paste-special-group", copies.Length == 3 && Selected(group!), $"{copies.Length}");
        Check("paste-special-rotation", copies.Length == 3 && copies[2].GlobalTransform.Basis.IsEqualApprox(Basis.FromEuler(new Vector3(0, Mathf.Pi, 0))), copies.Length == 3 ? $"{copies[2].GlobalTransform.Basis}" : "");
        Undo();
        Check("paste-special-group-undo", !MappingMeshes().Any(n => n.Name.ToString().StartsWith("Pasted Mesh")));
        SetCheck("Group Copies", false);
        SpinsWithTip("Number of copies Paste Special makes.")[0].Value = 1;
        SpinsWithTip("Added to the position of every copy, in meters.")[1].Value = 0;
        SpinsWithTip("Added to the rotation of every copy, in degrees.")[1].Value = 0;
        SelectNodes(_box);
        await Frames(2);
    }

    // ----- Mirror tool -----

    private void ClickGround(Vector3 point)
    {
        var screen = Screen(point);
        Mouse(screen, false, true);
        Mouse(screen, true);
        Mouse(screen, false);
    }

    private async Task MirrorChecks()
    {
        // The line runs along Z at x = -3: the mirror plane is x = -3, so the box at x = 0.5 reappears at x = -6.5.
        var a = new Vector3(-3, 0, -3);
        var b = new Vector3(-3, 0, 3);
        PressTool("Object");
        SelectNodes(_box);
        await Frames(2);
        var known = MappingMeshes().ToHashSet();
        Press("Mirror Copy...");
        ClickGround(a);
        ClickGround(b);
        Check("mirror-preview-adds-nothing", MappingMeshes().Count() == known.Count);
        Press("Apply");
        var copy = MappingMeshes().First(n => !known.Contains(n));
        var normals = Enumerable.Range(0, _box.PolygonMesh.GetFaceCount()).All(f =>
        {
            var normal = _box.GlobalTransform.Basis * _box.PolygonMesh.GetFaceNormal(f);
            var expected = new Vector3(-normal.X, normal.Y, normal.Z);
            return (copy.GlobalTransform.Basis * copy.PolygonMesh.GetFaceNormal(f)).Normalized().DistanceTo(expected.Normalized()) < 0.01f;
        });
        Check("mirror-copy-position", Near(WorldBounds(copy).GetCenter(), new Vector3(-6.5f, 0, 0)) && Near(WorldBounds(copy).Size, WorldBounds(_box).Size), $"{WorldBounds(copy)}");
        Check("mirror-copy-faces-outward", normals);
        Check("mirror-copy-no-negative-scale", copy.GlobalTransform.Basis.Determinant() > 0);
        Check("mirror-copy-selected", Selected(copy) && !Selected(_box));
        Check("mirror-leaves-original", Near(WorldBounds(_box).GetCenter(), new Vector3(0.5f, 0, 0)));
        Undo();
        Check("mirror-undo", MappingMeshes().Count() == known.Count);
        Redo();
        Check("mirror-redo", MappingMeshes().Count() == known.Count + 1);
        Undo();

        // A plain group of meshes mirrors with its descendants, which the copy owns so the scene saves them.
        var group = new Node3D { Name = "MirrorGroup" };
        var inner = new Node3D { Name = "Inner" };
        var member = MakeBox("Member", new Vector3(2, 0, 0), 0.5f);
        var root = EditorInterface.Singleton.GetEditedSceneRoot();
        root.AddChild(group);
        group.Owner = root;
        group.AddChild(inner);
        inner.Owner = root;
        inner.AddChild(member);
        member.Owner = root;
        SelectNodes(group);
        await Frames(2);
        var groups = root.GetChildren().OfType<Node3D>().Where(n => n.Name.ToString().StartsWith("MirrorGroup")).ToHashSet();
        Press("Mirror Copy...");
        ClickGround(a);
        ClickGround(b);
        Press("Apply");
        var groupCopy = root.GetChildren().OfType<Node3D>().First(n => n.Name.ToString().StartsWith("MirrorGroup") && !groups.Contains(n));
        var descendants = Descendants(groupCopy).ToArray();
        Check("mirror-group-copy", descendants.OfType<PolygonMeshInstance3D>().Count() == 1 && Selected(groupCopy), $"{descendants.Length} descendants");
        Check("mirror-group-owners", descendants.Length == 2 && descendants.All(n => n.Owner == root));
        Undo();
        Redo();
        Check("mirror-group-owners-redo", Descendants(groupCopy).All(n => n.Owner == root));
        Undo();
        group.QueueFree();
        await Frames(2);

        // Escape cancels.
        SelectNodes(_box);
        KeyWith(Godot.Key.F, shift: true);
        ClickGround(a);
        Key(Godot.Key.Escape, true);
        Check("mirror-cancel", MappingMeshes().Count() == known.Count && !EditorNodes().OfType<Button>().Any(x => x.Text == "Apply" && x.IsVisibleInTree()));

        // Selected faces mirror into a new mesh of just those faces.
        PressTool("Face");
        SelectNodes(_box);
        await Frames(2);
        var faces = new[] { FaceWithNormal(_box, Vector3.Right), FaceWithNormal(_box, Vector3.Up) };
        SelectElements(3, faces);
        await Frames(2);
        var source = FacesBounds(_box, faces);
        known = MappingMeshes().ToHashSet();
        KeyWith(Godot.Key.F, shift: true);
        ClickGround(a);
        ClickGround(b);
        Key(Godot.Key.Enter, true);
        var part = MappingMeshes().FirstOrDefault(n => !known.Contains(n));
        var reflected = new Vector3(-6 - source.GetCenter().X, source.GetCenter().Y, source.GetCenter().Z);
        Check("mirror-faces", part != null && part.PolygonMesh.GetFaceCount() == 2 && Near(WorldBounds(part).GetCenter(), reflected), part == null ? "no node" : $"{WorldBounds(part)} expected {reflected}");
        Undo();
        PressTool("Object");
        SelectNodes(_box);
        await Frames(2);
    }

    // ----- Shortcuts -----

    private async Task ShortcutChecks()
    {
        // Quick Bevel (F) bevels the selected edge by the grid step without opening the tool.
        PressTool("Edge");
        SelectNodes(_box);
        await Frames(2);
        SelectElements(2, 0);
        await Frames(2);
        var count = _box.PolygonMesh.GetFaceCount();
        KeyWith(Godot.Key.F);
        Check("quick-bevel", _box.PolygonMesh.GetFaceCount() > count, $"{_box.PolygonMesh.GetFaceCount()} faces from {count}");
        Undo();
        Check("quick-bevel-undo", _box.PolygonMesh.GetFaceCount() == count);

        // V switches the edge cut between point and loop cuts.
        Press("Edge Cut");
        await Frames(2);
        var loop = FindCheck("Loop Cut");
        var start = loop.ButtonPressed;
        KeyWith(Godot.Key.V);
        var toggled = loop.ButtonPressed;
        KeyWith(Godot.Key.V);
        Check("edge-cut-loop-toggle", !start && toggled && !loop.ButtonPressed);
        Key(Godot.Key.Escape, true);

        // Ctrl+I flips the object vertically.
        PressTool("Object");
        SelectNodes(_box);
        await Frames(2);
        var before = Enumerable.Range(0, _box.PolygonMesh.GetFaceCount()).Select(f => _box.PolygonMesh.GetFaceNormal(f)).ToArray();
        KeyWith(Godot.Key.I, ctrl: true);
        var after = Enumerable.Range(0, _box.PolygonMesh.GetFaceCount()).Select(f => _box.PolygonMesh.GetFaceNormal(f)).ToArray();
        Check("shortcut-flip-vertical", before.Zip(after).All(p => p.Second.DistanceTo(new Vector3(p.First.X, -p.First.Y, p.First.Z)) < 0.01f));
        Undo();
    }

    // ----- Export, import, analysis and decals -----

    private async Task ExchangeChecks()
    {
        PressTool("Object");
        SelectNodes(_box);
        await Frames(2);
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "iron-mapping-exchange-" + System.Environment.ProcessId);
        System.IO.Directory.CreateDirectory(directory);
        var glb = System.IO.Path.Combine(directory, "box.glb");
        var obj = System.IO.Path.Combine(directory, "box.obj");
        _plugin.Call("_export_file_selected", glb);
        _plugin.Call("_export_file_selected", obj);
        Check("export-glb", System.IO.File.Exists(glb) && new System.IO.FileInfo(glb).Length > 100);
        Check("export-obj", System.IO.File.Exists(obj) && System.IO.File.ReadAllText(obj).Contains("\nf "));

        foreach (var (path, name) in new[] { (glb, "glb"), (obj, "obj") })
        {
            var known = MappingMeshes().ToHashSet();
            _plugin.Call("_import_file_selected", path);
            await Frames(2);
            var added = MappingMeshes().Where(n => !known.Contains(n)).ToArray();
            Check($"import-{name}", added.Length == 1 && added[0].PolygonMesh.GetVertexCount() == 8 && added[0].PolygonMesh.GetFaceCount() == 6, $"{added.Length}");
            if (added.Length != 1)
                continue;
            Check($"import-{name}-size", added[0].PolygonMesh.GetAabb().Size.DistanceTo(_box.PolygonMesh.GetAabb().Size) < 0.01f && Near(WorldBounds(added[0]).GetCenter(), WorldBounds(_box).GetCenter()), $"{WorldBounds(added[0])}");
            Check($"import-{name}-owned", added[0].Owner == EditorInterface.Singleton.GetEditedSceneRoot() && Selected(added[0]));
            EditorInterface.Singleton.GetEditorUndoRedo().GetHistoryUndoRedo(EditorInterface.Singleton.GetEditorUndoRedo().GetObjectHistoryId(EditorInterface.Singleton.GetEditedSceneRoot())).Undo();
            Check($"import-{name}-undo", !MappingMeshes().Any(n => !known.Contains(n)));
        }
        System.IO.Directory.Delete(directory, true);
        SelectNodes(_box);
    }

    private Label ReportLabel() => EditorNodes().OfType<Label>().First(l => l.IsVisibleInTree() && l.Text.Length > 0 && char.IsDigit(l.Text[0]) && l.AutowrapMode != TextServer.AutowrapMode.Off);

    private async Task AnalysisChecks()
    {
        var root = EditorInterface.Singleton.GetEditedSceneRoot();
        // A floor with a crate standing on it, away from the other test meshes.
        var floor = new PolygonMeshInstance3D { Name = "AnalysisFloor", Position = new Vector3(200, 0, 0), PolygonMesh = PolygonMesh.CreateBox(new Aabb(new Vector3(-5, -1, -5), new Vector3(10, 1, 10))) };
        var crate = new PolygonMeshInstance3D { Name = "AnalysisCrate", Position = new Vector3(200, 0, 0), PolygonMesh = PolygonMesh.CreateBox(new Aabb(Vector3.Zero, Vector3.One)) };
        foreach (var node in new[] { floor, crate })
        {
            root.AddChild(node);
            node.Owner = root;
        }
        PressTool("Object");
        await Frames(2);
        Press("Analyze Map");
        var report = ReportLabel().Text;
        Check("analysis-report", report.Contains("AnalysisFloor") && report.Contains("(default)") && report.Contains("faces"), report);

        Press("Find Hidden Faces");
        var found = ReportLabel().Text;
        Check("hidden-faces-report", found.Contains("AnalysisCrate: 1 faces") && !found.Contains("AnalysisFloor"), found);
        Check("hidden-faces-report-changes-nothing", crate.PolygonMesh.FindNodrawFaces().Length == 0);

        Press("Nodraw Hidden Faces");
        var nodraw = crate.PolygonMesh.FindNodrawFaces();
        Check("hidden-faces-nodraw", nodraw.Length == 1 && crate.PolygonMesh.GetFaceNormal(nodraw[0]).DistanceTo(Vector3.Down) < 0.01f);
        Check("hidden-faces-nodraw-floor-untouched", floor.PolygonMesh.FindNodrawFaces().Length == 0);
        Undo2(crate);
        Check("hidden-faces-nodraw-undo", crate.PolygonMesh.FindNodrawFaces().Length == 0);
        // A collision-only floor does not hide anything.
        floor.HideInGame = true;
        Press("Find Hidden Faces");
        var ignored = ReportLabel().Text;
        Check("hidden-faces-ignore-hide-in-game", ignored.StartsWith("0 hidden faces"), ignored);
        floor.QueueFree();
        crate.QueueFree();
        SelectNodes(_box);
        await Frames(2);
    }

    private void Undo2(Node node) => EditorInterface.Singleton.GetEditorUndoRedo().GetHistoryUndoRedo(EditorInterface.Singleton.GetEditorUndoRedo().GetObjectHistoryId(node)).Undo();

    private async Task DecalChecks()
    {
        var root = EditorInterface.Singleton.GetEditedSceneRoot();
        PressTool("Texture");
        SelectNodes(_box);
        await Frames(2);
        SetCheck("Place Decal on Click", true);
        var top = _box.GlobalTransform * (_box.PolygonMesh.GetFaceCenter(FaceWithNormal(_box, Vector3.Up)));
        var known = Descendants(root).OfType<Decal>().ToHashSet();
        var click = Screen(top);
        Mouse(click, false, true);
        Mouse(click, true);
        Mouse(click, false);
        await Frames(2);
        var added = Descendants(root).OfType<Decal>().Where(d => !known.Contains(d)).ToArray();
        Check("decal-placed", added.Length == 1, $"{added.Length}");
        if (added.Length == 1)
        {
            var decal = added[0];
            Check("decal-on-face", Mathf.Abs(decal.GlobalPosition.Y - top.Y) < 0.02f && decal.GlobalTransform.Basis.Y.DistanceTo(Vector3.Up) < 0.01f, $"{decal.GlobalTransform}");
            Check("decal-size", decal.Size.IsEqualApprox(new Vector3(1, 0.25f, 1)), $"{decal.Size}");
            Check("decal-owned", decal.Owner == root && Selected(decal));
            Undo2(root);
            Check("decal-undo", !Descendants(root).OfType<Decal>().Any(d => !known.Contains(d)));
        }
        // With Place Decal off a click selects as before and adds nothing.
        SetCheck("Place Decal on Click", false);
        Mouse(click, false, true);
        Mouse(click, true);
        Mouse(click, false);
        await Frames(2);
        Check("decal-off-adds-nothing", !Descendants(root).OfType<Decal>().Any(d => !known.Contains(d)));
        PressTool("Object");
        SelectNodes(_box);
        await Frames(2);
    }
}
