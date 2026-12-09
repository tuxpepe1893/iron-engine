using Iron.Mounting;

namespace Iron.Mounting.Tests;

/// <summary>Thumbnails a mount ships, the notices it declares, and the content digests the thumbnail cache is keyed by.</summary>
internal static class ThumbnailTests
{
    private static readonly byte[] PngMagic = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>A mount over a directory that takes its project folder from the host.</summary>
    private sealed class ShippingMount : DirectoryMount
    {
        public override string Ident => "shipping";
        public override string Title => "Shipping Game";
    }

    /// <summary>Points its thumbnails and notices somewhere else in Initialize, and declares a content version.</summary>
    private sealed class CustomMount : DirectoryMount
    {
        public static string? ThumbsDirectory;
        public static string? NoticeText;
        public override string Ident => "custom";
        public override string Title => "Custom Game";
        public override string? ContentVersion => "build 42";
        public override string? ThirdPartyNotices => NoticeText;

        protected override void Initialize(InitializeContext context)
        {
            base.Initialize(context);
            ThumbsFileSystem = ThumbsDirectory is null ? null : context.GetFileSystem(ThumbsDirectory);
        }
    }

    /// <summary>An ident that tries to leave the project folder.</summary>
    private sealed class TraversalMount : DirectoryMount
    {
        public override string Ident => "../evil";
        public override string Title => "Traversal";
    }

    private static MountHost HostWithProject(T.TempDir game, T.TempDir project, params Type[] types)
    {
        var host = new MountHost { ProjectDirectory = project.Path };
        foreach (var type in types)
        {
            host.GetSettings(((BaseGameMount)Activator.CreateInstance(type)!).Ident).Path = game.Path;
            host.Register(type);
        }
        return host;
    }

    [MountTest]
    public static void ThumbsFileSystemDefaultsToTheProjectFoldersThumbs()
    {
        using var game = new T.TempDir();
        using var project = new T.TempDir();
        Fixture.Populate(game);
        File.WriteAllBytes(project.File("shipping/thumbs/textures/ui/logo.png.png"), PngMagic);
        var host = HostWithProject(game, project, typeof(ShippingMount));
        var mount = host.Get("shipping")!;

        T.Check(mount.ProjectFileSystem is not null && mount.ThumbsFileSystem is not null, "both folders found");
        T.Check(mount.HasShippedThumbnail("textures/ui/logo.png"), "the shipped thumbnail is found by resource path");
        T.Check(mount.HasShippedThumbnail("\\textures\\ui\\logo.png"), "separators are normalized");
        T.SequenceEq(PngMagic, mount.ReadShippedThumbnail("textures/ui/logo.png")!, "its bytes");
        T.Check(!mount.HasShippedThumbnail("textures/wall.png") && mount.ReadShippedThumbnail("textures/wall.png") is null, "a resource without one has none");
        T.Check(!mount.HasShippedThumbnail("../../etc/passwd"), "a path that leaves the folder has none");
    }

    [MountTest]
    public static void NoProjectFolderMeansNoShippedThumbnails()
    {
        using var game = new T.TempDir();
        using var project = new T.TempDir();
        Fixture.Populate(game);
        var withoutFolder = HostWithProject(game, project, typeof(ShippingMount)).Get("shipping")!;
        T.Check(withoutFolder.ProjectFileSystem is null && withoutFolder.ThumbsFileSystem is null, "no folder for the ident");
        T.Check(withoutFolder.ReadShippedThumbnail("textures/ui/logo.png") is null, "nothing to read");

        var withoutHost = Fixture.HostFor(game, typeof(FakeMount)).Get("fake")!;
        T.Check(withoutHost.ProjectFileSystem is null && withoutHost.ThumbsFileSystem is null, "a host without ProjectDirectory");

        project.File("shipping/ThirdPartyNotices.txt", "only notices");
        var onlyNotices = HostWithProject(game, project, typeof(ShippingMount)).Get("shipping")!;
        T.Check(onlyNotices.ProjectFileSystem is not null && onlyNotices.ThumbsFileSystem is null, "a project folder without thumbs has no thumbs file system");
    }

    [MountTest]
    public static void AnIdentCannotLeaveTheProjectFolder()
    {
        using var game = new T.TempDir();
        using var project = new T.TempDir();
        Fixture.Populate(game);
        Directory.CreateDirectory(Path.Combine(project.Path, "..", "evil"));
        var mount = HostWithProject(game, project, typeof(TraversalMount)).Get("../evil")!;
        T.Check(mount.ProjectFileSystem is null && mount.ThumbsFileSystem is null, "an ident with separators gets no project folder");
    }

