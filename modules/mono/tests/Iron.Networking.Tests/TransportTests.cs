using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Engine-free parts of the transports: WebRTC signaling messages and connect targets.</summary>
internal static class TransportTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    public static void RunAll()
    {
        WebRtcSignalsRoundTrip();
        WebRtcTargets();
        LobbyConnectTargets();
    }

    public static void WebRtcSignalsRoundTrip()
    {
        var join = WebRtcSignal.Parse(WebRtcSignal.Join(123456));
        Check(join.Kind == WebRtcSignal.Kind.Join && join.PeerId == 123456, "join round trip");
        var reject = WebRtcSignal.Parse(WebRtcSignal.Reject("Peer id already in use"));
        Check(reject.Kind == WebRtcSignal.Kind.Reject && reject.Reason == "Peer id already in use", "reject round trip");
        const string sdp = "v=0\r\no=- 46117 2 IN IP4 127.0.0.1\r\ns=-\r\na=group:BUNDLE 0\r\n";
        var offer = WebRtcSignal.Parse(WebRtcSignal.Description("offer", sdp));
        Check(offer.Kind == WebRtcSignal.Kind.Description && offer.Type == "offer" && offer.Sdp == sdp, "multi-line SDP survives");
        var candidate = WebRtcSignal.Parse(WebRtcSignal.Candidate("0", 2, "candidate:1 1 UDP 2122260223 192.168.1.5 50000 typ host"));
        Check(candidate.Kind == WebRtcSignal.Kind.Candidate && candidate.Media == "0" && candidate.Index == 2 && candidate.Name.EndsWith("typ host", StringComparison.Ordinal), "candidate round trip");

        foreach (var malformed in new[] { "", "join", "join\nx", "join\n1", "sdp\nrollback\nx", "sdp\noffer", "ice\n0\nzero\nname", "ice\n0", "hello\nworld" })
            Check(WebRtcSignal.Parse(malformed).Kind == WebRtcSignal.Kind.Invalid, $"malformed message accepted: {malformed.Replace("\n", "\\n")}");
        Console.WriteLine("PASS WebRTC signaling messages round-trip and malformed ones are rejected");
    }

    public static void WebRtcTargets()
    {
        Check(WebRtcSignal.IsWebRtcTarget("webrtc://example.org:4000"), "webrtc target");
        Check(WebRtcSignal.IsWebRtcTarget("WEBRTCS://example.org"), "webrtcs target");
        Check(!WebRtcSignal.IsWebRtcTarget("ws://example.org"), "ws is not webrtc");
        Check(!WebRtcSignal.IsWebRtcTarget("127.0.0.1:27015"), "enet is not webrtc");
        Check(WebRtcSignal.SignalingUrl("webrtc://127.0.0.1:4000") == "ws://127.0.0.1:4000", "plain signaling url");
        Check(WebRtcSignal.SignalingUrl("webrtcs://lobby.example.org:443/room/7") == "wss://lobby.example.org:443/room/7", "secure signaling url keeps the path");
        Check(WebRtcSignal.SignalingUrl("webrtc://example.org") == $"ws://example.org:{LobbyConfig.DefaultPort}", "default port");
        Check(WebRtcSignal.SignalingUrl("webrtc://[::1]") == $"ws://[::1]:{LobbyConfig.DefaultPort}", "IPv6 without a port");
        Check(WebRtcSignal.SignalingUrl("webrtc://[::1]:5000") == "ws://[::1]:5000", "IPv6 with a port");
        bool threw = false;
        try
        {
            WebRtcSignal.SignalingUrl("ws://example.org");
        }
        catch (ArgumentException)
        {
            threw = true;
        }
        Check(threw, "non-WebRTC target must be refused");
        Console.WriteLine("PASS WebRTC targets map to signaling URLs");
    }

    public static void LobbyConnectTargets()
    {
        var data = new Dictionary<string, string>();
        var enet = new LobbyInformation("a", "10.0.0.2", 27015, 1, 8, "", false, data);
        Check(enet.ConnectTarget == "10.0.0.2:27015", "ENet target");
        Check((enet with { Transport = NetworkTransportKind.WebSocket }).ConnectTarget == "ws://10.0.0.2:27015", "WebSocket target");
        Check((enet with { Transport = NetworkTransportKind.WebRTC }).ConnectTarget == "webrtc://10.0.0.2:27015", "WebRTC target");
        Check((enet with { Address = "fe80::1" }).ConnectTarget == "[fe80::1]:27015", "IPv6 target");
        Console.WriteLine("PASS lobby query results build a connect target for their transport");
    }
}
