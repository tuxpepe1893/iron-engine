using System.Threading.Tasks;
using Godot;
using Iron.Mounting;

/// <summary>
/// A game found only through Steam's install manifests (no mounts.json path): it indexes the files of its install and a model
/// built from nodes, which `iron mounts thumbs` draws.
/// </summary>
public sealed class CliMount : BaseGameMount
{
    public const long AppId = 4242;

    public override string Ident => "climount";
    public override string Title => "CLI Game";
    public override long? SteamAppId => AppId;

    private MountFileSystem? _fs;

    protected override void Initialize(InitializeContext context)
    {
        _fs = context.GetFileSystem(AppId);
        IsInstalled = _fs is not null;
    }

    protected override Task Mount(MountContext context)
    {
        foreach (var file in _fs!.FindFile("", "*.txt", recursive: true))
            context.Add(ResourceType.Text, file, new TextLoader(_fs, file));
        context.Add(ResourceType.Model, "m/box.model", new BoxLoader());
        IsMounted = true;
        return Task.CompletedTask;
    }

    private sealed class TextLoader(MountFileSystem fs, string file) : MountResourceLoader
    {
        protected override object? Load() => fs.ReadAllText(file);
    }

    private sealed class BoxLoader : MountResourceLoader
    {
        protected override object? Load()
        {
            var root = new Node3D();
            root.AddChild(new MeshInstance3D { Mesh = new BoxMesh() });
            return root;
        }
    }
}
