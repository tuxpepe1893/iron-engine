using Godot;
using Iron.Mounting;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading.Tasks;

/// <summary>
/// A mount that lives in a game assembly that is edited and reloaded by Iron.HotReload while the game runs. test_mounts_hot_reload.py
/// saves new versions of this file; every reload that changes what the node sees is reported as an MNT_HR_STEP line.
/// </summary>
public sealed class HotMount : BaseGameMount
{
    // Edited by the test: a method body, so a save that only changes it is applied as a delta.
    private static int Gen() => 1;

    public override string Ident => "hot";
    public override string Title => "Hot Mount v" + Gen();

    private MountFileSystem? _fs;

    protected override void Initialize(InitializeContext context)
    {
        _fs = context.GetFileSystem();
        IsInstalled = _fs is not null;
    }

    protected override Task Mount(MountContext context)
    {
        context.Add(ResourceType.Text, "hello.txt", new Hello());
        context.Add(ResourceType.Scene, "level.scene", new Level());
        IsMounted = true;
        return Task.CompletedTask;
    }

    private sealed class Hello : MountResourceLoader
    {
        protected override object? Load() => "hello v" + Gen();
    }

    private sealed class Level : MountSceneLoader<HotMount>
    {
        protected override Node BuildScene() => new Node3D { Name = "HotScene" + Gen() };
    }
}
