// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd), the idea of:
//   game/addons/menu/Code/Platform/MountsShelf.razor and Code/MenuUI/Components/Mounts/MountCard.razor
// Adapted to Iron Engine: Godot Control nodes built in code instead of Razor, over the Mounts API (SetEnabled, SetPath, GetStatus).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Iron.Mounting;

/// <summary>
/// A small settings page for the player: one row per mount with a check box to enable it, a field for where the game is installed
/// and its status. Choices go through <see cref="Mounts"/>, so they are saved in <c>user://mounts.json</c>. Put the control in
/// your own menu: <c>AddChild(MountsMenu.Create())</c>.
/// </summary>
public static class MountsMenu
{
    /// <summary>Name of a mount's row, followed by its ident.</summary>
    public const string RowPrefix = "Mount_";

    /// <summary>Names of the children of a row: the <see cref="CheckBox"/>, the status <see cref="Label"/> and the path <see cref="LineEdit"/>.</summary>
    public const string EnabledName = "Enabled", StatusName = "Status", PathName = "Path";

    /// <summary>The text shown for a status.</summary>
    public static string Describe(MountStatus status) => status switch
    {
        MountStatus.NotInstalled => "Not installed",
        MountStatus.Installed => "Installed",
        MountStatus.Mounting => "Loading",
        MountStatus.Mounted => "Mounted",
        _ => "Error",
    };

    /// <summary>
    /// Make the page. It lists the mounts found now and follows them: a mount enabled in code, an assembly that loads or a game that
    /// is found later change the rows. It listens while the control is in the tree.
    /// </summary>
    public static Control Create()
    {
        var root = new VBoxContainer { Name = "MountsMenu" };
        var queued = false;

        void Refresh()
        {
            queued = false;
            if (GodotObject.IsInstanceValid(root))
                Update(root);
        }

        // Mount events come from any thread; the nodes are the main thread's.
        void Queue()
        {
            if (queued)
                return;
            queued = true;
            Callable.From(Refresh).CallDeferred();
        }

        // Listen only while in the tree, so a menu that is reparented keeps following the mounts and one that never enters leaks nothing.
        Action<BaseGameMount> onState = _ => Queue();
        root.TreeEntered += () =>
        {
            Mounts.StateChanged += onState;
            Mounts.MountsChanged += Queue;
            Update(root);
        };
        root.TreeExited += () =>
        {
            Mounts.StateChanged -= onState;
            Mounts.MountsChanged -= Queue;
        };

        Update(root);
        return root;
    }

    /// <summary>Make the rows match the mounts: add the new ones, drop the ones that are gone, refresh the rest.</summary>
    public static void Update(Control menu)
    {
        var mounts = Mounts.All.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var row in menu.GetChildren().ToList())
        {
            if (!mounts.Any(m => row.Name == RowPrefix + m.Ident))
            {
                menu.RemoveChild(row);
                row.QueueFree();
            }
        }

        for (var i = 0; i < mounts.Count; i++)
        {
            var mount = mounts[i];
            var row = menu.GetNodeOrNull<HBoxContainer>(RowPrefix + mount.Ident) ?? AddRow(menu, mount);
            menu.MoveChild(row, i);

            var status = Mounts.GetStatus(mount.Ident);
            row.GetNode<CheckBox>(EnabledName).SetPressedNoSignal(Mounts.IsEnabled(mount.Ident));
            var label = row.GetNode<Label>(StatusName);
            label.Text = label.Tr(Describe(status));
            label.TooltipText = status == MountStatus.Failed ? string.Join("\n", mount.Errors) : "";
            var path = row.GetNode<LineEdit>(PathName);
            if (!path.HasFocus())
                path.Text = Mounts.GetPath(mount.Ident) ?? "";
        }
    }

    private static HBoxContainer AddRow(Control menu, BaseGameMount mount)
    {
        var ident = mount.Ident;
        var row = new HBoxContainer { Name = RowPrefix + ident };
        var enabled = new CheckBox { Name = EnabledName, Text = mount.Title, TooltipText = ident, CustomMinimumSize = new Vector2(180, 0) };
        enabled.Toggled += on => Mounts.SetEnabled(ident, on);
        row.AddChild(enabled);
        row.AddChild(new Label { Name = StatusName, CustomMinimumSize = new Vector2(100, 0) });

        var path = new LineEdit { Name = PathName, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        path.PlaceholderText = path.Tr("Install path");
        void Apply(string text)
        {
            text = text.Trim();
            if (text != (Mounts.GetPath(ident) ?? ""))
                Mounts.SetPath(ident, text);
        }
        path.TextSubmitted += Apply;
        path.FocusExited += () => Apply(path.Text);
        row.AddChild(path);
        menu.AddChild(row);
        return row;
    }
}
