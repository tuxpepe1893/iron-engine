using System.Text;

namespace Iron.Networking.Tests;

internal static partial class SessionTests
{
    public static void RunJoinAccessTests()
    {
        try
        {
            JoinAccessRules();
            PrivateLobbyNeedsInvite();
            PasswordsAndInvites();
            HandoffKeepsJoinAccess();
            HostLossKeepsJoinAccess();
            KickedPlayersLoseTheirInvites();
            KickedPlayersCannotRegisterInvitesOnTheWayOut();
            HostLossKeepsThePassword();
            PasswordVerifierGoesToSuccessorCandidatesOnly();
            AnInviteJoinerCannotClaimTheVerifier();
            ClientInvitesAreLimited();
        }
        finally
        {
            Networking.InviteAddress = null;
            Networking.Password = "";
        }
    }

    private static Machine HostWith(Lan lan, LobbyConfig config, string name = "host")
    {
        var machine = lan.Add(name);
        machine.Run(() => machine.System.StartHost(config));
        return machine;
    }

    private static Machine JoinWith(Lan lan, string name, string target = "loopback:7000", int migrationPort = -1)
    {
        var machine = lan.Add(name);
        machine.System.LocalMigrationPort = migrationPort;
        machine.Run(() => machine.System.StartClient(target));
        lan.Pump(0.3);
        return machine;
    }

    private static bool Joined(Machine machine) => machine.Ended.Count == 0 && machine.Run(() => Networking.IsActive);

    public static void JoinAccessRules()
    {
        Check(JoinAccess.CanJoin(LobbyPrivacy.Public, false, out var reason) && reason == null, "public lets anyone in");
        Check(!JoinAccess.CanJoin(LobbyPrivacy.Private, false, out reason) && reason == JoinAccess.PrivateDenial, "private needs an invite");
        Check(JoinAccess.CanJoin(LobbyPrivacy.Private, true, out _), "private lets players with an invite code in");
        Check(!JoinAccess.CanJoin((LobbyPrivacy)42, false, out reason) && reason == JoinAccess.PrivateDenial, "unknown privacy is treated as private");

        var access = new JoinAccess { Privacy = LobbyPrivacy.Private, Password = "pw" };
        var nonce = new byte[] { 1, 2, 3 };
        Check(access.HasPassword && access.CheckProof(JoinAccess.MakeProof("pw", access.PasswordSalt, nonce), nonce)
            && !access.CheckProof(JoinAccess.MakeProof("PW", access.PasswordSalt, nonce), nonce) && !access.CheckProof(Array.Empty<byte>(), nonce)
            && !access.CheckProof(JoinAccess.MakeProof("pw", access.PasswordSalt, nonce), new byte[] { 9 }), "password proofs answer one challenge");

        string token = JoinAccess.NewToken();
        Check(JoinAccess.IsWellFormedToken(token) && !JoinAccess.IsWellFormedToken("short") && !JoinAccess.IsWellFormedToken("bad token with spaces!!"), "invite code format");
        Check(access.InviteToken(token) && !access.InviteToken(token) && access.HasToken(token) && !access.HasToken(JoinAccess.NewToken()), "invite codes register once");
        Check(!access.InviteToken("not a code"), "malformed invite codes are not registered");
        access.ConsumeToken(token);
        Check(!access.HasToken(token), "a used invite code is gone");

        var other = Guid.NewGuid();
        for (int i = 0; i < JoinAccess.MaxInvited + 3; i++)
            access.InviteToken(JoinAccess.NewToken());
        Check(access.InviteTokens.Count == JoinAccess.MaxInvited, "a full invite list forgets the oldest code");
        access.InviteToken(token, other);
        access.ForgetSource(JoinAccess.HostSource);
        Check(access.HasToken(token), "forgetting the host's codes is ignored");
        access.ForgetSource(other);
        Check(!access.HasToken(token) && access.InviteTokens.Count == JoinAccess.MaxInvited, "a player's codes are forgotten with them");

        access.InviteToken(token, other);
        var w = new NetWriter();
        access.Write(w);
        var copy = new JoinAccess();
        copy.Read(new NetReader(w.ToArray()));
        Check(copy.Privacy == LobbyPrivacy.Private && copy.Password == "" && copy.PasswordVerifier == access.PasswordVerifier && copy.HasPassword && copy.HasToken(token) && copy.InviteTokens.Count == access.InviteTokens.Count,
            "join access round-trips (for host handoff)");
        copy.ForgetSource(other);
        Check(!copy.HasToken(token), "the sender of a code survives the round trip");

        Check(NetworkSystem.ParseInvite("loopback:7000#" + token) == ("loopback:7000", token), "invite strings split into target and code");
        Check(NetworkSystem.ParseInvite("ws://example.com:7000") == ("ws://example.com:7000", null), "plain targets have no code");
        Check(NetworkSystem.ParseInvite("1.2.3.4:7000#bad code") == ("1.2.3.4:7000", null), "malformed codes are dropped");
        Pass("join access: privacy rules, invite codes, password, handoff serialization");
    }

