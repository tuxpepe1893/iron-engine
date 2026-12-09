using Iron.Mounting;

namespace Iron.Mounting.Tests;

internal static class InfoTests
{
    private sealed class TitledLoader : MountResourceLoader, ITitleProvider
    {
        public string? Title => "Hangar";
        protected override object? Load() => "x";
    }

    [MountTest]
    public static void MountInfoDescribesTheMountAndItsState()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        var mount = host.Get("fake")!;

        var before = new MountInfo(mount);
        T.Eq("fake", before.Ident, "ident");
        T.Eq(mount.Title, before.Title, "title");
        T.Check(before.Available && !before.Mounted, "installed, not mounted");
        T.Eq(MountState.Disabled, before.State, "state before");

        host.Mount("fake");
        var after = new MountInfo(mount);
        T.Check(after.Available && after.Mounted, "mounted");
        T.Eq(MountState.Pending, after.State, "enabled, not indexed yet");
        _ = mount.Resources;
        T.Eq(MountState.Ready, new MountInfo(mount).State, "indexed");
    }

    [MountTest]
    public static void ResourceInfoCarriesNameTitleAndType()
    {
        using var dir = new T.TempDir();
        Fixture.Populate(dir);
        var host = Fixture.HostFor(dir, typeof(FakeMount));
        host.Mount("fake");
        var mount = host.Get("fake")!;

        var logo = new MountResourceInfo(mount.GetByPath("textures/ui/logo.png")!);
        T.Eq("mount://fake/textures/ui/logo.png", logo.Path, "path");
        T.Eq("logo", logo.Name, "name");
        T.Eq(ResourceType.Texture, logo.Type, "type");
        T.Check(logo.Title is null, "a plain loader has no title");

        var titled = new TitledLoader();
        T.Eq("Hangar", new MountResourceInfo(titled).Title!, "a loader that provides a title");
    }

    [MountTest]
    public static void MountPathHelpersParseIdentsAndPaths()
    {
        T.Check(MountPaths.TryParse("mount://rust/a/b.png", out var ident, out var path) && ident == "rust" && path == "a/b.png", "parse");
        T.Check(!MountPaths.TryParse("mount://rust", out _, out _) && !MountPaths.TryParse("mount://rust/", out _, out _), "no path");
        T.Check(!MountPaths.TryParse("res://x/y", out _, out _), "other scheme");
        T.Eq("mount://rust/a/b.png", MountPaths.Make("rust", "\\a\\b.png"), "make normalizes separators");
    }
}
