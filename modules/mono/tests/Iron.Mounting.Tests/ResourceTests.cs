using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class ResourceTests
{
    private static (T.TempDir Dir, MountHost Host, FakeMount Mount) Mounted()
    {
        var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        host.Mount("fake");
        return (dir, host, (FakeMount)host.Get("fake")!);
    }

    [MountTest]
    public static void ResourcesAreIndexedWithMountPathsAndTypes()
    {
        var (dir, _, mount) = Mounted();
        using (dir)
        {
            T.SequenceEq(
                ["data/config.bin", "models/hero.model", "readme.txt", "sounds/music/theme.ogg", "textures/ui/logo.png", "textures/wall.png"],
                mount.Resources.Select(r => r.RelativePath).OrderBy(p => p, StringComparer.Ordinal), "indexed paths");

            var logo = mount.GetByPath("textures/ui/logo.png")!;
            T.Eq("mount://fake/textures/ui/logo.png", logo.Path, "full path");
            T.Eq(ResourceType.Texture, logo.Type, "type");
            T.Eq("logo", logo.Name, "name without extension");
            T.SequenceEq(["textures/ui/logo.png", "textures/wall.png"], mount.GetAll(ResourceType.Texture).Select(r => r.RelativePath).OrderBy(p => p, StringComparer.Ordinal), "textures");
            T.SequenceEq(["readme.txt"], mount.GetAll(ResourceType.Text).Select(r => r.RelativePath), "text");
            T.Eq(0, mount.GetAll(ResourceType.Material).Count, "no materials");
        }
    }

    [MountTest]
    public static void LookupIgnoresCaseAndAcceptsFullPaths()
    {
        var (dir, _, mount) = Mounted();
        using (dir)
        {
            var wall = mount.GetByPath("textures/wall.png")!;
            T.Check(ReferenceEquals(wall, mount.GetByPath("TEXTURES/Wall.PNG")), "case");
            T.Check(ReferenceEquals(wall, mount.GetByPath("mount://fake/textures/wall.png")), "own full path");
            T.Check(ReferenceEquals(wall, mount.GetByPath("MOUNT://FAKE/textures/wall.png")), "own full path in other case");
            T.Check(mount.GetByPath("mount://other/textures/wall.png") is null, "another mount's path");
            T.Check(mount.GetByPath("textures/missing.png") is null, "missing");
            T.Check(mount.GetByPath("") is null && mount.GetByPath(null!) is null, "empty");
            T.Check(mount.GetByPath(new string('a', 2000)) is null, "over-long paths are never looked up");
            T.Check(mount.Exists("readme.txt") && !mount.Exists("readme.md"), "Exists");
        }
    }

    [MountTest]
    public static void FoldersFormATreeOfTheResources()
    {
        var (dir, _, mount) = Mounted();
        using (dir)
        {
            var root = mount.RootFolder!;
            T.Check(root.IsRoot && root.Depth == 0 && root.Parent is null && root.Name == "" && root.Path == "", "root");
            T.SequenceEq(["data", "models", "sounds", "textures"], root.Folders.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal), "top folders");
            T.SequenceEq(["readme.txt"], root.Files.Select(f => f.RelativePath), "root files");

            var textures = root.Folders.Single(f => f.Name == "textures");
            T.Eq("textures", textures.Path, "folder path");
            T.SequenceEq(["textures/wall.png"], textures.Files.Select(f => f.RelativePath), "textures files");
            var ui = textures.Folders.Single();
            T.Eq("textures/ui", ui.Path, "nested folder path");
            T.Eq(2, ui.Depth, "depth");
            T.Check(ReferenceEquals(ui.Parent, textures), "parent");
            T.Check(ReferenceEquals(ui, mount.GetByPath("textures/ui/logo.png")!.Folder), "a loader knows its folder");
            T.Check(ReferenceEquals(root, mount.GetByPath("readme.txt")!.Folder), "a root loader's folder is the root");

            T.Eq(6, root.GetAllFilesRecursive().Count(), "all files");
            T.Check(root.ContainsType(ResourceType.Sound) && textures.ContainsType(ResourceType.Texture) && !textures.ContainsType(ResourceType.Sound), "ContainsType");
            T.Check(root.Folders.Single(f => f.Name == "sounds").Folders.Single().ContainsType(ResourceType.Sound), "nested sound");
        }
    }

    [MountTest]
    public static void FolderNamesMergeIgnoringCase()
    {
        using var dir = new T.TempDir();
        var host = new MountHost();
        host.GetSettings("fake").Path = dir.Path;
        host.Register(typeof(CaseMount));
        host.Mount("case");
        var root = host.Get("case")!.RootFolder!;
        T.Eq(1, root.Folders.Count, "Textures and textures are one folder");
        T.Eq(2, root.Folders[0].Files.Count, "with both files");
    }

    private sealed class CaseMount : BaseGameMount
    {
        public override string Ident => "case";
        public override string Title => "Case";
        protected override void Initialize(InitializeContext context) => IsInstalled = true;

        protected override Task Mount(MountContext context)
        {
            context.Add(ResourceType.Binary, "Textures/a.bin", new FlakyLoader());
            context.Add(ResourceType.Binary, "textures\\b.bin", new FlakyLoader());
            IsMounted = true;
            return Task.CompletedTask;
        }
    }

    [MountTest]
    public static void BackslashesAreNormalizedWhenRegistering()
    {
        using var dir = new T.TempDir();
        var host = new MountHost();
        host.Register(typeof(CaseMount));
        host.Mount("case");
        var mount = host.Get("case")!;
        T.Eq("mount://case/textures/b.bin", mount.GetByPath("textures/b.bin")!.Path, "registered with a backslash, found with a slash");
    }

    [MountTest]
    public static void RegisteringTheSamePathAgainReplacesTheLoader()
    {
        var host = new MountHost();
        host.Register(typeof(ReplacingMount));
        host.Mount("replacing");
        var mount = (ReplacingMount)host.Get("replacing")!;
        T.Eq(1, mount.Resources.Count, "one resource");
        T.Check(ReferenceEquals(mount.Second, mount.GetByPath("x.bin")), "the later registration wins");
        T.Check(mount.First!.IsShutdown && !mount.Second!.IsShutdown, "the replaced loader was shut down");
        T.Eq(1, mount.GetAll(ResourceType.Binary).Count + mount.GetAll(ResourceType.Text).Count, "and is no longer indexed by type");
    }

    private sealed class ReplacingMount : BaseGameMount
    {
        public FlakyLoader? First, Second;
        public override string Ident => "replacing";
        public override string Title => "Replacing";
        protected override void Initialize(InitializeContext context) => IsInstalled = true;

        protected override Task Mount(MountContext context)
        {
            context.Add(ResourceType.Binary, "x.bin", First = new FlakyLoader());
            context.Add(ResourceType.Text, "X.bin", Second = new FlakyLoader());
            context.Add(ResourceType.Text, "X.bin", Second);
            IsMounted = true;
            return Task.CompletedTask;
        }
    }

    [MountTest]
    public static void DerivedResourcesAreResolvedOnDemandAndPublishedOnce()
    {
        var (dir, _, mount) = Mounted();
        using (dir)
        {
            var model = (ModelLoader)mount.GetByPath("models/hero.model")!;
            T.Eq(6, mount.Resources.Count, "clips are not listed while mounting");
            T.Eq(0, model.ResolveCalls, "nothing resolved yet");

            var idle = mount.GetByPath("models/hero.model/idle.anim")!;
            T.Eq("mount://fake/models/hero.model/idle.anim", idle.Path, "child path");
            T.Eq(ResourceType.AnimationClip, idle.Type, "child type");
            T.Check(ReferenceEquals(model, idle.Parent), "child knows its parent");
            T.Check(ReferenceEquals(idle, mount.GetByPath("models/hero.model/idle.anim")), "found again, not resolved again");
            T.Eq(1, model.ResolveCalls, "resolved once");
            T.Eq("clip idle.anim", idle.GetOrCreate().GetAwaiter().GetResult(), "the child loads");
            T.Eq(7, mount.Resources.Count, "the child is now registered");

            T.Check(mount.GetByPath("models/hero.model/unknown.anim") is null, "a name the parent does not offer");
            T.Check(mount.GetByPath("models/hero.model/../hero.model/idle.anim") is null, "no .. segments");
            T.Check(mount.GetByPath("models/hero.model//idle.anim") is null, "no empty segments");
            T.Check(mount.GetByPath("models/hero.model/./idle.anim") is null, "no . segments");
            T.Check(mount.GetByPath("readme.txt/idle.anim") is null, "a loader that derives nothing derives nothing");

            // Racing threads end up with one published loader.
            var results = new MountResourceLoader?[32];
            Parallel.For(0, results.Length, i => results[i] = mount.GetByPath("models/hero.model/walk.anim"));
            T.Check(results.All(r => r is not null && ReferenceEquals(r, results[0])), "every racer sees the same loader");
            T.Check(!results[0]!.IsShutdown, "which is live");
        }
    }

    [MountTest]
    public static void ReplacingAParentRemovesItsDerivedResources()
    {
        var (dir, host, mount) = Mounted();
        using (dir)
        {
            var idle = mount.GetByPath("models/hero.model/idle.anim")!;
            host.Unmount("fake");
            T.Check(idle.IsShutdown, "derived loaders shut down with the mount");
            host.Mount("fake");
            T.Eq(6, mount.Resources.Count, "and are not carried over");
        }
    }

    [MountTest]
    public static void LoadersCacheTheirResultAndLoadOnceWhenRaced()
    {
        var (dir, _, mount) = Mounted();
        using (dir)
        {
            var text = (FileLoader)mount.GetByPath("readme.txt")!;
            T.Eq("hello", (string?)text.GetOrCreate().GetAwaiter().GetResult(), "text loads");
            T.Eq("hello", (string?)text.GetOrCreate().GetAwaiter().GetResult(), "and again");
            T.Eq(1, text.LoadCalls, "cached");

            var data = (FileLoader)mount.GetByPath("data/config.bin")!;
            var tasks = Enumerable.Range(0, 32).Select(_ => Task.Run(() => data.GetOrCreate())).ToArray();
            Task.WaitAll(tasks);
            T.Eq(1, data.LoadCalls, "concurrent callers share one load");
            T.Check(tasks.All(t => ReferenceEquals(t.Result, tasks[0].Result)), "and one result");
            T.SequenceEq("bytes"u8.ToArray(), (byte[])tasks[0].Result!, "binary loads as bytes");
        }
    }

    [MountTest]
    public static void GameResourcesAreNotCachedAndInvalidResultsReload()
    {
        var host = new MountHost();
        host.Register(typeof(ValidityMount));
        host.Mount("validity");
        var mount = (ValidityMount)host.Get("validity")!;

        var game = mount.GetByPath("game.res")!;
        game.GetOrCreate().GetAwaiter().GetResult();
        game.GetOrCreate().GetAwaiter().GetResult();
        T.Eq(2, mount.Game!.Loads, "a GameResource is loaded every time");

        var thing = mount.GetByPath("thing.bin")!;
        var first = (Thing)thing.GetOrCreate().GetAwaiter().GetResult()!;
        T.Check(ReferenceEquals(first, thing.GetOrCreate().GetAwaiter().GetResult()), "cached while valid");
        first.IsValid = false;
        var second = (Thing)thing.GetOrCreate().GetAwaiter().GetResult()!;
        T.Check(!ReferenceEquals(first, second), "an invalid result is replaced");
        T.Eq(2, mount.ThingLoads, "by loading again");

        MountRuntime.ResultValidator = o => o is not Foreign { Dead: true };
        try
        {
            var foreign = mount.GetByPath("foreign.bin")!;
            var a = (Foreign)foreign.GetOrCreate().GetAwaiter().GetResult()!;
            a.Dead = true;
            var b = (Foreign)foreign.GetOrCreate().GetAwaiter().GetResult()!;
            T.Check(!ReferenceEquals(a, b), "the host's validator can invalidate objects that do not implement IValid");
        }
        finally { MountRuntime.ResultValidator = null; }
    }

    private sealed class Thing : IValid { public bool IsValid { get; set; } = true; }
    private sealed class Foreign { public bool Dead; }

    private sealed class CountingLoader(Func<object> make) : MountResourceLoader
    {
        public int Loads;
        protected override object? Load() { Interlocked.Increment(ref Loads); return make(); }
    }

    private sealed class ValidityMount : BaseGameMount
    {
        public CountingLoader? Game;
        public int ThingLoads => _thing!.Loads;
        private CountingLoader? _thing;
        public override string Ident => "validity";
        public override string Title => "Validity";
        protected override void Initialize(InitializeContext context) => IsInstalled = true;

        protected override Task Mount(MountContext context)
        {
            context.Add(ResourceType.GameResource, "game.res", Game = new CountingLoader(() => new object()));
            context.Add(ResourceType.Binary, "thing.bin", _thing = new CountingLoader(() => new Thing()));
            context.Add(ResourceType.Binary, "foreign.bin", new CountingLoader(() => new Foreign()));
            IsMounted = true;
            return Task.CompletedTask;
        }
    }
}
