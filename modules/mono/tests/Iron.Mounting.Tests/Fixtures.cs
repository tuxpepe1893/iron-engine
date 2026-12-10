using Iron.Mounting;

namespace Iron.Mounting.Tests;

/// <summary>Loads a file of a <see cref="MountFileSystem"/>. Counts its loads and records its shutdown.</summary>
internal class FileLoader(MountFileSystem fs, string relative) : MountResourceLoader
{
    public int LoadCalls;
    public bool WasShutdown;
    public object? Result;

    protected override object? Load()
    {
        Interlocked.Increment(ref LoadCalls);
        Thread.Sleep(5);
        return Result ?? (Type == ResourceType.Text ? fs.ReadAllText(relative) : fs.ReadAllBytes(relative));
    }

    protected override void Shutdown() => WasShutdown = true;
}

/// <summary>A loader that offers clips derived from it, the way a model offers its animations.</summary>
internal sealed class ModelLoader : FileLoader
{
    private readonly MountFileSystem _fs;
    private readonly string _relative;

    public ModelLoader(MountFileSystem fs, string relative) : base(fs, relative)
    {
        _fs = fs;
        _relative = relative;
    }


    public int ResolveCalls;
    public static readonly string[] Clips = ["idle.anim", "walk.anim"];

    protected override MountResourceLoader? ResolveChild(string name, out ResourceType type)
    {
        Interlocked.Increment(ref ResolveCalls);
        type = ResourceType.AnimationClip;
        return Clips.Contains(name) ? new FileLoader(_fs, _relative) { Result = "clip " + name } : null;
    }
}

/// <summary>A mount over a directory, found through its mounts.json path or the install locator. Indexes every file.</summary>
internal abstract class DirectoryMount : BaseGameMount
{
    public int InitializeCalls;
    public int MountCalls;
    public int ShutdownCalls;
    public MountFileSystem? Fs;

    protected virtual long? AppId => null;

    protected override void Initialize(InitializeContext context)
    {
        Interlocked.Increment(ref InitializeCalls);
        Fs = AppId is long id ? context.GetFileSystem(id) : context.GetFileSystem();
        IsInstalled = Fs is not null;
    }

    protected override Task Mount(MountContext context)
    {
        Interlocked.Increment(ref MountCalls);
        Index(context);
        IsMounted = true;
        return Task.CompletedTask;
    }

    protected void Index(MountContext context)
    {
        foreach (var file in Fs!.FindFile("", "*", recursive: true).OrderBy(f => f, StringComparer.Ordinal))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var type = ext switch { ".png" => ResourceType.Texture, ".ogg" or ".wav" => ResourceType.Sound, ".txt" => ResourceType.Text, ".model" => ResourceType.Model, _ => ResourceType.Binary };
            context.Add(type, file, type == ResourceType.Model ? new ModelLoader(Fs, file) : new FileLoader(Fs, file));
        }
    }

    protected override void Shutdown() => Interlocked.Increment(ref ShutdownCalls);
}

internal sealed class FakeMount : DirectoryMount
{
    public override string Ident => "fake";
    public override string Title => "Fake Game";
}

internal sealed class AppMount : DirectoryMount
{
    public const long Id = 1234567;
    public override string Ident => "app";
    public override string Title => "App Game";
    public override long? SteamAppId => Id;
    protected override long? AppId => Id;
}

/// <summary>Blocks in <see cref="Initialize"/> from the second call on while <see cref="Gate"/> is set (a refresh stopped halfway).</summary>
internal sealed class GatedMount : DirectoryMount
{
    public static volatile ManualResetEventSlim? Gate;
    public static readonly ManualResetEventSlim Entered = new(false);

    public override string Ident => "gated";
    public override string Title => "Gated Game";

    protected override void Initialize(InitializeContext context)
    {
        base.Initialize(context);
        if (Gate is { } gate)
        {
            Entered.Set();
            gate.Wait();
        }
    }
}

/// <summary>Indexes with awaited child work that looks up other resources of the mount from other threads.</summary>
internal sealed class SlowMount : DirectoryMount
{
    public static int Running;
    public static int MaxRunning;

    public override string Ident => "slow";
    public override string Title => "Slow Game";

    protected override async Task Mount(MountContext context)
    {
        Interlocked.Increment(ref MountCalls);
        var now = Interlocked.Increment(ref Running);
        int max;
        while (now > (max = Volatile.Read(ref MaxRunning)) && Interlocked.CompareExchange(ref MaxRunning, now, max) != max) { }
        try
        {
            var files = Fs!.FindFile("", "*", recursive: true).ToArray();
            await Task.WhenAll(files.Select(async file =>
            {
                await Task.Delay(20).ConfigureAwait(false);
                context.Add(ResourceType.Binary, file, new FileLoader(Fs, file));
                // Child work looks up what is already registered without waiting for indexing to finish.
                T.Check(GetByPath(file) is not null, "a resource registered while indexing is visible to child work");
            })).ConfigureAwait(false);
            IsMounted = true;
        }
        finally
        {
            Interlocked.Decrement(ref Running);
        }
    }
}

