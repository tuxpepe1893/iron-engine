// Lobby discovery beyond the LAN: filters, and a client for a small HTTP directory (reference server:
// misc/iron/lobby_directory.py). Modelled on the queries of Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/Networking.LobbyQuery.cs (QueryLobbies by game, by game and map, by filters)
// Adapted to Iron Engine: there is no platform lobby service, so lobbies are listed by a directory the game's developer
// runs, which any lobby host can register with.

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Iron.Networking;

/// <summary>
/// Which lobbies <see cref="Networking.QueryLobbies(LobbyFilter, float)"/> returns. Every condition that is set must hold.
/// </summary>
public sealed class LobbyFilter
{
    /// <summary>Only lobbies of this game (<see cref="LobbyConfig.Game"/>); <c>null</c> for any.</summary>
    public string? Game { get; set; }

    /// <summary>Only lobbies playing this map (<see cref="LobbyInformation.Map"/>, case-insensitive); <c>null</c> for any.</summary>
    public string? Map { get; set; }

    /// <summary>Only lobbies whose lobby data has these keys with these values (<see cref="LobbyConfig.Data"/>).</summary>
    public Dictionary<string, string> Data { get; } = new();

    /// <summary>Leave out lobbies that have no free slot.</summary>
    public bool HideFull { get; set; }

    /// <summary>Leave out lobbies that need a password.</summary>
    public bool HidePasswordProtected { get; set; }

    /// <summary>Whether <paramref name="lobby"/> passes every condition.</summary>
    public bool Matches(LobbyInformation lobby)
    {
        ArgumentNullException.ThrowIfNull(lobby);
        if (Game != null && !string.Equals(lobby.Game, Game, StringComparison.Ordinal))
            return false;
        if (Map != null && !string.Equals(lobby.Map, Map, StringComparison.OrdinalIgnoreCase))
            return false;
        if (HideFull && lobby.IsFull)
            return false;
        if (HidePasswordProtected && lobby.HasPassword)
            return false;
        foreach (var (key, value) in Data)
            if (!lobby.Data.TryGetValue(key, out var actual) || actual != value)
                return false;
        return true;
    }
}

/// <summary>
/// A client of a lobby directory: an HTTP service that lists lobbies (see <c>misc/iron/lobby_directory.py</c> for the
/// protocol and a reference server). Hosts register with it automatically when <see cref="Networking.LobbyDirectory"/>
/// is set; use this class directly to build your own server browser against a directory.
/// </summary>
/// <remarks>
/// Everything a directory returns is untrusted: names, maps and data are cut to a safe length and stripped of control
/// characters, at most <see cref="MaxLobbies"/> lobbies are read, and a reply over 1 MB is refused.
/// </remarks>
public sealed class LobbyDirectoryClient : IDisposable
{
    /// <summary>Most lobbies read from one reply.</summary>
    public const int MaxLobbies = 500;

    private const int MaxTextLength = 128;
    private const int MaxDataEntries = 16;

    private readonly HttpClient _http;
    private readonly Uri _root;

