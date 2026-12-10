using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Iron.Networking;

/// <summary>
/// Two-process voice chat test (roles <c>vhost</c> and <c>vclient</c>). Voice is captured from tones played into an
/// <see cref="AudioEffectCapture"/> bus, encoded, sent through the host and decoded and played on the other side,
/// which checks the pitch and level of what it hears. Prints <c>NET_OK role check</c> lines.
/// </summary>
public partial class VoiceTest : Node
{
    public string Role = "vhost";
    public int Port;
    public NetworkTransportKind Transport;

    private readonly HashSet<string> _done = new();
    private readonly Dictionary<string, List<float>> _heard = new();
    private IronVoice? _voice;
    private Node3D? _speakerNode;
    private VoiceTalker? _talker;
    private MeshInstance3D? _face;
    private double _elapsed;
    private double _quitAt = -1;
    private bool _failed;

    /// <summary>A looping one-second mono tone (a whole number of cycles, so the loop is seamless).</summary>
    public static AudioStreamWav Tone(int frequency, float amplitude)
    {
        const int rate = 48000;
        var data = new byte[rate * 2];
        for (int i = 0; i < rate; i++)
        {
            short s = (short)(amplitude * 32767 * MathF.Sin(2 * MathF.PI * frequency * i / rate));
            data[i * 2] = (byte)s;
            data[i * 2 + 1] = (byte)(s >> 8);
        }
        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = rate,
            Stereo = false,
            LoopMode = AudioStreamWav.LoopModeEnum.Forward,
            LoopBegin = 0,
            LoopEnd = rate,
            Data = data,
        };
    }

    /// <summary>A triangle with a "mouth_open" blend shape, for the lip-sync check.</summary>
    private static ArrayMesh FaceMesh()
    {
        var mesh = new ArrayMesh();
        mesh.AddBlendShape("mouth_open");
        var vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0) };
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        var shape = new Godot.Collections.Array();
        shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex] = new[] { new Vector3(0, -1, 0), new Vector3(1, -1, 0), new Vector3(0, 0, 0) };
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, new Godot.Collections.Array<Godot.Collections.Array> { shape });
        return mesh;
    }

    private static void Print(string line)
    {
        GD.Print(line);
        Console.Out.Flush();
    }

    private void Ok(string check)
    {
        if (_done.Add(check))
            Print($"NET_OK {Role} {check}");
    }

    private void Fail(string reason)
    {
        if (_failed)
            return;
        _failed = true;
        Print($"NET_FAIL {Role} {reason}");
        _quitAt = _elapsed + 0.2;
    }

    private void Finish()
    {
        if (_quitAt >= 0)
            return;
        Print($"NET_DONE {Role}");
        _quitAt = _elapsed + 0.5;
    }

    /// <summary>Frequency of a sine from its upward zero crossings.</summary>
    private static double Frequency(IReadOnlyList<float> samples, int rate)
    {
        int first = -1, last = -1, crossings = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            if (samples[i - 1] < 0 && samples[i] >= 0)
            {
                if (first < 0)
                    first = i;
                last = i;
                crossings++;
            }
        }
        return crossings < 2 ? 0 : (crossings - 1) * (double)rate / (last - first);
    }

    /// <summary>Whether the last half second of <paramref name="samples"/> is a tone of <paramref name="frequency"/> Hz at about <paramref name="amplitude"/>.</summary>
    private static bool IsTone(List<float> samples, int frequency, float amplitude, out string measured)
    {
        var tail = samples.Skip(Math.Max(0, samples.Count - 8000)).ToList();
        double f = Frequency(tail, 16000);
        float peak = tail.Count == 0 ? 0 : tail.Max(MathF.Abs);
        measured = $"{f:F1} Hz, peak {peak:F2}, {samples.Count} samples";
        return tail.Count >= 8000 && Math.Abs(f - frequency) < 15 && peak > amplitude * 0.8f && peak < amplitude * 1.25f;
    }

    public override void _Ready()
    {
        Networking.LocalName = Role;
        Networking.UpdateRate = 30;
        Networking.Disconnected += reason =>
        {
            Print($"NET_LOG {Role} session ended: {reason}");
            if (Role == "vclient" && _done.Contains("object-voice"))
                Finish();
        };
        // Everyone talks into a non-networked voice; each process plays the others' tones on it.
        _speakerNode = new Node3D { Name = "Speaker" };
        AddChild(_speakerNode);
        _voice = new IronVoice(_speakerNode)
        {
            Source = Tone(Role == "vhost" ? 440 : 880, 0.5f),
            GateThreshold = 0.01f,
            Mode = Role == "vhost" ? VoiceMode.AlwaysOn : VoiceMode.Manual,
        };
        _face = new MeshInstance3D { Name = "Face", Mesh = FaceMesh() };
        _speakerNode.AddChild(_face);
        _voice.Face = _face;
        _voice.FrameDecoded += (speaker, frame) =>
        {
            if (!_heard.TryGetValue(speaker.Name, out var list))
                _heard[speaker.Name] = list = new List<float>();
            list.AddRange(frame);
        };
        if (Role == "vhost")
        {
            Networking.CreateLobby(new LobbyConfig { Port = Port, Name = "voice", MaxPlayers = 4, Transport = Transport });
            Print("NET_LISTENING");
        }
        else
        {
            string target = Transport switch
            {
                NetworkTransportKind.WebSocket => $"ws://127.0.0.1:{Port}",
                NetworkTransportKind.WebRTC => $"webrtc://127.0.0.1:{Port}",
                _ => $"127.0.0.1:{Port}",
            };
            Networking.Connect(target);
        }
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_quitAt >= 0)
        {
            if (_elapsed >= _quitAt)
                GetTree().Quit(_failed ? 1 : 0);
            return;
        }
        if (_elapsed > 60)
        {
            Fail("timeout: " + string.Join("; ", _heard.Select(kv => $"{kv.Key} {kv.Value.Count} samples")));
            return;
        }
        if (Role == "vhost")
            HostStep();
        else
            ClientStep();
    }

    private void HostStep()
    {
        var client = Connection.All.FirstOrDefault(c => c.Name == "vclient" && c.IsActive);
        if (client == null)
            return;
        if (_talker == null)
        {
            _talker = new VoiceTalker { Name = "Talker" };
            AddChild(_talker);
            if (_talker.NetworkSpawn())
                Ok("spawned-talker");
            else
                Fail("NetworkSpawn returned false");
        }
        if (_voice!.IsSpeaking && _voice.Amplitude > 0.4f)
            Ok("capture");
        if (_heard.TryGetValue("vclient", out var fromClient))
        {
            if (IsTone(fromClient, 880, 0.5f, out var measured))
            {
                Ok("hears-client");
                Print($"NET_LOG vhost client voice: {measured}");
                // Host-side mute: the client's voice must stop.
                NetworkVoice.SetMuted(client, true);
                _mutedAt = _elapsed;
                _heard.Remove("vclient");
            }
        }
        if (_mutedAt >= 0 && _elapsed - _mutedAt > 1.0 && !_done.Contains("mute"))
        {
            if (_heard.ContainsKey("vclient"))
                Fail("heard the client after muting it");
            else
                Ok("mute");
        }
        if (_done.Contains("mute") && _done.Contains("capture"))
        {
            Networking.Disconnect();
            Finish();
        }
    }

    private double _mutedAt = -1;

    private void ClientStep()
    {
        if (!Networking.IsActive)
            return;
        // The host ends the test by leaving; with host migration this client may take over instead of disconnecting.
        if (_done.Contains("object-voice") && Connection.Host is { } current && current.Name != "vhost")
        {
            Finish();
            return;
        }
        if (_heard.TryGetValue("vhost", out var fromHost) && !_done.Contains("global-voice"))
        {
            if (IsTone(fromHost, 440, 0.5f, out var measured))
            {
                Ok("global-voice");
                Print($"NET_LOG vclient host voice: {measured}");
            }
        }
        var host = Connection.Host;
        if (host != null && _voice!.GetPlayer(host) is AudioStreamPlayer3D && _voice.SamplesPlayed > 16000)
            Ok("worldspace-playback");
        // The host's tone plays at a level of 0.5 (RMS 0.35): the mouth opens and the face blend shape follows it.
        if (host != null && _voice!.GetMouthOpen(host) > 0.5f && _face!.GetBlendShapeValue(0) > 0.5f)
            Ok("lip-sync");
        var talker = GetNodeOrNull<VoiceTalker>("Talker") ?? GetTree().Root.FindChild("Talker", true, false) as VoiceTalker;
        if (talker != null && !_done.Contains("object-voice") && talker.Heard.Count > 0)
        {
            if (talker.Voice!.IsLocal)
                Fail("the host's talker captures on the client");
            if (IsTone(talker.Heard, 660, 0.3f, out var measured))
            {
                Ok("object-voice");
                Print($"NET_LOG vclient object voice: {measured}");
            }
        }
        if (_done.Contains("global-voice") && _heard["vhost"].Count > 0)
        {
            // The object's tone must only play at the object.
            var tail = _heard["vhost"].Skip(Math.Max(0, _heard["vhost"].Count - 8000)).ToList();
            if (Math.Abs(Frequency(tail, 16000) - 440) > 15)
                Fail("the global voice played the object's voice");
        }
        if (_done.Contains("global-voice") && _done.Contains("object-voice") && _done.Contains("worldspace-playback") && _done.Contains("lip-sync"))
            _voice!.IsListening = true; // Now talk back; the host checks it and ends the session.
    }
}
