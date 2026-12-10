using Iron.Mounting;

namespace Iron.Mounting.Tests;

/// <summary>Filtering a mount's resources by name, tag, flag and type, with developer-only resources hidden.</summary>
internal static class QueryTests
{
    private sealed class TaggedLoader(ResourceFlags flags, params string[] tags) : MountResourceLoader, ITitleProvider
    {
        public string? Title { get; init; }

        protected override object? Load() => "x";

        public MountResourceLoader Prepare()
        {
            Flags = flags;
            foreach (var tag in tags)
                Tags.Add(tag);
            return this;
        }
    }

    private sealed class TaggedMount : BaseGameMount
    {
        public override string Ident => "tagged";
        public override string Title => "Tagged";
        protected override void Initialize(InitializeContext context) => IsInstalled = true;

        protected override Task Mount(MountContext context)
        {
            context.Add(ResourceType.Model, "props/crate.model", new TaggedLoader(0, "wood", "Prop") { Title = "Wooden crate" }.Prepare());
            context.Add(ResourceType.Model, "props/smoke.model", new TaggedLoader(ResourceFlags.Effect, "fx").Prepare());
            context.Add(ResourceType.Model, "dev/marker.model", new TaggedLoader(ResourceFlags.DeveloperOnly, "debug").Prepare());
            context.Add(ResourceType.Texture, "props/crate.png", new TaggedLoader(0).Prepare());
            IsMounted = true;
            return Task.CompletedTask;
        }
    }

    private static string[] Names(TaggedMount mount, MountResourceQuery query) => mount.Find(query).Select(loader => loader.RelativePath).ToArray();

    private static TaggedMount Mounted()
    {
        var host = new MountHost();
        host.Register(typeof(TaggedMount));
        var mount = (TaggedMount)host.Get("tagged")!;
        T.Check(host.Mount("tagged"), "mount");
        return mount;
    }

    [MountTest]
    public static void DeveloperOnlyIsHiddenUnlessAsked()
    {
        var mount = Mounted();
        T.SequenceEq(["props/crate.model", "props/crate.png", "props/smoke.model"], Names(mount, new MountResourceQuery()), "default listing");
        T.SequenceEq(["dev/marker.model", "props/crate.model", "props/crate.png", "props/smoke.model"], Names(mount, new MountResourceQuery { IncludeDeveloperOnly = true }), "with developer-only");
        T.SequenceEq([], Names(mount, new MountResourceQuery { Text = "marker" }), "a developer-only resource is not found by name");
    }

    [MountTest]
    public static void WordsMatchPathTitleAndTags()
    {
        var mount = Mounted();
        T.SequenceEq(["props/crate.model"], Names(mount, new MountResourceQuery { Text = "wooden" }), "title");
        T.SequenceEq(["props/crate.model"], Names(mount, new MountResourceQuery { Text = "PROP wood" }), "tags, all words, case ignored");
        T.SequenceEq(["props/crate.model", "props/crate.png"], Names(mount, new MountResourceQuery { Text = "crate" }), "path");
        T.SequenceEq(["props/crate.model"], Names(mount, new MountResourceQuery { Text = "crate", Type = ResourceType.Model }), "path and type");
    }

    [MountTest]
    public static void TagAndFlagWords()
    {
        var mount = Mounted();
        T.SequenceEq(["props/crate.model"], Names(mount, new MountResourceQuery { Text = "tag:wood" }), "tag:");
        T.SequenceEq([], Names(mount, new MountResourceQuery { Text = "tag:woo" }), "tag: is exact");
        T.SequenceEq(["props/smoke.model"], Names(mount, new MountResourceQuery { Text = "flag:effect" }), "flag:");
        T.SequenceEq([], Names(mount, new MountResourceQuery { Text = "flag:nonsense" }), "an unknown flag matches nothing");
        T.SequenceEq([], Names(mount, new MountResourceQuery { Text = "flag:none", IncludeDeveloperOnly = true }), "flag:none matches nothing");
        T.SequenceEq([], Names(mount, new MountResourceQuery { Text = "flag:0", IncludeDeveloperOnly = true }), "a number is not a flag name");
        T.SequenceEq([], Names(mount, new MountResourceQuery { Text = "flag:Effect,DeveloperOnly", IncludeDeveloperOnly = true }), "a list is not a flag name");
        T.SequenceEq(["dev/marker.model"], Names(mount, new MountResourceQuery { Text = "flag:DeveloperOnly", IncludeDeveloperOnly = true }), "developer flag when asked");
    }

    [MountTest]
    public static void InfoCarriesTagsSorted()
    {
        var mount = Mounted();
        var info = new MountResourceInfo(mount.GetByPath("props/crate.model")!);
        T.SequenceEq(["Prop", "wood"], info.Tags, "tags, sorted");
        T.Eq(0, new MountResourceInfo(mount.GetByPath("props/crate.png")!).Tags.Count, "no tags");
    }
}
