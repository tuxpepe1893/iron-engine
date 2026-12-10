using Iron.HotReload;

namespace Fixture;

#if INITIALIZER
// Gives <Module> a .cctor, which hot reload cannot stage.
public static class Initializer
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    public static void Initialize() => Environment.SetEnvironmentVariable("IRON_FIXTURE_INITIALIZER_RAN", "1");
}
#endif

public class State
{
    public State? Next;
    public State? Alias;
    public List<State> Items = new();
    public Dictionary<string, State> Map = new(StringComparer.OrdinalIgnoreCase);
    public State[] Array = System.Array.Empty<State>();
    public object? Extra;
    public Func<int>? Callback;
    private readonly int _privateValue = 42;
#if AFTER
    public int Added = 99;
    [ReloadFormerName("Count")]
    public int Renamed;
#elif BROKEN
    public string? Count;
#else
    public int Count;
#endif
    public Func<int> Lambda() { int offset = 3; return () => Behavior() + offset; }
    public Func<int> ChangedLambda()
    {
#if AFTER
        return () => 10;
#else
        return () => 9;
#endif
    }
    public Func<int> StaticLambda() { return () => 7; }
    public void RegisterGenericState() => GenericState<int>.Current = this;
    public int PrivateValue => _privateValue;
    public int AsyncResult;
    public async ReloadTask DoWork()
    {
        await ReloadTask.Delay(TimeSpan.FromMilliseconds(500));
        AsyncResult = Behavior();
    }
    public int Behavior()
    {
#if AFTER
        return 2;
#else
        return 1;
#endif
    }
}

public class StaticState
{
    public static State? Current;
    public static int Counter = 19;
}

public class GenericState<T>
{
    public static State? Current;
}

// Game-side reload hooks. The log is a host-owned list, so nothing here keeps a generation alive.
public static class Hooks
{
    [BeforeReload]
    private static void Before() => Log("before");

    [ReloadFailed]
    private static void Failed() => Log("failed");

    public static void Log(string entry) => (AppContext.GetData("iron.hooks") as List<string>)?.Add(entry);
}
