// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/JoinAccess.cs
// Adapted to Iron Engine: there are no platform accounts, so a player gets into a private game with an invite code (a
// one-use token any player can register with the host), instead of being invited as a lobby member.

using System.Security.Cryptography;
using System.Text;

namespace Iron.Networking;

/// <summary>
/// Who the host lets into a private or password protected game. Anyone who knows the address can connect, so the
/// host checks every joiner against this.
/// </summary>
internal sealed class JoinAccess
{
    /// <summary>
    /// Enough for every invite code a game will realistically send. Past this the oldest code is forgotten. The host's
    /// own codes and the ones players in the game send are counted apart, so players cannot push the host's out.
    /// </summary>
    internal const int MaxInvited = 512;

    /// <summary>How many invite codes one player in the game can have waiting at once.</summary>
    internal const int MaxInvitedPerSource = 32;

    /// <summary>What a joiner with the wrong password is told. Their client knows it, so it can forget the password it sent.</summary>
    internal const string BadPasswordReason = "Bad password";

    internal const string PrivateDenial = "This game is private. You need an invite from someone in it to join.";

    /// <summary>The source of the host's own invite codes (players' codes carry their connection id).</summary>
    internal static readonly Guid HostSource = Guid.Empty;

    // PBKDF2 for the password verifier other players keep in case they have to take over as host.
    private const int VerifierSaltBytes = 16;
    private const int VerifierHashBytes = 32;
    private const int VerifierIterations = 10_000;

    public LobbyPrivacy Privacy { get; set; }

    private string _password = "";
    private string _verifier = "";

    /// <summary>
    /// What a joiner without an invite code has to give to get in. Empty for none, or when only
    /// <see cref="PasswordVerifier"/> is known (a
    /// successor that took over a lost host without knowing the password itself).
    /// </summary>
    public string Password
    {
        get => _password;
        set
        {
            _password = value ?? "";
            _verifier = _password.Length > 0 ? MakeVerifier(_password) : "";
        }
    }

    /// <summary>
    /// A salted hash of the password, published to the players in the game so a successor can still check joiners
    /// after the host is lost. Empty without a password.
    /// </summary>
    public string PasswordVerifier => _verifier;

    public bool HasPassword => _password.Length > 0 || _verifier.Length > 0;

    // Oldest first, so a full list forgets the stalest code. Each entry remembers who sent it.
    private readonly List<(string Token, Guid Source)> _tokens = new();

    public IReadOnlyList<string> InviteTokens => _tokens.Select(e => e.Token).ToList();

    /// <summary>Someone in the game made an invite code. Returns false if it was already known.</summary>
    public bool InviteToken(string token, Guid source = default)
    {
        if (!IsWellFormedToken(token) || _tokens.Any(e => e.Token == token))
            return false;
        // Forget the oldest code from the same group when it is full: a player has MaxInvitedPerSource of their own,
        // all players together MaxInvited, and the host another MaxInvited.
        if (source != HostSource && _tokens.Count(e => e.Source == source) >= MaxInvitedPerSource)
            _tokens.RemoveAt(_tokens.FindIndex(e => e.Source == source));
        bool fromHost = source == HostSource;
        if (_tokens.Count(e => (e.Source == HostSource) == fromHost) >= MaxInvited)
            _tokens.RemoveAt(_tokens.FindIndex(e => (e.Source == HostSource) == fromHost));
        _tokens.Add((token, source));
        return true;
    }

