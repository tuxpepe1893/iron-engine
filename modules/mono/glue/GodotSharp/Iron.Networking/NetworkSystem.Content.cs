// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/Tables/SmallNetworkFiles.cs, LargeNetworkFiles.cs (advertising files,
//   skipping files the client already has, the download queue and RequestFile serving only advertised files)
//   engine/Sandbox.Engine/Systems/Networking/Tables/ServerPackages.cs (reference-counted requirements, OnBecameHost)
//   engine/Sandbox.GameInstance/GameInstanceDll.Network.cs (install packages and files before loading in)
// Adapted to Iron Engine: downloads are request/response messages on the session's transport, sent in chunks and paced
// per tick; content is verified with SHA-256, cached by hash and mounted through INetworkContent before the client
// loads the host's scene. Messages that arrive meanwhile are held back like during a scene load.

namespace Iron.Networking;

internal sealed partial class NetworkSystem
{
    internal const string FilesTable = "$files";
    internal const string PackagesTable = "$packages";

    /// <summary>Bytes per download message.</summary>
    internal const int FileChunkSize = 16 * 1024;

    /// <summary>Most download bytes the host sends one connection per tick.</summary>
    internal static int UploadBytesPerTick = 512 * 1024;

    private const int MaxQueuedUploads = 1024;
    private const long MaxDownloadSize = int.MaxValue - 1024;

    private enum ContentKind : byte
    {
        File,
        Package,
    }

    private INetworkContent? Content => World as INetworkContent;

    // ---------------------------------------------------------------- host

    private readonly Dictionary<string, int> _packageRefs = new(StringComparer.Ordinal);

    private void RequireContentAuthority()
    {
        if (IsSessionActive && !IsHost)
            throw new InvalidOperationException("Only the host can change network files and server packages");
    }

    internal bool AddNetworkFile(string path)
    {
        RequireContentAuthority();
        var data = Content?.ReadFile("res://" + path);
        if (data == null)
            return false;
        var hash = NetworkFiles.Hash(data);
        var info = new NetworkFileInfo(data.LongLength, hash, data.Length < NetworkFiles.LargeFileSize ? data : null);
        GetTable(FilesTable).Set(path, info.ToBytes());
        return true;
    }

    internal void RemoveNetworkFile(string path)
    {
        RequireContentAuthority();
        GetTable(FilesTable).Remove(path);
        _verifiedContent.Remove((ContentKind.File, path));
    }

    internal bool AddServerPackage(string path)
    {
        RequireContentAuthority();
        var content = Content;
        if (content == null || !ServerPackages.MountLocal(content, path, out var info))
            return false;
        _packageRefs[path] = _packageRefs.TryGetValue(path, out var count) ? count + 1 : 1;
        GetTable(PackagesTable).Set(path, info.ToBytes());
        return true;
    }

    internal void RemoveServerPackage(string path)
    {
        if (!IsHost || !_packageRefs.TryGetValue(path, out var count))
            return;
        if (count > 1)
        {
            _packageRefs[path] = count - 1;
            return;
        }
        _packageRefs.Remove(path);
        GetTable(PackagesTable).Remove(path);
        _verifiedContent.Remove((ContentKind.Package, path));
    }

    /// <summary>Host start: publish files and packages added before the lobby existed.</summary>
    private void PublishPendingContent()
    {
        PublishMounts();
        foreach (var path in NetworkFiles.Pending.ToList())
            if (!AddNetworkFile(path))
                World.Log($"Network file '{path}' can no longer be read", true);
        foreach (var (path, count) in ServerPackages.Pending.ToList())
        {
            if (AddServerPackage(path))
                _packageRefs[path] = count;
            else
                World.Log($"Server package '{path}' can no longer be read", true);
        }
    }

    /// <summary>After host migration: keep one reference to every inherited requirement (s&amp;box OnBecameHost).</summary>
    private void AdoptContentRequirements()
    {
        _downloads.Clear();
        _joinContentPending = false;
        _verifiedContent.Clear();
        AdoptMountRequirements();
        foreach (var name in GetTable(PackagesTable).Entries.Keys)
            _packageRefs.TryAdd(name, 1);
    }

