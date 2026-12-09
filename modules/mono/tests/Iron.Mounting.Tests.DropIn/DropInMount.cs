using Iron.Mounting;

namespace DropIn;

/// <summary>Installed when its own folder holds game.txt; indexes that file.</summary>
public sealed class DropInMount : BaseGameMount
{
    private MountFileSystem? _files;

    public override string Ident => "dropin";
    public override string Title => "Drop-in game";

    protected override void Initialize(InitializeContext context)
    {
        _files = ProjectFileSystem is { } own && own.FileExists("game.txt") ? own : null;
        IsInstalled = _files is not null;
    }

    protected override Task Mount(MountContext context)
    {
        context.Add(ResourceType.Text, "game.txt", new TextLoader(_files!.ReadAllText("game.txt")));
        IsMounted = true;
        return Task.CompletedTask;
    }

    private sealed class TextLoader(string text) : MountResourceLoader
    {
        protected override object? Load() => text;
    }
}