    /// <summary>Whether an invite code is waiting to be used.</summary>
    public bool HasToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return false;
        var given = Encoding.UTF8.GetBytes(token);
        bool found = false;
        foreach (var known in _tokens)
            found |= CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(known.Token), given);
        return found;
    }

    /// <summary>An invite code was used; it lets nobody else in.</summary>
    public void ConsumeToken(string? token)
    {
        if (!string.IsNullOrEmpty(token))
            _tokens.RemoveAll(e => e.Token == token);
    }

    /// <summary>Forget the invite codes a player sent (they were kicked).</summary>
    public void ForgetSource(Guid source)
    {
        if (source == HostSource)
            return;
        _tokens.RemoveAll(e => e.Source == source);
    }

    /// <summary>Start with these rules and no invite codes (a successor of a lost host never saw them).</summary>
    public void Load(LobbyPrivacy privacy, string password)
    {
        Privacy = privacy;
        Password = password;
        _tokens.Clear();
    }

    /// <summary>Take over another host's rules as they are, with who sent each invite code.</summary>
    public void CopyFrom(JoinAccess other)
    {
        Privacy = other.Privacy;
        _password = other._password;
        _verifier = other._verifier;
        _tokens.Clear();
        _tokens.AddRange(other._tokens);
    }

    /// <summary>
    /// Require the password whose <see cref="PasswordVerifier"/> this is, without knowing the password itself.
    /// Returns false (and changes nothing) when the verifier is malformed.
    /// </summary>
    public bool LoadVerifier(string? verifier)
    {
        if (!TryDecodeVerifier(verifier, out _, out _))
            return false;
        _password = "";
        _verifier = verifier!;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="proof"/> answers the challenge <paramref name="nonce"/> for this password. The check
    /// only needs the verifier, so a successor that never knew the password can do it too.
    /// </summary>
    public bool CheckProof(byte[] proof, byte[] nonce)
    {
        if (!HasPassword)
            return true;
        if (!TryDecodeVerifier(_verifier, out _, out var hash))
            return false;
        return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(hash, nonce), proof);
    }

    /// <summary>The salt a joiner derives its proof key with (see <see cref="MakeProof"/>). Empty without a password.</summary>
    public byte[] PasswordSalt => TryDecodeVerifier(_verifier, out var salt, out _) ? salt : Array.Empty<byte>();

    /// <summary>
    /// A joiner's answer to the host's challenge: an HMAC of <paramref name="nonce"/> keyed with the password's hash
    /// (the part of the verifier that is not the salt). The password does not cross the wire. The proof is good for
    /// one nonce, but whoever has the verifier (every player in the game does) can make it without the password.
    /// </summary>
    internal static byte[] MakeProof(string? password, byte[] salt, byte[] nonce) =>
        HMACSHA256.HashData(Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? ""), salt, VerifierIterations, HashAlgorithmName.SHA256, VerifierHashBytes), nonce);

    /// <summary>Random bytes of a challenge.</summary>
    internal const int NonceBytes = 16;

    /// <summary>Whether <paramref name="password"/> is the one <paramref name="verifier"/> was made from.</summary>
    internal static bool MatchesVerifier(string? verifier, string? password)
    {
        if (!TryDecodeVerifier(verifier, out var salt, out var hash))
            return false;
        var derived = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? ""), salt, VerifierIterations, HashAlgorithmName.SHA256, VerifierHashBytes);
        return CryptographicOperations.FixedTimeEquals(derived, hash);
    }

    private static string MakeVerifier(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(VerifierSaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, VerifierIterations, HashAlgorithmName.SHA256, VerifierHashBytes);
        return Convert.ToBase64String(salt.Concat(hash).ToArray());
    }

    private static bool TryDecodeVerifier(string? verifier, out byte[] salt, out byte[] hash)
    {
        salt = hash = Array.Empty<byte>();
        if (string.IsNullOrEmpty(verifier))
            return false;
        var bytes = new byte[VerifierSaltBytes + VerifierHashBytes];
        if (!Convert.TryFromBase64String(verifier, bytes, out int written) || written != bytes.Length)
            return false;
        salt = bytes[..VerifierSaltBytes];
        hash = bytes[VerifierSaltBytes..];
        return true;
    }

    /// <summary>Can a player with these credentials join? Returns the reason to show them if not.</summary>
    internal static bool CanJoin(LobbyPrivacy privacy, bool hasInvite, out string? denialReason)
    {
        denialReason = null;
        if (privacy == LobbyPrivacy.Public || hasInvite)
            return true;
        // Private, or anything we don't understand
        denialReason = PrivateDenial;
        return false;
    }

    /// <summary>A fresh invite code: 128 random bits, URL safe.</summary>
    internal static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static bool IsWellFormedToken(string? token) =>
        token is { Length: >= 16 and <= 64 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal void Write(NetWriter w)
    {
        w.WriteByte((byte)Privacy);
        w.WriteString(_password);
        w.WriteString(_verifier);
        w.WriteVarUInt((uint)_tokens.Count);
        foreach (var (token, source) in _tokens)
        {
            w.WriteString(token);
            w.WriteGuid(source);
        }
    }

    internal void Read(NetReader r)
    {
        Privacy = (LobbyPrivacy)r.ReadByte();
        Password = r.ReadString() ?? "";
        string verifier = r.ReadString() ?? "";
        if (_password.Length == 0)
            LoadVerifier(verifier);
        _tokens.Clear();
        uint count = r.ReadVarUInt();
        for (uint i = 0; i < count; i++)
        {
            string token = r.ReadString() ?? "";
            InviteToken(token, r.ReadGuid());
        }
    }
}