    private sealed class Upload
    {
        public ContentKind Kind;
        public string Name = "";
        public uint RequestId;
        public byte[] Data = Array.Empty<byte>();
        public int Offset;
    }

    private readonly Dictionary<Guid, Queue<Upload>> _uploads = new();

    // Advertised content read and verified once per advertised version, shared by the uploads of it in flight (kept
    // only while an upload uses it, so a large package does not stay in memory).
    private readonly Dictionary<(ContentKind Kind, string Name), (string Hash, byte[] Data)> _verifiedContent = new();

    /// <summary>Uploads queued for <paramref name="connection"/> (tests and diagnostics).</summary>
    internal int QueuedUploadCount(Guid connection) => _uploads.TryGetValue(connection, out var queue) ? queue.Count : 0;

    private void OnFileRequest(NetReader r, Connection source)
    {
        uint requestId = r.ReadVarUInt();
        var kind = (ContentKind)r.ReadByte();
        string name = r.ReadString() ?? "";
        if (!_welcomed.Contains(source.Id))
        {
            SendFileError(source, requestId, "not joined");
            return;
        }
        // The advertised tables are the download allowlist: a guessed path must not expose other files.
        var table = GetTable(kind == ContentKind.Package ? PackagesTable : FilesTable);
        if ((kind != ContentKind.File && kind != ContentKind.Package) || !table.TryGetValue(name, out var raw) ||
            (kind == ContentKind.File && !NetworkFiles.IsLegalDownload(name)))
        {
            World.Log($"{source} requested an unadvertised file: {name}", true);
            SendFileError(source, requestId, "not advertised");
            return;
        }
        if (_uploads.TryGetValue(source.Id, out var pending) && pending.Any(u => u.Kind == kind && u.Name == name))
        {
            SendFileError(source, requestId, "already requested");
            return;
        }
        var advertised = NetworkFileInfo.Read(raw);
        byte[]? data;
        if (_verifiedContent.TryGetValue((kind, name), out var verified) && verified.Hash == advertised.Hash && verified.Data.LongLength == advertised.Size)
        {
            data = verified.Data;
        }
        else
        {
            data = ReadAdvertised(kind, name, advertised);
            if (data != null)
                _verifiedContent[(kind, name)] = (advertised.Hash, data);
        }
        if (data == null)
        {
            World.Log($"{source} requested '{name}', which is missing or changed here", true);
            SendFileError(source, requestId, "missing on the host");
            return;
        }
        if (!_uploads.TryGetValue(source.Id, out var queue))
            _uploads[source.Id] = queue = new Queue<Upload>();
        if (queue.Count >= MaxQueuedUploads)
        {
            SendFileError(source, requestId, "too many requests");
            return;
        }
        queue.Enqueue(new Upload { Kind = kind, Name = name, RequestId = requestId, Data = data });
    }

    /// <summary>The bytes of an advertised file or package, only if they still match what was advertised.</summary>
    private byte[]? ReadAdvertised(ContentKind kind, string name, NetworkFileInfo info)
    {
        var content = Content;
        if (content == null)
            return null;
        bool Matches(byte[]? data) => data != null && data.LongLength == info.Size && NetworkFiles.Hash(data) == info.Hash;
        if (Matches(info.Data))
            return info.Data;
        var data = kind == ContentKind.File ? content.ReadFile("res://" + name) : content.ReadCache(info.Hash);
        if (Matches(data))
            return data;
        data = kind == ContentKind.File ? content.ReadCache(info.Hash) : content.ReadFile(name);
        return Matches(data) ? data : null;
    }

    private void SendFileError(Connection connection, uint requestId, string reason)
    {
        var w = Begin(MsgType.FileError);
        w.WriteVarUInt(requestId);
        w.WriteString(reason);
        SendTo(connection, w, NetFlags.Reliable);
    }

