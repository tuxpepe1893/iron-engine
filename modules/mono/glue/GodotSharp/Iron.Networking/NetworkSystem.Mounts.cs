// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Utility/BlobDataSerializer.cs (commit 71829bf4: the receiver looks the sender's mounted files up
//   in its own mounts and warns when it does not have them)
// Adapted to Iron Engine, see NetworkMounts.cs.

using System.Text;

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    internal const string MountsTable = "$mounts";

    private INetworkMounts? Mounts => World as INetworkMounts;

    /// <summary>
    /// Host: publish the mounts the game requires and the current scene uses, with this machine's version of each, so the
    /// tables a joining client receives name them.
    /// </summary>
    private void PublishMounts()
    {
        NetworkMounts.Missing = Array.Empty<MissingMount>();
        var table = GetTable(MountsTable);
        var idents = new HashSet<string>(NetworkMounts.Pending, StringComparer.OrdinalIgnoreCase);
        if (Mounts is { } mounts && !string.IsNullOrEmpty(World.CurrentScenePath))
            idents.UnionWith(mounts.FindSceneMounts(World.CurrentScenePath));
        foreach (var ident in idents)
            table.SetString(ident, Mounts?.GetMountVersion(ident) ?? "");
        foreach (var ident in table.Entries.Keys.Where(k => !idents.Contains(k)).ToList())
            table.Remove(ident);
    }

    /// <summary>
    /// After host migration: keep requiring what the previous host required through <see cref="NetworkMounts.Require"/>. The
    /// mounts this host's scene uses are found again by <see cref="PublishMounts"/>, so they are not made permanent.
    /// </summary>
    private void AdoptMountRequirements()
    {
        var scene = Mounts is { } mounts && !string.IsNullOrEmpty(World.CurrentScenePath)
            ? mounts.FindSceneMounts(World.CurrentScenePath)
            : Array.Empty<string>();
        NetworkMounts.Pending.UnionWith(GetTable(MountsTable).Entries.Keys.Where(k => !scene.Contains(k, StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// Client, at join: mount the host's mounts that are installed here, report the others, and let the game decide whether
    /// to stay. Returns false when the client left.
    /// </summary>
    private bool CheckMounts()
    {
        var missing = new List<MissingMount>();
        foreach (var (ident, raw) in GetTable(MountsTable).Entries)
        {
            var hostVersion = Encoding.UTF8.GetString(raw);
            var local = Mounts?.GetMountVersion(ident);
            if (local == null)
                missing.Add(new MissingMount(ident, hostVersion, null, MissingMountReason.NotInstalled));
            else if (!Mounts!.Mount(ident))
                missing.Add(new MissingMount(ident, hostVersion, local, MissingMountReason.FailedToMount));
            else if (hostVersion.Length > 0 && local.Length > 0 && local != hostVersion)
                missing.Add(new MissingMount(ident, hostVersion, local, MissingMountReason.VersionMismatch));
        }
        NetworkMounts.Missing = missing;
        if (missing.Count == 0)
            return true;

        string Describe(MissingMount m) => m.Reason switch
        {
            MissingMountReason.NotInstalled => $"'{m.Ident}' is not installed",
            MissingMountReason.FailedToMount => $"'{m.Ident}' could not be mounted",
            _ => $"'{m.Ident}' is version '{m.LocalVersion}' here and '{m.HostVersion}' on the host",
        };
        var summary = string.Join(", ", missing.Select(Describe));
        World.Log($"The host's game uses mounts this machine cannot use: {summary}", true);

        var stay = true;
        if (NetworkMounts.Decide is { } decide)
        {
            try
            {
                stay = decide(missing);
            }
            catch (Exception e)
            {
                World.Log($"NetworkMounts.Decide threw: {e}", true);
            }
        }
        if (!stay)
            Shutdown($"The host's game needs mounts you do not have: {summary}");
        return stay;
    }
}