    public static void PrivateLobbyNeedsInvite()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Privacy = LobbyPrivacy.Private, Password = "pw" });
        Check(host.Run(() => Networking.Privacy) == LobbyPrivacy.Private, "the host knows its privacy");
        Networking.InviteAddress = "loopback:7000";
        try
        {
            var stranger = JoinWith(lan, "stranger");
            Check(!Joined(stranger) && stranger.Ended[0] == JoinAccess.PrivateDenial, "a joiner without an invite is refused from a private game");
            Networking.Password = "pw";
            var guesser = JoinWith(lan, "guesser");
            Networking.Password = "";
            Check(!Joined(guesser) && guesser.Ended[0] == JoinAccess.PrivateDenial, "the password does not open a private game");

            string? invite = host.Run(() => Networking.CreateInvite());
            Check(invite != null && invite.StartsWith("loopback:7000#", StringComparison.Ordinal), $"the host makes an invite string: {invite}");
            var a = JoinWith(lan, "alice", invite!);
            Check(Joined(a), "an invite code gets a player into a private, password protected game");
            Check(a.Run(() => Networking.Privacy) == LobbyPrivacy.Private, "clients see the lobby's privacy");
            var copy = JoinWith(lan, "copycat", invite!);
            Check(!Joined(copy) && copy.Ended[0] == JoinAccess.PrivateDenial, "an invite code works once");

            // A client's code is registered with the host before it is any good.
            string? fromClient = a.Run(() => Networking.CreateInvite());
            Check(fromClient != null && a.Run(() => Networking.InvitesPending), "a client's invite code waits for the host");
            lan.Pump(0.2);
            Check(!a.Run(() => Networking.InvitesPending), "the host acknowledges the code");
            var b = JoinWith(lan, "bob", fromClient!);
            Check(Joined(b), "a code made by a client works");

            Check(JoinWith(lan, "guess", "loopback:7000#" + JoinAccess.NewToken()) is var guess && !Joined(guess), "a made-up code is refused");
            Check(host.Run(() => Networking.CreateInvite()) is { } other && host.Run(() => Networking.GetInviteConnectString()) == "loopback:7000" && other != invite,
                "every invite has its own code; the connect string has none");
        }
        finally
        {
            Networking.InviteAddress = null;
        }
        Check(Networking.CreateInvite() == null && Networking.GetInviteConnectString() == null, "no invites without a session");
        Pass("private lobbies: only players with an invite code get in; the host and clients make one-use codes");
    }

    public static void PasswordsAndInvites()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Password = "secret" });
        Check(host.Run(() => host.System.GetTable(NetworkSystem.LobbyTable).GetString("$password")) == "1", "the lobby says it has a password");
        Networking.InviteAddress = "loopback:7000";
        try
        {
            Networking.Password = "nope";
            var wrong = JoinWith(lan, "wrong");
            Check(!Joined(wrong) && wrong.Ended[0] == "Wrong password." && Networking.Password == "", $"a wrong password is refused and forgotten: {string.Join(";", wrong.Ended)}");
            var invited = JoinWith(lan, "invited", host.Run(() => Networking.CreateInvite())!);
            Check(Joined(invited), "a player with an invite code needs no password");
            Networking.Password = "secret";
            var known = JoinWith(lan, "known");
            Networking.Password = "";
            Check(Joined(known), "the right password gets in");
            known.Run(() => known.System.Disconnect());
            lan.Pump(0.3);
            var back = JoinWith(lan, "back");
            Check(!Joined(back) && back.Ended[0] == "Wrong password.", "a player who left needs the password (or a new invite) again");

            // The dedicated server console changes the password for new joiners only.
            host.Run(() => host.System.SetPassword(""));
            Check(host.Run(() => host.System.GetTable(NetworkSystem.LobbyTable).GetString("$password")) == "0" && !host.System.Access.HasPassword, "clearing the password");
            var open = JoinWith(lan, "open");
            Check(Joined(open), "no password needed once cleared");
        }
        finally
        {
            Networking.InviteAddress = null;
        }
        Pass("passwords: wrong ones are refused and forgotten; invite codes skip them");
    }

    public static void HandoffKeepsJoinAccess()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Privacy = LobbyPrivacy.Private, Password = "pw" });
        Networking.InviteAddress = "loopback:7000";
        try
        {
            // Alice and bob give the password too, so they may take over (a player with only an invite code may not).
            Networking.Password = "pw";
            var a = JoinWith(lan, "alice", host.Run(() => Networking.CreateInvite())!);
            string carolCode = a.Run(() => Networking.CreateInvite())!;
            lan.Pump(0.2);
            var b = JoinWith(lan, "bob", host.Run(() => Networking.CreateInvite())!);
            Networking.Password = "";
            string daveCode = b.Run(() => Networking.CreateInvite())!;
            lan.Pump(0.2);
            Check(Joined(a) && Joined(b) && host.System.Access.HasToken(NetworkSystem.ParseInvite(carolCode).Token) && host.System.Access.HasToken(NetworkSystem.ParseInvite(daveCode).Token),
                "everyone is in and their codes are registered");

            host.Run(() => host.System.Disconnect());
            bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name) == "alice" && b.Run(() => Connection.All.Count) == 2, 20);
            if (!done) DumpLogs(lan);
            Check(done, "alice takes over and bob reconnects");
            var access = a.System.Access;
            Check(access.Privacy == LobbyPrivacy.Private && access.HasPassword && JoinAccess.MatchesVerifier(access.PasswordVerifier, "pw"), "the new host keeps the privacy and the password verifier");
            Check(b.Run(() => Networking.Privacy) == LobbyPrivacy.Private, "the new host republishes the privacy");
            var c = JoinWith(lan, "carol", carolCode);
            Check(Joined(c), "a code made before the handoff works on the new host");
            var d = JoinWith(lan, "dave", daveCode);
            Check(Joined(d), "so does a code made by another player");
            var e = JoinWith(lan, "eve");
            Check(!Joined(e) && e.Ended[0] == JoinAccess.PrivateDenial, "the new host still refuses strangers");
            var back = JoinWith(lan, "oldhost", a.Run(() => Networking.CreateInvite())!);
            Check(Joined(back), "the old host comes back with a new code");
        }
        finally
        {
            Networking.InviteAddress = null;
        }
        Pass("host handoff carries the join rules and invite codes to the new host");
    }

    public static void HostLossKeepsJoinAccess()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Privacy = LobbyPrivacy.Private, ShareAddressesForHostMigration = true });
        Networking.InviteAddress = "loopback:7000";
        try
        {
            var a = JoinWith(lan, "alice", host.Run(() => Networking.CreateInvite())!, migrationPort: 7001);
            var b = JoinWith(lan, "bob", host.Run(() => Networking.CreateInvite())!, migrationPort: 7002);
            Check(Joined(a) && Joined(b), "invited players are in");
            Crash(lan, host, notifyPeers: true);
            bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name) == "alice" && b.Run(() => Connection.All.Count) == 2, 10);
            if (!done) DumpLogs(lan);
            Check(done, "alice takes over the lost host's game and bob is still in it");
            Check(a.System.Access.Privacy == LobbyPrivacy.Private && b.Run(() => Networking.Privacy) == LobbyPrivacy.Private, "the successor keeps the privacy");
            var stranger = JoinWith(lan, "stranger", "loopback:7001");
            Check(!Joined(stranger) && stranger.Ended[0] == JoinAccess.PrivateDenial, "the successor still refuses strangers");
            Networking.InviteAddress = "loopback:7001";
            var carol = JoinWith(lan, "carol", a.Run(() => Networking.CreateInvite())!);
            Check(Joined(carol), "the successor makes invite codes of its own");
        }
        finally
        {
            Networking.InviteAddress = null;
        }
        Pass("after a lost host the successor keeps the privacy and the players in the game");
    }

    public static void KickedPlayersCannotRegisterInvitesOnTheWayOut()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Privacy = LobbyPrivacy.Private });
        Networking.InviteAddress = "loopback:7000";
        try
        {
            var raw = new RawPeer(lan);
            lan.Pump(0.1);
            raw.Hello("mallory", inviteToken: host.Run(() => JoinAccess.NewToken()));
            lan.Pump(0.1);
            Check(raw.WelcomedAs == Guid.Empty && raw.RejectedWith == JoinAccess.PrivateDenial, "a private lobby refuses an unknown invite code");

            string hostCode = host.Run(() => Networking.CreateInvite())!;
            var mallory = new RawPeer(lan);
            lan.Pump(0.1);
            mallory.Hello("mallory", inviteToken: hostCode.Substring(hostCode.IndexOf('#') + 1));
            lan.Pump(0.2);
            Check(mallory.WelcomedAs != Guid.Empty, $"mallory gets in with the host's invite code ({mallory.RejectedWith})");

            // The code goes out before the host's kick is handled, as on a transport that closes after a delay.
            string forged = JoinAccess.NewToken();
            var w = RawPeer.Message(MsgType.AllowJoin);
            w.WriteString(forged);
            mallory.Send(w);
            host.Run(() => Connection.All.First(c => c.Name == "mallory").Kick("griefing"));
            lan.Pump(0.3);
            Check(!host.System.Access.InviteTokens.Contains(forged), "an invite code sent as the player is kicked is not registered");
            var again = JoinWith(lan, "mallory2", "loopback:7000#" + forged);
            Check(!Joined(again) && again.Ended[0] == JoinAccess.PrivateDenial, $"the kicked player's late invite code gets nobody in: {string.Join(";", again.Ended)}");
        }
        finally
        {
            Networking.InviteAddress = null;
        }
        Pass("a kicked player cannot register invite codes while the kick is delivered");
    }

    public static void KickedPlayersLoseTheirInvites()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Privacy = LobbyPrivacy.Private });
        Networking.InviteAddress = "loopback:7000";
        try
        {
            string aliceCode = host.Run(() => Networking.CreateInvite())!;
            var a = JoinWith(lan, "alice", aliceCode);
            string carolCode = a.Run(() => Networking.CreateInvite())!;
            lan.Pump(0.2);
            string hostCode = host.Run(() => Networking.CreateInvite())!;
            Check(Joined(a) && host.System.Access.InviteTokens.Count == 2, "alice is in and has an invite code waiting");

            host.Run(() => Connection.All.First(c => c.Name == "alice").Kick("griefing"));
            lan.Pump(0.3);
            Check(a.Ended.Count == 1 && host.System.Access.InviteTokens.Count == 1, "a kicked player's invite codes are forgotten, the host's are not");
            var again = JoinWith(lan, "alice2", aliceCode);
            Check(!Joined(again) && again.Ended[0] == JoinAccess.PrivateDenial, $"a kicked player cannot come back with the invite they used: {string.Join(";", again.Ended)}");
            var carol = JoinWith(lan, "carol", carolCode);
            Check(!Joined(carol) && carol.Ended[0] == JoinAccess.PrivateDenial, "nor do the codes they made get anyone in");
            var bob = JoinWith(lan, "bob", hostCode);
            Check(Joined(bob), "the host's own codes still work");
        }
        finally
        {
            Networking.InviteAddress = null;
        }

        var lan2 = new Lan();
        var host2 = HostWith(lan2, new LobbyConfig { Port = 7000, Password = "pw" });
        Networking.Password = "pw";
        var b2 = JoinWith(lan2, "bob", "loopback:7000");
        Networking.Password = "";
        Check(Joined(b2), "bob is in with the password");
        host2.Run(() => Connection.All.First(c => c.Name == "bob").Kick("griefing"));
        lan2.Pump(0.3);
        var bobBack = JoinWith(lan2, "bob2", "loopback:7000");
        Check(!Joined(bobBack) && bobBack.Ended[0] == "Wrong password.", $"a kicked player needs the password again: {string.Join(";", bobBack.Ended)}");
        Pass("kicked players cannot return on an old invite code and their own codes are forgotten");
    }

    public static void HostLossKeepsThePassword()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Password = "pw", ShareAddressesForHostMigration = true });
        Networking.Password = "pw";
        var a = JoinWith(lan, "alice", migrationPort: 7001);
        var b = JoinWith(lan, "bob", migrationPort: 7002);
        Networking.Password = "";
        Check(Joined(a) && Joined(b), "alice and bob are in with the password");
        Check(a.System.TakeoverVerifier.Length > 0, "the player who can take over has the password's verifier");
        Crash(lan, host, notifyPeers: true);
        bool done = lan.PumpUntil(() => a.Run(() => Networking.IsHost) && b.Run(() => Connection.Host?.Name) == "alice" && b.Run(() => Connection.All.Count) == 2, 10);
        if (!done) DumpLogs(lan);
        Check(done, "alice takes over the lost host's game");
        Check(a.System.Access.HasPassword && a.System.Access.Password == "" && a.Run(() => a.System.GetTable(NetworkSystem.LobbyTable).GetString("$password")) == "1",
            "the successor still requires the password it never knew");
        var stranger = JoinWith(lan, "stranger", "loopback:7001");
        Check(!Joined(stranger) && stranger.Ended[0] == "Wrong password.", $"a joiner without the password is refused by the successor: {string.Join(";", stranger.Ended)}");
        Networking.Password = "pw";
        var known = JoinWith(lan, "known", "loopback:7001");
        Networking.Password = "";
        Check(Joined(known), "the right password still gets in");
        Pass("after a lost host, a successor that never knew the password still checks it");
    }

    public static void PasswordVerifierGoesToSuccessorCandidatesOnly()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Password = "pw", ShareAddressesForHostMigration = true });
        Networking.Password = "pw";
        var candidate = JoinWith(lan, "candidate", migrationPort: 7001);
        var player = JoinWith(lan, "player", migrationPort: 0);
        Networking.Password = "";
        string verifier = host.System.Access.PasswordVerifier;
        Check(verifier.Length > 0 && Joined(candidate) && Joined(player), "everyone is in");
        foreach (var machine in new[] { host, candidate, player })
            Check(machine.Run(() => machine.System.GetTable(NetworkSystem.LobbyTable).Entries.Keys.All(k => !k.Contains("verifier", StringComparison.Ordinal))), $"{machine.Name}: the lobby table every player receives carries no verifier");
        Check(candidate.System.TakeoverVerifier == verifier, "the player who can take over gets it, on its own");
        Check(player.System.TakeoverVerifier == "", "another player does not, so it cannot compute a join proof");

        host.Run(() => host.System.SetPassword("other"));
        lan.Pump(0.3);
        Check(candidate.System.TakeoverVerifier == host.System.Access.PasswordVerifier && candidate.System.TakeoverVerifier != verifier && player.System.TakeoverVerifier == "", "a new password reaches the same player");
        host.Run(() => host.System.SetPassword(""));
        lan.Pump(0.3);
        Check(candidate.System.TakeoverVerifier == "", "and clearing it clears the verifier");
        candidate.Run(() => candidate.System.Shutdown("test"));
        Check(candidate.System.TakeoverVerifier == "", "a player that leaves forgets it");

        // Without the lobby sharing addresses for host loss nobody can take over, so nobody needs it.
        var lan2 = new Lan();
        var host2 = HostWith(lan2, new LobbyConfig { Port = 7000, Password = "pw" });
        Networking.Password = "pw";
        var other = JoinWith(lan2, "other", migrationPort: 7001);
        Networking.Password = "";
        Check(Joined(other) && other.System.TakeoverVerifier == "", "a lobby that does not migrate after a host loss hands it to nobody");
        Pass("the password verifier is sent only to the players who can take over a lost host, not published to every player");
    }

    /// <summary>The migration port is the client's own claim: a player let in without the password cannot get the verifier with it.</summary>
    public static void AnInviteJoinerCannotClaimTheVerifier()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Privacy = LobbyPrivacy.Private, Password = "pw", ShareAddressesForHostMigration = true });
        Networking.InviteAddress = "loopback:7000";
        try
        {
            Networking.Password = "pw";
            var trusted = JoinWith(lan, "trusted", host.Run(() => Networking.CreateInvite())!, migrationPort: 7001);
            Networking.Password = "";
            var invited = JoinWith(lan, "invited", host.Run(() => Networking.CreateInvite())!, migrationPort: 7002);
            Check(Joined(trusted) && Joined(invited), "both are in");
            Check(trusted.System.TakeoverVerifier == host.System.Access.PasswordVerifier, "the player who gave the password can take over");
            Check(invited.System.TakeoverVerifier == "", "a player admitted with an invite code gets no verifier although it announced a port");
            Check(host.Run(() => Connection.All.First(c => c.Name == "invited").MigrationPort) == 0
                && invited.Run(() => Connection.All.First(c => c.Name == "invited").MigrationPort) == 0, "and is no successor candidate for anyone");
            Pass("a password lobby gives the verifier only to players who proved the password");
        }
        finally
        {
            Networking.InviteAddress = null;
            Networking.Password = "";
        }
    }

    public static void ClientInvitesAreLimited()
    {
        var lan = new Lan();
        var host = HostWith(lan, new LobbyConfig { Port = 7000, Privacy = LobbyPrivacy.Private });
        Networking.InviteAddress = "loopback:7000";
        try
        {
            string hostCode = JoinAccess.NewToken();
            host.Run(() => host.System.AllowJoinToken(hostCode));
            var a = JoinWith(lan, "alice", host.Run(() => Networking.CreateInvite())!);
            Check(Joined(a), "alice is in");
            a.Run(() =>
            {
                for (int i = 0; i < 600; i++)
                    Networking.CreateInvite();
            });
            lan.Pump(0.5);
            var access = host.System.Access;
            Check(access.HasToken(hostCode), "the host's own codes survive a flood");
            Check(access.InviteTokens.Count == 1 + JoinAccess.MaxInvitedPerSource, $"a player keeps only their newest invite codes: {access.InviteTokens.Count}");
            host.Run(() => Connection.All.First(c => c.Name == "alice").Kick("flooding"));
            lan.Pump(0.3);
            Check(access.InviteTokens.SequenceEqual(new[] { hostCode }), "a kicked player's codes are forgotten");

            var lan2 = new Lan();
            var host2 = HostWith(lan2, new LobbyConfig { Port = 7000, Password = "pw", ClientsCanInvite = false });
            Networking.Password = "pw";
            var b = JoinWith(lan2, "bob");
            Networking.Password = "";
            Check(Joined(b) && b.Run(() => Networking.CreateInvite()) == null, "players cannot make invite codes when the lobby says only the host invites");
            Check(!b.Run(() => Networking.InvitesPending), "and nothing waits for the host");
            // A client that ignores the rule is ignored by the host.
            b.Run(() => b.System.GetTable(NetworkSystem.LobbyTable).ApplySet("$client_invites", Encoding.UTF8.GetBytes("1")));
            string sneaky = JoinAccess.NewToken();
            b.Run(() => b.System.AllowJoinToken(sneaky));
            lan2.Pump(0.3);
            Check(!host2.System.Access.HasToken(sneaky) && !b.Run(() => Networking.InvitesPending), "the host ignores (and acknowledges) codes it does not allow");
            Check(host2.Run(() => Networking.CreateInvite()) != null, "the host still makes invite codes");
        }
        finally
        {
            Networking.InviteAddress = null;
        }
        Check(!DedicatedServerOptions.Parse(new[] { "--dedicated-server" }).Lobby.ClientsCanInvite
            && DedicatedServerOptions.Parse(new[] { "--dedicated-server", "--server-client-invites" }).Lobby.ClientsCanInvite
            && new LobbyConfig().ClientsCanInvite, "dedicated servers only let players invite with --server-client-invites");
        Pass("players' invite codes are capped per player, kept apart from the host's, dropped on kick, and can be turned off");
    }
}
