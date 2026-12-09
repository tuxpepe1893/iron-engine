using System.Threading.Tasks;
using Iron.Mounting;

/// <summary>A mount over the directory user://mounts.json gives it. Indexes every file by extension.</summary>
public sealed class TestMount : BaseGameMount
{
    public override string Ident => "tmount";
    public override string Title => "Test Mount";

    private MountFileSystem? _fs;

    protected override void Initialize(InitializeContext context)
    {
        _fs = context.GetFileSystem();
        IsInstalled = _fs is not null;
    }

    protected override Task Mount(MountContext context)
    {
        foreach (var file in _fs!.FindFile("", "*", recursive: true))
        {
            var ext = System.IO.Path.GetExtension(file).ToLowerInvariant();
            var type = ext switch { ".png" => ResourceType.Texture, ".wav" => ResourceType.Sound, ".txt" => ResourceType.Text, _ => ResourceType.Binary };
            context.Add(type, file, new Loader(_fs, file, type));
        }
        IsMounted = true;
        return Task.CompletedTask;
    }

    private sealed class Loader(MountFileSystem fs, string relative, ResourceType kind) : MountResourceLoader
    {
        protected override object? Load() => kind == ResourceType.Text ? fs.ReadAllText(relative) : fs.ReadAllBytes(relative);
    }
}