    /// <summary>Host: send queued downloads in chunks, at most <see cref="UploadBytesPerTick"/> per connection per tick.</summary>
    private void PumpUploads()
    {
        if (_uploads.Count == 0)
        {
            _verifiedContent.Clear();
            return;
        }
        bool finished = false;
        foreach (var (id, queue) in _uploads.ToList())
        {
            var connection = FindConnection(id);
            if (connection == null || connection.PeerId <= 1 || !_welcomed.Contains(id))
            {
                _uploads.Remove(id);
                finished = true;
                continue;
            }
            int budget = Math.Max(FileChunkSize, UploadBytesPerTick);
            while (budget > 0 && queue.Count > 0)
            {
                var upload = queue.Peek();
                int length = Math.Min(FileChunkSize, upload.Data.Length - upload.Offset);
                var w = Begin(MsgType.FileData);
                w.WriteVarUInt(upload.RequestId);
                w.WriteInt64(upload.Data.LongLength);
                w.WriteInt64(upload.Offset);
                w.WriteBytes(upload.Data.AsSpan(upload.Offset, length));
                SendTo(connection, w, NetFlags.Reliable);
                upload.Offset += length;
                budget -= length + 32;
                if (upload.Offset >= upload.Data.Length)
                {
                    queue.Dequeue();
                    finished = true;
                }
            }
            if (queue.Count == 0)
                _uploads.Remove(id);
        }
        if (finished && _verifiedContent.Count > 0)
        {
            var inUse = _uploads.Values.SelectMany(q => q).Select(u => (u.Kind, u.Name)).ToHashSet();
            foreach (var key in _verifiedContent.Keys.Where(k => !inUse.Contains(k)).ToList())
                _verifiedContent.Remove(key);
        }
    }

    // ---------------------------------------------------------------- client

    private sealed class Download
    {
        public uint Id;
        public ContentKind Kind;
        public string Name = "";
        public NetworkFileInfo Info;
        public byte[]? Buffer;
        public long Received;
    }

    private readonly Dictionary<uint, Download> _downloads = new();
    private readonly List<KeyValuePair<string, byte[]>> _filesToMount = new();
    private readonly List<(string Hash, string Name)> _packagesToMount = new();
    private readonly Dictionary<string, string> _mountedFiles = new(StringComparer.Ordinal);
    private uint _nextRequestId;
    private long _downloadTotal;
    private long _downloadDone;

    /// <summary>Whether a joining client is still installing the host's files and packages.</summary>
    private bool _joinContentPending;

    /// <summary>The host's scene, loaded once the content it may need is mounted.</summary>
    private string? _pendingScenePath;

    internal bool IsDownloadingContent => _downloads.Count > 0;

    internal float ContentDownloadProgress => _downloadTotal <= 0 ? 1f : (float)Math.Clamp((double)_downloadDone / _downloadTotal, 0, 1);

    /// <summary>Messages a client handles even while it holds the rest back for a download or scene load.</summary>
    private static bool IsImmediateClientMessage(byte type) =>
        (MsgType)type is MsgType.FileData or MsgType.FileError or MsgType.Kick or MsgType.Reject or MsgType.Challenge;

    private void OnContentTableChanged(string key)
    {
        // Live changes after joining; during the join the whole set is handled at TablesEnd.
        if (!IsHost && Phase == ClientPhase.Active && !_joinContentPending)
            SyncContent();
    }

    private void OnTablesEnd()
    {
        // The host picks the scene: only one that is part of this game, never one a download could add.
        if (!string.IsNullOrEmpty(_pendingScenePath) && _pendingScenePath != World.CurrentScenePath && !World.SceneExists(_pendingScenePath))
        {
            Shutdown($"The host's scene '{_pendingScenePath}' is not part of this game");
            return;
        }
        if (!CheckMounts())
            return;
        _joinContentPending = true;
        SyncContent();
    }

    // Server packages this client agreed to mount in this session.
    private readonly HashSet<string> _acceptedPackages = new(StringComparer.Ordinal);

