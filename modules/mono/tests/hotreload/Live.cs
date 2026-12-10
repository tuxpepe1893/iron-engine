using Godot;
using System;
using System.Collections.Generic;
using Iron.HotReload;

public partial class Live : Node3D, IHotloadManaged
{
    // A host-owned log: statics of the game assembly are copied before the callbacks of the swap have run.
    private static List<string> Events
    {
        get
        {
            if (AppContext.GetData("live.events") is not List<string> events) AppContext.SetData("live.events", events = new List<string>());
            return events;
        }
    }

    [BeforeReload]
    private static void BeforeReload() => Events.Add("before");

    private int _restoredTicks;

    void IHotloadManaged.Destroyed(Dictionary<string, object?> state)
    {
        Events.Add("destroyed");
        state["ticks"] = _ticks;
    }

    void IHotloadManaged.Created(Dictionary<string, object?> state)
    {
        Events.Add("created");
        _restoredTicks = (int)state["ticks"]!;
    }

    public sealed class Payload
    {
        public int Value = 73;
        public Payload? Alias;
    }

    public static Payload? Shared;
    private Payload _payload = new();
    private List<Payload> _items = new();
    private Dictionary<string, Payload> _map = new(StringComparer.OrdinalIgnoreCase);
    private int _readyCalls;
    private ulong _originalId;
    private int _originalPid;
    private int _ticks;
    private int _lastVersion = 1;
    private int _signals;
    private Callable _callable;
    private Godot.Collections.Array<Live> _nativeItems = new();
    private Godot.Collections.Dictionary<string, Live> _nativeMap = new();
    private Variant _variant;
    private Godot.Timer? _timer;
    private RigidBody3D? _body;
    private ulong _bodyId;
    private readonly int _privateReadonly = 31;

    private int Version() => 1;
    private int AddedValue() => 0;
    private int ExpectedAdded() => 0;

    public override void _Ready()
    {
        _readyCalls++;
        _originalId = GetInstanceId();
        _originalPid = System.Environment.ProcessId;
        Position = new Vector3(4, 5, 6);
        _payload.Alias = _payload;
        Shared = _payload;
        _items.Add(_payload);
        _map.Add("Player", _payload);
        _callable = Callable.From(OnTimer);
        _nativeItems.Add(this);
        _nativeMap.Add("self", this);
        _variant = Variant.From(this);
        _ = _variant.Obj;
        _timer = new Godot.Timer { WaitTime = 0.05, Autostart = true };
        _timer.Timeout += OnTimer;
        AddChild(_timer);
        _body = new RigidBody3D { GravityScale = 0, LinearDampMode = RigidBody3D.DampMode.Replace, LinearDamp = 0 };
        _body.AddChild(new CollisionShape3D { Shape = new SphereShape3D { Radius = 0.5f } });
        AddChild(_body);
        _body.LinearVelocity = new Vector3(1, 0, 0);
        _bodyId = _body.GetInstanceId();
        GD.Print($"IRON_HOT_RELOAD_LIVE_READY: {_originalPid} {_originalId}");
    }

    private void OnTimer() => _signals++;

    public override void _Process(double delta)
    {
        if (Engine.IsEditorHint()) _timer?.EmitSignal(Godot.Timer.SignalName.Timeout);
        _ticks++;
        if (Version() == _lastVersion) return;
        bool valid = _originalPid == System.Environment.ProcessId && _originalId == GetInstanceId() &&
            _body!.GetInstanceId() == _bodyId && (Engine.IsEditorHint() ||
                (_body.LinearVelocity.IsEqualApprox(new Vector3(1, 0, 0)) && _body.Position.X > 0)) &&
            AddedValue() == ExpectedAdded() && _readyCalls == 1 && _ticks > 5 && _signals > 1 && _privateReadonly == 31 &&
            Position == new Vector3(4, 5, 6) && _payload.Value == 73 &&
            ReferenceEquals(_payload, _payload.Alias) && ReferenceEquals(_payload, Shared) &&
            ReferenceEquals(_nativeItems[0], this) && ReferenceEquals(_nativeMap["self"], this) && ReferenceEquals(_variant.Obj, this) &&
            ReferenceEquals(_items[0], _payload) && ReferenceEquals(_map["PLAYER"], _payload);
        // Every swap runs the game's pre-swap hook, then Destroyed on the old node, then Created on its replacement (a delta swaps nothing).
        var events = string.Join(",", Events);
        valid &= (events.Length == 0 || (_restoredTicks > 0 && System.Text.RegularExpressions.Regex.IsMatch(events, "^(before,destroyed,created,?)+$"))) &&
            (ExpectedAdded() == 0 || events.Length > 0);
        if (!valid) GD.Print($"Reload events: {events}, restoredTicks={_restoredTicks}");
        var signals = _signals;
        _callable.Call();
        valid &= _signals == signals + 1;
        _timer!.Timeout -= OnTimer;
        _timer.EmitSignal(Godot.Timer.SignalName.Timeout);
        valid &= _signals == signals + 1;
        if (!valid) GD.Print($"Reload state: ready={_readyCalls}, ticks={_ticks}, signals={_signals}, readonly={_privateReadonly}, position={Position}, added={AddedValue()}, id={GetInstanceId()}/{_originalId}, nativeArray={ReferenceEquals(_nativeItems[0], this)}, nativeMap={ReferenceEquals(_nativeMap["self"], this)}, variant={ReferenceEquals(_variant.Obj, this)}");
        _lastVersion = Version();
        var cycles = int.Parse(System.Environment.GetEnvironmentVariable("IRON_HOT_RELOAD_TEST_CYCLES") ?? "1");
        if (valid && _lastVersion <= cycles)
        {
            _timer.Timeout += OnTimer;
            GD.Print($"IRON_HOT_RELOAD_LIVE_STEP: {_lastVersion}");
            return;
        }
        GD.Print(valid ? "IRON_HOT_RELOAD_LIVE_PASS" : "IRON_HOT_RELOAD_LIVE_FAIL");
        GetTree().Quit(valid ? 0 : 1);
    }
}