    /// <summary>Talk to the directory at <paramref name="url"/> (<c>http://host:port</c> or <c>https://host</c>).</summary>
    public LobbyDirectoryClient(string url, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var root) || root.Scheme is not ("http" or "https"))
            throw new ArgumentException($"'{url}' is not an http or https URL", nameof(url));
        _root = new Uri(root.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.MaxResponseContentBufferSize = 1 << 20;
    }

    /// <summary>List the lobbies that pass <paramref name="filter"/> (the directory filters too, so a reply stays small).</summary>
    public async Task<IReadOnlyList<LobbyInformation>> QueryAsync(LobbyFilter? filter, float timeoutSeconds, CancellationToken cancellation = default)
    {
        var query = new List<string> { $"limit={MaxLobbies}" };
        if (filter?.Game != null)
            query.Add("game=" + Uri.EscapeDataString(filter.Game));
        if (filter?.Map != null)
            query.Add("map=" + Uri.EscapeDataString(filter.Map));
        if (filter?.HideFull == true)
            query.Add("hide_full=1");
        if (filter?.HidePasswordProtected == true)
            query.Add("hide_password=1");
        if (filter != null)
            foreach (var (key, value) in filter.Data)
                query.Add($"data.{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value)}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(0.1f, timeoutSeconds)));
        using var response = await _http.GetAsync(new Uri(_root, "lobbies?" + string.Join('&', query)), timeout.Token).ConfigureAwait(false);
        await Ensure(response, timeout.Token).ConfigureAwait(false);
        var reply = await response.Content.ReadFromJsonAsync<LobbiesReply>(timeout.Token).ConfigureAwait(false);
        var lobbies = new List<LobbyInformation>();
        foreach (var entry in reply?.Lobbies?.Take(MaxLobbies) ?? Enumerable.Empty<Entry>())
            if (ToLobby(entry) is { } lobby && (filter == null || filter.Matches(lobby)))
                lobbies.Add(lobby);
        return lobbies;
    }

    /// <summary>List a lobby. The directory takes the host's address from the connection, so it can only list the caller.</summary>
    public async Task<LobbyRegistration> RegisterAsync(LobbyListing listing, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_root, "lobbies")) { Content = Body(listing) };
        using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        await Ensure(response, cancellation).ConfigureAwait(false);
        var reply = await response.Content.ReadFromJsonAsync<RegisterReply>(cancellation).ConfigureAwait(false)
            ?? throw new InvalidDataException("The lobby directory sent an empty reply");
        if (string.IsNullOrEmpty(reply.Id) || string.IsNullOrEmpty(reply.Token) || reply.Ttl <= 0)
            throw new InvalidDataException("The lobby directory sent an incomplete registration");
        return new LobbyRegistration(reply.Id, reply.Token, reply.Ttl);
    }

    /// <summary>Tell the directory the lobby is still there, with its current numbers. A lobby that stays silent for <see cref="LobbyRegistration.Ttl"/> seconds is dropped.</summary>
    public async Task UpdateAsync(LobbyRegistration registration, LobbyListing listing, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(_root, "lobbies/" + registration.Id)) { Content = Body(listing) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", registration.Token);
        using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        await Ensure(response, cancellation).ConfigureAwait(false);
    }

    /// <summary>Take the lobby off the list.</summary>
    public async Task RemoveAsync(LobbyRegistration registration, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, new Uri(_root, "lobbies/" + registration.Id));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", registration.Token);
        using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
        await Ensure(response, cancellation).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <summary>The JSON body with a known length (the reference server does not read chunked bodies).</summary>
    private static ByteArrayContent Body(LobbyListing listing)
    {
        var content = new ByteArrayContent(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Entry.From(listing)));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    /// <summary>Throws with the reason the directory gave when it refused a request.</summary>
    private static async Task Ensure(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.IsSuccessStatusCode)
            return;
        string reason = "";
        try
        {
            reason = (await response.Content.ReadFromJsonAsync<ErrorReply>(cancellation).ConfigureAwait(false))?.Error ?? "";
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
        {
        }
        throw new HttpRequestException($"The lobby directory answered {(int)response.StatusCode}{(reason.Length > 0 ? ": " + Clean(reason, 200) : "")}", null, response.StatusCode);
    }

    private sealed class ErrorReply
    {
        [JsonPropertyName("error")] public string? Error { get; set; }
    }

    private static string Clean(string? text, int max = MaxTextLength)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        var chars = text.Where(c => !char.IsControl(c) && c is not ('​' or '‎' or '‏') && !(c >= '‪' && c <= '‮') && !(c >= '⁦' && c <= '⁩')).Take(max).ToArray();
        // Do not leave half of a surrogate pair at the cut.
        return new string(chars.Length > 0 && char.IsHighSurrogate(chars[^1]) ? chars[..^1] : chars);
    }

    private static LobbyInformation? ToLobby(Entry entry)
    {
        string address = Clean(entry.Address, 255);
        if (address.Length == 0 || entry.Port is < 1 or > 65535 || !Enum.IsDefined((NetworkTransportKind)entry.Transport))
            return null;
        var data = new Dictionary<string, string>();
        foreach (var (key, value) in (entry.Data ?? new()).Take(MaxDataEntries))
            if (Clean(key, 64) is { Length: > 0 } cleaned)
                data[cleaned] = Clean(value);
        return new LobbyInformation(Clean(entry.Name, 64), address, entry.Port, Math.Max(0, entry.Members), Math.Max(0, entry.MaxMembers), Clean(entry.Map), entry.Password, data)
        {
            Transport = (NetworkTransportKind)entry.Transport,
            Encrypted = entry.Encrypted,
            Game = Clean(entry.Game),
        };
    }

    private sealed class LobbiesReply
    {
        [JsonPropertyName("lobbies")] public List<Entry>? Lobbies { get; set; }
    }

    private sealed class RegisterReply
    {
        [JsonPropertyName("id")] public string? Id { get; set; }
        [JsonPropertyName("token")] public string? Token { get; set; }
        [JsonPropertyName("ttl")] public double Ttl { get; set; }
    }

    private sealed class Entry
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("address")] public string? Address { get; set; }
        [JsonPropertyName("port")] public int Port { get; set; }
        [JsonPropertyName("members")] public int Members { get; set; }
        [JsonPropertyName("max_members")] public int MaxMembers { get; set; }
        [JsonPropertyName("map")] public string? Map { get; set; }
        [JsonPropertyName("game")] public string? Game { get; set; }
        [JsonPropertyName("password")] public bool Password { get; set; }
        [JsonPropertyName("transport")] public int Transport { get; set; }
        [JsonPropertyName("encrypted")] public bool Encrypted { get; set; }
        [JsonPropertyName("data")] public Dictionary<string, string>? Data { get; set; }

        public static Entry From(LobbyListing listing) => new()
        {
            Name = listing.Name,
            Port = listing.Port,
            Members = listing.Members,
            MaxMembers = listing.MaxMembers,
            Map = listing.Map,
            Game = listing.Game,
            Password = listing.HasPassword,
            Transport = (int)listing.Transport,
            Encrypted = listing.Encrypted,
            Data = listing.Data,
        };
    }
}