    private bool AcceptsPackages(IEnumerable<string> names)
    {
        var missing = names.Where(n => !_acceptedPackages.Contains(n)).ToList();
        if (missing.Count == 0)
            return true;
        bool accepted = ServerPackages.AcceptFromHosts;
        if (!accepted && ServerPackages.Consent is { } consent)
        {
            try
            {
                accepted = consent(missing);
            }
            catch (Exception e)
            {
                World.Log($"ServerPackages.Consent threw: {e}", true);
            }
        }
        if (accepted)
            _acceptedPackages.UnionWith(missing);
        return accepted;
    }

    /// <summary>Client: find what the advertised files and packages need, request downloads and mount what is ready.</summary>
    private void SyncContent()
    {
        var files = GetTable(FilesTable).Entries;
        var packages = GetTable(PackagesTable).Entries;
        var content = Content;
        if (content == null)
        {
            if (packages.Count > 0)
            {
                Shutdown("The host requires server packages, which this engine cannot mount");
                return;
            }
            if (files.Count > 0)
                World.Log("The host sends network files, which this engine cannot mount", true);
            TryFinishContent();
            return;
        }

        if (packages.Count > 0 && !AcceptsPackages(packages.Keys))
        {
            Shutdown("The host requires server packages, which this game does not accept (ServerPackages.AcceptFromHosts)");
            return;
        }
        foreach (var (name, raw) in packages.ToList())
        {
            var info = NetworkFileInfo.Read(raw);
            if (content.IsPackageMounted(info.Hash) || IsPending(ContentKind.Package, name, info.Hash))
                continue;
            if (IsCached(content, info))
                _packagesToMount.Add((info.Hash, name));
            else if (!Request(ContentKind.Package, name, info))
                return;
        }

        foreach (var (path, raw) in files.ToList())
        {
            if (!NetworkFiles.IsLegalDownload(path))
            {
                World.Log($"Ignoring network file with an illegal path: {path}", true);
                continue;
            }
            var info = NetworkFileInfo.Read(raw);
            if ((_mountedFiles.TryGetValue(path, out var mounted) && mounted == info.Hash) || IsPending(ContentKind.File, path, info.Hash))
                continue;
            if (info.Data != null)
            {
                if (info.Data.LongLength == info.Size && NetworkFiles.Hash(info.Data) == info.Hash)
                    _filesToMount.Add(new(path, info.Data));
                else
                    World.Log($"Network file '{path}' does not match its hash", true);
                continue;
            }
            // Skip downloading files we already have (s&box LargeNetworkFiles.AddFileToFileSystem).
            var local = content.ReadFile("res://" + path);
            if (local != null && local.LongLength == info.Size && NetworkFiles.Hash(local) == info.Hash)
            {
                _mountedFiles[path] = info.Hash;
                continue;
            }
            if (content.ReadCache(info.Hash) is { } cached && cached.LongLength == info.Size && NetworkFiles.Hash(cached) == info.Hash)
                _filesToMount.Add(new(path, cached));
            else
                Request(ContentKind.File, path, info);
        }
        TryFinishContent();
    }

    private static bool IsCached(INetworkContent content, NetworkFileInfo info) =>
        content.ReadCache(info.Hash) is { } cached && cached.LongLength == info.Size && NetworkFiles.Hash(cached) == info.Hash;

    private bool IsPending(ContentKind kind, string name, string hash) =>
        _downloads.Values.Any(d => d.Kind == kind && d.Name == name && d.Info.Hash == hash) ||
        (kind == ContentKind.Package ? _packagesToMount.Any(p => p.Hash == hash) : _filesToMount.Any(f => f.Key == name));

    private bool Request(ContentKind kind, string name, NetworkFileInfo info)
    {
        if (info.Size < 0 || info.Size > MaxDownloadSize)
        {
            World.Log($"'{name}' is too large to download ({info.Size} bytes)", true);
            if (kind == ContentKind.Package)
            {
                Shutdown($"Server package '{name}' is too large to download");
                return false;
            }
            return true;
        }
        var download = new Download { Id = ++_nextRequestId, Kind = kind, Name = name, Info = info };
        _downloads[download.Id] = download;
        _downloadTotal += info.Size;
        var w = Begin(MsgType.FileRequest);
        w.WriteVarUInt(download.Id);
        w.WriteByte((byte)kind);
        w.WriteString(name);
        SendToHost(w, NetFlags.Reliable);
        return true;
    }

