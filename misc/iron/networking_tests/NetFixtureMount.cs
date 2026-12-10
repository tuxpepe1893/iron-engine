using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Iron.Mounting;

/// <summary>
/// A game mount for the mounts suite. It is installed only on processes started with <c>--mount</c> (the machines that "own the
/// game"), has version 7, and holds one texture, <c>tex/pic.png</c>, an 8 by 8 green image.
/// </summary>
public sealed class NetFixtureMount : BaseGameMount
{
    public override string Ident => "netfix";
    public override string Title => "Net Fixture";
    public override string? ContentVersion => "7";

    protected override void Initialize(InitializeContext context) => IsInstalled = OS.GetCmdlineUserArgs().Contains("--mount");

    protected override Task Mount(MountContext context)
    {
        context.Add(ResourceType.Texture, "tex/pic.png", new Pic());
        IsMounted = true;
        return Task.CompletedTask;
    }

    private sealed class Pic : MountResourceLoader
    {
        protected override object? Load()
        {
            var image = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
            image.Fill(new Color(0, 1, 0));
            return image;
        }
    }
}
