using Godot;
using Iron.Mounting;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;

public partial class HotMain : Node
{
    private const string MountPath = "mount://hot/hello.txt";

    private string _dir = "";
    private int _cycles = 1;
    private string _lastTitle = "";
    // Kept in the AppDomain so it survives the swap: the migration cannot carry a WeakReference.
    private static WeakReference? _lastMount { get => AppDomain.CurrentDomain.GetData("lm") as WeakReference; set => AppDomain.CurrentDomain.SetData("lm", value); }
    // Kept in the AppDomain so it survives the swap: the migration cannot carry a WeakReference.
    private static WeakReference? _lastAssembly { get => AppDomain.CurrentDomain.GetData("la") as WeakReference; set => AppDomain.CurrentDomain.SetData("la", value); }
    // Kept in the AppDomain so it survives the swap: the migration cannot carry a WeakReference.
    private static WeakReference? _lastContext { get => AppDomain.CurrentDomain.GetData("lc") as WeakReference; set => AppDomain.CurrentDomain.SetData("lc", value); }
    private ulong _lastTextId;
    private ulong _lastSceneId;
    // Kept in the AppDomain so it survives the swap: the migration cannot carry a WeakReference.
    private static WeakReference? _unloading { get => AppDomain.CurrentDomain.GetData("ul") as WeakReference; set => AppDomain.CurrentDomain.SetData("ul", value); }
    private string _unloadingLabel = "";
    private long _unloadStart;
    private int _steps;
    private bool _stepsDone;
    private bool _failed;

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    public override void _Ready()
    {
        _dir = System.Environment.GetEnvironmentVariable("IRON_MNT_HR_DIR") ?? "";
        _cycles = int.Parse(System.Environment.GetEnvironmentVariable("IRON_MNT_HR_CYCLES") ?? "1");

        // The player's settings: the install path. (The project setting mounts/enabled enables the mount.)
        Mounts.SetPath("hot", _dir);
        Remember(Mounts.Get("hot")!);
        _lastTitle = Mounts.Get("hot")!.Title;
        var hello = ResourceLoader.Load(MountPath);
        _lastTextId = hello?.GetInstanceId() ?? 0;
        _lastSceneId = (ResourceLoader.Load("mount://hot/level.scene") as PackedScene)?.GetInstanceId() ?? 0;
        Print($"MNT_HR_READY {System.Environment.ProcessId} text=\"{hello?.GetMeta("text", "<none>")}\" title=\"{_lastTitle}\" installed={Mounts.Get("hot")!.IsInstalled}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Remember(BaseGameMount mount)
    {
        _lastMount = new WeakReference(mount);
        _lastAssembly = new WeakReference(mount.GetType().Assembly);
        _lastContext = new WeakReference(AssemblyLoadContext.GetLoadContext(mount.GetType().Assembly), trackResurrection: true);
    }

    public override void _Process(double delta)
    {
        if (_failed)
            return;

        if (_unloading is not null)
        {
            // A reload swaps the game assembly: its old load context must become collectable. Nothing of the mount host may keep it.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            if (!_unloading.IsAlive)
            {
                Print($"MNT_HR_UNLOADED {_unloadingLabel} ms={(long)Stopwatch.GetElapsedTime(_unloadStart).TotalMilliseconds}");
                _unloading = null;
            }
            else if (Stopwatch.GetElapsedTime(_unloadStart) > TimeSpan.FromSeconds(40))
            {
                Print($"MNT_HR_FAIL old load context of {_unloadingLabel} is still alive after {Stopwatch.GetElapsedTime(_unloadStart).TotalSeconds:0}s");
                _failed = true;
                GetTree().Quit(1);
            }
            return;
        }

        if (_stepsDone)
        {
            Print("MNT_HR_PASS");
            GetTree().Quit(0);
            _failed = true;
            return;
        }

        var mount = Mounts.Get("hot");
        if (mount is null || mount.Title == _lastTitle)
            return;
        Step(mount);
    }

    private void Step(BaseGameMount mount)
    {
        _steps++;
        var replaced = !ReferenceEquals(_lastMount?.Target, mount);
        var newAssembly = !ReferenceEquals(_lastAssembly?.Target, mount.GetType().Assembly);
        var previousContext = _lastContext;
        var previousTitle = _lastTitle;
        _lastTitle = mount.Title;

        // A delta changes the code of the mount that already exists; its resources are what they were until it is refreshed.
        if (!replaced)
            Mounts.Refresh("hot");

        var oldText = _lastTextId != 0 ? GodotObject.InstanceFromId(_lastTextId) as Resource : null;
        var oldScene = _lastSceneId != 0 ? GodotObject.InstanceFromId(_lastSceneId) as Resource : null;
        var evicted = (oldText is null || oldText.ResourcePath == "") && (oldScene is null || oldScene.ResourcePath == "");

        var text = ResourceLoader.Load(MountPath);
        var scene = ResourceLoader.Load("mount://hot/level.scene") as PackedScene;
        var sceneRoot = scene?.Instantiate();
        var settingsPath = Mounts.Get("hot")!.Config.Path == _dir;
        var file = ProjectSettings.GlobalizePath(Mounts.SettingsFilePath);
        var fileHasPath = false;
        if (System.IO.File.Exists(file))
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(file));
            fileHasPath = doc.RootElement.GetProperty("mounts").GetProperty("hot").GetProperty("path").GetString() == _dir;
        }

        Print($"MNT_HR_STEP step={_steps} title=\"{mount.Title}\" replaced={replaced} newAssembly={newAssembly} installed={mount.IsInstalled} enabled={Mounts.IsEnabled("hot")} " +
              $"state={mount.State} settingsPath={settingsPath} fileHasPath={fileHasPath} text=\"{text?.GetMeta("text", "<none>")}\" scene={sceneRoot?.Name} evictedOld={evicted} " +
              $"sameTextInstance={(text is not null && text.GetInstanceId() == _lastTextId)}");
        sceneRoot?.Free();

        _lastTextId = text?.GetInstanceId() ?? 0;
        _lastSceneId = scene?.GetInstanceId() ?? 0;
        Remember(mount);
        if (newAssembly)
        {
            _unloading = previousContext;
            _unloadingLabel = previousTitle;
            _unloadStart = Stopwatch.GetTimestamp();
        }
        _stepsDone = _steps >= _cycles;
    }
}