    private void OnFileData(NetReader r)
    {
        uint id = r.ReadVarUInt();
        long total = r.ReadInt64();
        long offset = r.ReadInt64();
        var chunk = r.ReadBytesSpan();
        if (!_downloads.TryGetValue(id, out var download))
            return;
        if (total != download.Info.Size || offset != download.Received || offset + chunk.Length > total)
        {
            FailDownload(download, "the host sent inconsistent data");
            return;
        }
        download.Buffer ??= new byte[total];
        chunk.CopyTo(download.Buffer.AsSpan((int)offset));
        download.Received += chunk.Length;
        _downloadDone += chunk.Length;
        if (download.Received < total)
            return;
        var data = download.Buffer;
        if (NetworkFiles.Hash(data) != download.Info.Hash)
        {
            FailDownload(download, "the download does not match its hash");
            return;
        }
        _downloads.Remove(id);
        Content?.WriteCache(download.Info.Hash, data);
        if (download.Kind == ContentKind.Package)
            _packagesToMount.Add((download.Info.Hash, download.Name));
        else
            _filesToMount.Add(new(download.Name, data));
        TryFinishContent();
    }

    private void OnFileError(NetReader r)
    {
        uint id = r.ReadVarUInt();
        string reason = r.ReadString() ?? "refused";
        if (_downloads.TryGetValue(id, out var download))
            FailDownload(download, "the host " + (reason == "not advertised" ? "no longer offers it" : "reported: " + reason));
    }

    private void FailDownload(Download download, string reason)
    {
        _downloads.Remove(download.Id);
        bool package = download.Kind == ContentKind.Package;
        World.Log($"Could not download {(package ? "server package" : "network file")} '{download.Name}': {reason}", true);
        // A joining client cannot play without a package (s&box disconnects too); a missing file is only reported.
        if (package && _joinContentPending)
        {
            Shutdown($"Failed to install server package '{download.Name}'");
            return;
        }
        TryFinishContent();
    }

    /// <summary>Once nothing is downloading: mount packages, then files, then finish joining.</summary>
    private void TryFinishContent()
    {
        if (_downloads.Count > 0 || !IsSessionActive)
            return;
        var content = Content;
        if (content != null)
        {
            foreach (var (hash, name) in _packagesToMount)
            {
                if (content.IsPackageMounted(hash) || content.MountPackage(hash, name))
                    continue;
                if (!_joinContentPending)
                {
                    World.Log($"Failed to mount server package '{name}'", true);
                    continue;
                }
                _packagesToMount.Clear();
                _filesToMount.Clear();
                Shutdown($"Failed to mount server package '{name}'");
                return;
            }
            if (_filesToMount.Count > 0)
            {
                content.MountFiles(_filesToMount.ToList());
                foreach (var (path, data) in _filesToMount)
                    _mountedFiles[path] = NetworkFiles.Hash(data);
            }
        }
        _packagesToMount.Clear();
        _filesToMount.Clear();
        _downloadTotal = _downloadDone = 0;

        if (!_joinContentPending)
            return;
        _joinContentPending = false;
        var scene = _pendingScenePath;
        _pendingScenePath = null;
        if (!string.IsNullOrEmpty(scene) && scene != World.CurrentScenePath)
            World.LoadScene(scene);
    }

    private void ResetContentTransfers()
    {
        _uploads.Clear();
        _verifiedContent.Clear();
        _downloads.Clear();
        _filesToMount.Clear();
        _packagesToMount.Clear();
        _downloadTotal = _downloadDone = 0;
        _joinContentPending = false;
        _pendingScenePath = null;
        _acceptedPackages.Clear();
    }
}