/// <summary>Registers a resource and then throws, unless told to work.</summary>
internal sealed class ThrowingMount : DirectoryMount
{
    public bool Work;
    public FileLoader? Half;
    public override string Ident => "throwing";
    public override string Title => "Throwing Game";

    protected override Task Mount(MountContext context)
    {
        Interlocked.Increment(ref MountCalls);
        if (Work)
        {
            Index(context);
            IsMounted = true;
            return Task.CompletedTask;
        }

        context.Add(ResourceType.Binary, "half.bin", Half = new FileLoader(Fs!, "half.bin"));
        throw new InvalidOperationException("the game files are corrupt");
    }
}

/// <summary>Finishes without reporting success.</summary>
internal sealed class SilentMount : DirectoryMount
{
    public override string Ident => "silent";
    public override string Title => "Silent Game";

    protected override Task Mount(MountContext context)
    {
        Interlocked.Increment(ref MountCalls);
        Index(context);
        return Task.CompletedTask;
    }
}

/// <summary>Never installed: it finds no directory.</summary>
internal sealed class MissingMount : DirectoryMount
{
    public override string Ident => "missing";
    public override string Title => "Missing Game";
}

/// <summary>Takes its ident from <see cref="NextIdent"/>, so a test can create many.</summary>
internal sealed class NumberedMount : DirectoryMount
{
    public static string NextIdent = "numbered";
    private readonly string _ident = NextIdent;
    public override string Ident => _ident;
    public override string Title => "Numbered " + _ident;
}

/// <summary>Declares the ident of <see cref="FakeMount"/> when <see cref="IdentToUse"/> says so.</summary>
internal sealed class DuplicateMount : DirectoryMount
{
    public static string IdentToUse = "duplicate-unused";
    private readonly string _ident = IdentToUse;
    public override string Ident => _ident;
    public override string Title => "Duplicate";
}

/// <summary>Not a mount anyone can create: discovery must skip it.</summary>
internal abstract class AbstractMount : DirectoryMount
{
    public override string Ident => "abstract";
    public override string Title => "Abstract";
}

/// <summary>Has no parameterless constructor: discovery must skip it.</summary>
internal sealed class NoDefaultConstructorMount(string ident) : DirectoryMount
{
    public override string Ident => ident;
    public override string Title => "No default constructor";
}

/// <summary>Its Ident is empty: registration must reject it.</summary>
internal sealed class EmptyIdentMount : DirectoryMount
{
    public static bool Enabled;
    public override string Ident => Enabled ? "" : "empty-ident-disabled";
    public override string Title => "Empty";
}

/// <summary>Keeps its context to use it after Mount returned.</summary>
internal sealed class LeakyMount : DirectoryMount
{
    public MountContext? Leaked;
    public override string Ident => "leaky";
    public override string Title => "Leaky";

    protected override Task Mount(MountContext context)
    {
        Leaked = context;
        context.Add(ResourceType.Text, "readme.txt", new FileLoader(Fs!, "readme.txt"));
        IsMounted = true;
        return Task.CompletedTask;
    }
}

internal sealed class FlakyLoader : MountResourceLoader
{
    public static volatile bool Fail = true;
    protected override object? Load() => Fail ? throw new IOException("disk gone") : "ok";
}

/// <summary>Installed without a directory, with one resource whose loader throws.</summary>
internal sealed class FlakyMount : BaseGameMount
{
    public override string Ident => "flaky";
    public override string Title => "Flaky";
    protected override void Initialize(InitializeContext context) => IsInstalled = true;

    protected override Task Mount(MountContext context)
    {
        context.Add(ResourceType.Binary, "flaky.bin", new FlakyLoader());
        IsMounted = true;
        return Task.CompletedTask;
    }
}

internal sealed class FixedLocator(Dictionary<long, string> installs) : IInstallLocator
{
    public string? FindInstallPath(InstallStore store, string appId) => store == InstallStore.Steam && long.TryParse(appId, out var id) ? installs.GetValueOrDefault(id) : null;
}

internal sealed class RecordingListener : IMountEvents
{
    public readonly List<string> Events = new();

    public void OnMountEnabled(BaseGameMount source)
    {
        lock (Events) Events.Add("enabled:" + source.Ident);
    }

    public void OnMountDisabled(BaseGameMount source)
    {
        lock (Events) Events.Add("disabled:" + source.Ident);
    }
}

internal static class Fixture
{
    /// <summary>A directory with files in nested folders, plus a host with <paramref name="types"/> registered and pointed at it.</summary>
    public static MountHost HostFor(T.TempDir dir, params Type[] types)
    {
        var host = new MountHost();
        foreach (var type in types)
        {
            var ident = ((BaseGameMount)Activator.CreateInstance(type)!).Ident;
            host.GetSettings(ident).Path = dir.Path;
            host.Register(type);
        }
        return host;
    }

    public static void Populate(T.TempDir dir)
    {
        dir.File("readme.txt", "hello");
        dir.File("data/config.bin", "bytes");
        dir.File("textures/ui/logo.png", "png");
        dir.File("textures/wall.png", "png");
        dir.File("sounds/music/theme.ogg", "ogg");
        dir.File("models/hero.model", "model");
    }
}