    [MountTest]
    public static void AMountCanPointItsThumbsSomewhereElse()
    {
        using var game = new T.TempDir();
        using var project = new T.TempDir();
        using var thumbs = new T.TempDir();
        Fixture.Populate(game);
        File.WriteAllBytes(thumbs.File("models/hero.model.png"), PngMagic);
        CustomMount.ThumbsDirectory = thumbs.Path;
        try
        {
            var mount = HostWithProject(game, project, typeof(CustomMount)).Get("custom")!;
            T.SequenceEq(PngMagic, mount.ReadShippedThumbnail("models/hero.model")!, "thumbnails from the directory the mount chose");
        }
        finally
        {
            CustomMount.ThumbsDirectory = null;
        }
    }

    [MountTest]
    public static void ThirdPartyNoticesComeFromTheProjectFolderOrTheMount()
    {
        using var game = new T.TempDir();
        using var project = new T.TempDir();
        Fixture.Populate(game);
        var plain = HostWithProject(game, project, typeof(ShippingMount)).Get("shipping")!;
        T.Check(plain.ThirdPartyNotices is null, "none declared");

        project.File("shipping/ThirdPartyNotices.txt", "Libfoo, MIT\nLibbar, BSD");
        var fromFile = HostWithProject(game, project, typeof(ShippingMount)).Get("shipping")!;
        T.Eq("Libfoo, MIT\nLibbar, BSD", fromFile.ThirdPartyNotices!, "the file's text");

        CustomMount.NoticeText = "declared in code";
        try
        {
            T.Eq("declared in code", HostWithProject(game, project, typeof(CustomMount)).Get("custom")!.ThirdPartyNotices!, "a mount overrides it");
        }
        finally
        {
            CustomMount.NoticeText = null;
        }
    }

    [MountTest]
    public static void ContentVersionsAreOptionalAndOverridable()
    {
        using var game = new T.TempDir();
        using var project = new T.TempDir();
        Fixture.Populate(game);
        T.Check(Fixture.HostFor(game, typeof(FakeMount)).Get("fake")!.ContentVersion is null, "a mount says nothing by default");
        T.Eq("build 42", HostWithProject(game, project, typeof(CustomMount)).Get("custom")!.ContentVersion!, "a mount can name its version");
        T.Check(new FileLoader(new MountFileSystem(game.Path), "readme.txt").ContentVersion is null, "so does a loader");
    }

    [MountTest]
    public static void SubSystemsStayInsideTheirParent()
    {
        using var dir = new T.TempDir();
        dir.File("a/b/c.txt", "x");
        dir.File("a/outside.txt", "y");
        var fs = new MountFileSystem(dir.Path);
        var sub = fs.GetSubSystem("a/b")!;
        T.Check(sub.FileExists("c.txt") && !sub.FileExists("../outside.txt") && fs.FileExists("a/outside.txt"), "a sub system is rooted at the folder");
        T.Check(fs.GetSubSystem("missing") is null && fs.GetSubSystem("..") is null && fs.GetSubSystem("a/b/c.txt") is null, "missing, escaping and non-directory");
    }

    [MountTest]
    public static void DigestsFollowTheContent()
    {
        var a = MountDigest.Of(new byte[] { 1, 2, 3 });
        T.Check(a is not null && a == MountDigest.Of(new byte[] { 1, 2, 3 }) && a != MountDigest.Of(new byte[] { 1, 2, 4 }), "bytes");
        T.Check(MountDigest.Of("text") == MountDigest.Of("text") && MountDigest.Of("text") != MountDigest.Of("txet"), "text");
        T.Check(MountDigest.Of(new object()) is null && MountDigest.Of(null) is null, "no data, no digest");

        MountModelData Model(float x)
        {
            var model = new MountModelData { Name = "m" };
            model.AddSurface(new MountMeshSurface { Positions = [0, 0, 0, x, 0, 0, 0, 1, 0], Indices = [0, 1, 2], Material = new MountMaterialData { Name = "g", AlbedoColor = [1, 0, 0, 1] } });
            return model;
        }
        T.Check(MountDigest.Of(Model(1)) == MountDigest.Of(Model(1)) && MountDigest.Of(Model(1)) != MountDigest.Of(Model(2)), "model geometry");
        T.Check(MountDigest.Key("a", "b") != MountDigest.Key("ab") && MountDigest.Key("a", "b") == MountDigest.Key("a", "b"), "keys");
    }
}