/// <summary>What a host tells a lobby directory about its lobby.</summary>
public sealed record LobbyListing(string Name, int Port, int Members, int MaxMembers, string Map, string Game, bool HasPassword, NetworkTransportKind Transport, bool Encrypted, Dictionary<string, string> Data);

/// <summary>A lobby's entry in a directory. <see cref="Token"/> proves it is the host; <see cref="Ttl"/> is how many seconds the entry lives without an update.</summary>
public sealed record LobbyRegistration(string Id, string Token, double Ttl);

/// <summary>Keeps one lobby listed: registers it, refreshes it a few times per <see cref="LobbyRegistration.Ttl"/> and removes it.</summary>
internal sealed class DirectoryPublisher : IDisposable
{
    private readonly LobbyDirectoryClient _client;
    private readonly Func<LobbyListing?> _snapshot;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private LobbyRegistration? _registration;
    private bool _busy;
    private bool _disposed;
    private double _next;
    private double _ticked;
    private double _interval = 10;

    public DirectoryPublisher(string url, Func<LobbyListing?> snapshot, Action<string> log)
    {
        _client = new LobbyDirectoryClient(url);
        _snapshot = snapshot;
        _log = log;
    }

    /// <summary>The lobby is listed (a registration came back and was not lost since).</summary>
    public bool IsListed { get { lock (_gate) return _registration != null; } }

    /// <summary>Register, or refresh when a third of the entry's lifetime has passed. Call every frame with a monotonic clock in seconds.</summary>
    public void Tick(double now)
    {
        LobbyRegistration? registration;
        lock (_gate)
        {
            if (_busy || _disposed || now < _next)
                return;
            registration = _registration;
        }
        var listing = _snapshot();
        if (listing == null)
            return;
        lock (_gate)
        {
            _busy = true;
            _ticked = now;
            _next = now + _interval;
        }
        _ = Publish(registration, listing);
    }

    private async Task Publish(LobbyRegistration? registration, LobbyListing listing)
    {
        try
        {
            if (registration == null)
            {
                registration = await _client.RegisterAsync(listing).ConfigureAwait(false);
                lock (_gate)
                {
                    if (!_disposed)
                    {
                        _registration = registration;
                        // Refresh three times per lifetime; the first refresh counts from the registration.
                        _interval = registration.Ttl / 3;
                        _next = _ticked + _interval;
                        return;
                    }
                }
                // Disposed while the registration was in flight: take the entry off again.
                await _client.RemoveAsync(registration).ConfigureAwait(false);
            }
            else
                await _client.UpdateAsync(registration, listing).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            _log($"Lobby directory: {e.Message}");
            // The directory no longer knows the entry (it expired or the directory restarted): list the lobby again.
            if (e is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Unauthorized })
                lock (_gate)
                    _registration = null;
        }
        catch (ObjectDisposedException)
        {
            // Disposed under the request: the publisher is gone, nothing is left to report.
        }
        finally
        {
            bool dispose;
            lock (_gate)
            {
                _busy = false;
                dispose = _disposed && _registration == null;
            }
            if (dispose)
                _client.Dispose();
        }
    }

    /// <summary>Take the lobby off the list and stop.</summary>
    public void Dispose()
    {
        LobbyRegistration? registration;
        bool busy;
        lock (_gate)
        {
            _disposed = true;
            registration = _registration;
            _registration = null;
            busy = _busy;
        }
        if (registration != null)
            _ = _client.RemoveAsync(registration).ContinueWith(_ => _client.Dispose(), TaskScheduler.Default);
        else if (!busy)
            _client.Dispose();
        // Otherwise the request in flight removes what it registers and disposes the client when it ends.
    }
}
