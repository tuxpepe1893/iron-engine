// Ported in part from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Components/Audio/VoiceComponent.cs and engine/Sandbox.Engine/Systems/Chat/VoiceChat*.cs
//   (the Voice component: always-on/push-to-talk/manual modes, loopback, worldspace playback at its object, a send
//   filter, per-speaker playback that is dropped once idle, and servers never capturing or playing voice)
// Adapted to Iron Engine: capture reads an AudioEffectCapture on a muted bus fed by an AudioStreamMicrophone (or any
// AudioStream), playback writes to AudioStreamGenerator players, and the codec is Iron's (see VoiceCodec.cs).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Iron.Networking;

/// <summary>When a <see cref="IronVoice"/> sends the local player's voice.</summary>
public enum VoiceMode
{
    /// <summary>Whenever the noise gate is open.</summary>
    AlwaysOn,

    /// <summary>While <see cref="IronVoice.PushToTalkAction"/> is held.</summary>
    PushToTalk,

    /// <summary>While <see cref="IronVoice.IsListening"/> is set by the game.</summary>
    Manual,
}

/// <summary>
/// Voice chat for a node. Create one for a player's node (usually in <c>_Ready</c>):
/// <code>
/// _voice = new IronVoice(this) { Mode = VoiceMode.PushToTalk };
/// </code>
/// On the copy the local player owns it captures the microphone, encodes it and sends it with
/// <see cref="NetworkVoice"/>; on every copy it plays the owner's voice, from the node's position when
/// <see cref="Worldspace"/> is set and the node is a <see cref="Node3D"/> or <see cref="Node2D"/>. A node that is not
/// networked sends the local player's voice and plays everybody else's that was not sent through an object.
/// </summary>
/// <remarks>
/// Capture uses <see cref="AudioStreamMicrophone"/>, which needs the <c>audio/driver/enable_input</c> project setting
/// (and microphone permission on macOS, iOS and Android); set <see cref="Source"/> to capture another stream instead.
/// Dedicated servers never capture or play voice. The instance releases its players and bus when its node leaves the
/// tree, or on <see cref="Dispose"/>.
/// </remarks>
public sealed class IronVoice : IDisposable
{
    private sealed class Speaker
    {
        public required VoiceDecoder Decoder;
        public required Node Player;
        public AudioStreamGeneratorPlayback? Playback;
    }

    private readonly Dictionary<Guid, Speaker> _speakers = new();
    private VoiceEncoder? _encoder;
    private AudioStreamPlayer? _capturePlayer;
    private AudioEffectCapture? _capture;
    private string? _captureBus;
    private SceneTree? _tree;
    private bool _disposed;
    private bool _waitingForTree;
    private bool _warnedNoInput;
    private double _stoppedAt = double.NegativeInfinity;
    private float[] _mono = Array.Empty<float>();
    private float[] _playBuffer = Array.Empty<float>();
    private Vector2[] _stereo = Array.Empty<Vector2>();
    private float _gateThreshold = 0.02f;
    private double _lastPlayback = Now;

    /// <summary>Seconds voice keeps going out after push-to-talk is released, so the end of words is not cut.</summary>
    public const float TailTime = 0.2f;

    /// <summary>Attach voice chat to <paramref name="owner"/>.</summary>
    public IronVoice(Node owner)
    {
        Owner = owner ?? throw new ArgumentNullException(nameof(owner));
        NetworkVoice.Received += OnReceived;
        owner.TreeExiting += Dispose;
        if (owner.IsInsideTree())
            Attach();
        else
        {
            _waitingForTree = true;
            owner.TreeEntered += Attach;
        }
    }

    /// <summary>The node this voice belongs to.</summary>
    public Node Owner { get; }

    /// <summary>When the local player's voice is sent. Default <see cref="VoiceMode.AlwaysOn"/>.</summary>
    public VoiceMode Mode { get; set; } = VoiceMode.AlwaysOn;

    /// <summary>Input action held to talk in <see cref="VoiceMode.PushToTalk"/>.</summary>
    public StringName PushToTalkAction { get; set; } = "voice_push_to_talk";

    /// <summary>
    /// Whether the local player is talking through this voice: in <see cref="VoiceMode.Manual"/> the game sets it,
    /// otherwise it reports the mode's state.
    /// </summary>
    public bool IsListening
    {
        get => Mode switch
        {
            VoiceMode.AlwaysOn => true,
            VoiceMode.PushToTalk => InputMap.HasAction(PushToTalkAction) && Input.IsActionPressed(PushToTalkAction),
            _ => _manualListening,
        };
        set => _manualListening = value;
    }

    private bool _manualListening;

    /// <summary>Peak level (0-1) that opens the noise gate. 0 sends everything while listening. Default 0.02.</summary>
    public float GateThreshold
    {
        get => _gateThreshold;
        set
        {
            _gateThreshold = value;
            if (_encoder != null)
                _encoder.Gate.Threshold = value;
        }
    }

    /// <summary>Gain applied to the captured voice before it is sent.</summary>
    public float InputGain { get; set; } = 1f;

    /// <summary>Playback volume, linear.</summary>
    public float Volume { get; set; } = 1f;

    /// <summary>Play voice from the owner's position (when it is a <see cref="Node3D"/> or <see cref="Node2D"/>). Default <c>true</c>.</summary>
    public bool Worldspace { get; set; } = true;

    /// <summary>Distance beyond which worldspace voice is inaudible (0 for the player default).</summary>
    public float MaxDistance { get; set; }

    /// <summary>Also play the local player's own voice (to test the microphone).</summary>
    public bool Loopback { get; set; }

    /// <summary>Audio bus voice is played on.</summary>
    public StringName PlaybackBus { get; set; } = "Master";

    /// <summary>Stream captured instead of the microphone, for example a recording or a test tone. Set before the voice starts capturing.</summary>
    public AudioStream? Source { get; set; }

    /// <summary>
    /// Who the local player's voice goes to: return false to leave a connection out. <c>null</c> sends to everyone.
    /// Proximity or team rules that must hold against modified clients belong in <see cref="NetworkVoice.CanHear"/>.
    /// </summary>
    public Predicate<Connection>? ShouldHearVoice { get; set; }

    /// <summary>Codec id the local voice is encoded with (default <see cref="VoiceCodecs.Default"/>). Set before capturing starts.</summary>
    public byte Codec { get; set; }

    /// <summary>
    /// Follow the loudness of the voice that plays and expose how far each speaker's mouth is open
    /// (<see cref="MouthOpen"/>, <see cref="GetMouthOpen"/> and <see cref="Face"/>). Default <c>true</c>.
    /// </summary>
    public bool LipSync { get; set; } = true;

    /// <summary>Multiplies the loudness before it becomes the mouth value, see <see cref="VoiceLipSync.Scale"/>. Default 3.</summary>
    public float MorphScale { get; set; } = 3f;

    /// <summary>Seconds the mouth takes to follow the voice, see <see cref="VoiceLipSync.SmoothTime"/>. Default 0.1.</summary>
    public float MorphSmoothTime { get; set; } = 0.1f;

    /// <summary>A mesh whose blend shape <see cref="MouthBlendShape"/> is set to the mouth value of the loudest speaker every frame, or <c>null</c>.</summary>
    public MeshInstance3D? Face { get; set; }

    /// <summary>Name of the blend shape on <see cref="Face"/> that opens the mouth. Default <c>mouth_open</c>.</summary>
    public string MouthBlendShape { get; set; } = "mouth_open";

    /// <summary>How far the mouth of the loudest current speaker is open, 0 to 1 (0 when <see cref="LipSync"/> is off).</summary>
    public float MouthOpen => LipSync ? _speakers.Values.Select(speaker => speaker.Decoder.LipSync.MouthOpen).DefaultIfEmpty(0f).Max() : 0f;

    /// <summary>How far the mouth of <paramref name="connection"/> is open, 0 to 1, from what it said through this voice.</summary>
    public float GetMouthOpen(Connection connection) =>
        LipSync && connection != null && _speakers.TryGetValue(connection.Id, out var speaker) ? speaker.Decoder.LipSync.MouthOpen : 0f;

    /// <summary>Peak level (0-1) of the local microphone over the last frame.</summary>
    public float Amplitude => _encoder?.Amplitude ?? 0f;

    /// <summary>Whether the local player's voice is going out.</summary>
    public bool IsSpeaking => _encoder?.IsSpeaking ?? false;

    /// <summary>Whether this voice captures the local player (it is not a remote player's copy and this is not a dedicated server).</summary>
    public bool IsLocal => !Networking.IsDedicatedServer && (VoiceObject is not { } networkObject || !networkObject.IsProxy);

    /// <summary>Raised with each decoded frame of a speaker (mono, at the codec rate), for meters and tests.</summary>
    public event Action<Connection, float[]>? FrameDecoded;

    /// <summary>Samples handed to playback since creation.</summary>
    public long SamplesPlayed { get; private set; }

    /// <summary>Connections currently heard through this voice.</summary>
    public IEnumerable<Connection> Speakers => _speakers.Keys.Select(Networking.FindConnection).OfType<Connection>();

    /// <summary>Peak level (0-1) of what <paramref name="connection"/> last said through this voice.</summary>
    public float GetAmplitude(Connection connection) =>
        connection != null && _speakers.TryGetValue(connection.Id, out var speaker) && speaker.Decoder.IsSpeaking(Now) ? speaker.Decoder.Amplitude : 0f;

    /// <summary>The playback node of <paramref name="connection"/> (an <see cref="AudioStreamPlayer"/>, <see cref="AudioStreamPlayer2D"/> or <see cref="AudioStreamPlayer3D"/>), or <c>null</c>.</summary>
    public Node? GetPlayer(Connection connection) => connection != null && _speakers.TryGetValue(connection.Id, out var speaker) ? speaker.Player : null;

    private NetworkObject? VoiceObject => Networking.FindObjectOf(Owner);

    private static double Now => Time.GetTicksMsec() / 1000.0;

    private void Attach()
    {
        if (_waitingForTree)
        {
            _waitingForTree = false;
            Owner.TreeEntered -= Attach;
        }
        if (_disposed || _tree != null)
            return;
        _tree = Owner.GetTree();
        _tree.ProcessFrame += Update;
    }

    private void Update()
    {
        if (_disposed || !GodotObject.IsInstanceValid(Owner))
            return;
        if (Networking.IsDedicatedServer || !Networking.IsActive)
        {
            StopCapture();
            if (!Networking.IsActive)
                ClearSpeakers();
            return;
        }
        UpdateCapture();
        UpdatePlayback();
    }

    // ---------------------------------------------------------------- capture

    private void UpdateCapture()
    {
        if (!IsLocal)
        {
            StopCapture();
            return;
        }
        double now = Now;
        bool listening = IsListening;
        if (listening)
            _stoppedAt = double.PositiveInfinity;
        else if (double.IsPositiveInfinity(_stoppedAt))
            _stoppedAt = now;
        bool sending = listening || now - _stoppedAt < TailTime;
        if (!sending)
        {
            // Keep the device open but drop what it hears, so talking again starts instantly.
            _capture?.ClearBuffer();
            _encoder?.Reset();
            return;
        }
        if (_capture == null && !StartCapture())
            return;
        int frames = _capture!.GetFramesAvailable();
        if (frames <= 0)
            return;
        var buffer = _capture.GetBuffer(frames);
        if (_mono.Length < buffer.Length)
            _mono = new float[buffer.Length];
        for (int i = 0; i < buffer.Length; i++)
            _mono[i] = (buffer[i].X + buffer[i].Y) * 0.5f;
        var encoder = _encoder!;
        encoder.InputRate = (int)AudioServer.GetMixRate();
        encoder.Gain = InputGain;
        encoder.Push(_mono.AsSpan(0, buffer.Length));
        Guid voiceId = VoiceObject?.Id ?? Guid.Empty;
        Connection.Filter? filter = ShouldHearVoice is { } predicate ? new Connection.Filter(Connection.Filter.FilterType.Include, predicate) : null;
        while (encoder.TakePacket() is { } packet)
        {
            NetworkVoice.Send(packet, voiceId, filter);
            if (Loopback && Connection.Local is { } local)
                Receive(local, packet);
        }
    }

    private bool StartCapture()
    {
        var stream = Source;
        if (stream == null)
        {
            if (!ProjectSettings.GetSetting("audio/driver/enable_input", false).AsBool())
            {
                if (!_warnedNoInput)
                    GD.PushWarning("IronVoice: enable the audio/driver/enable_input project setting to capture the microphone, or set IronVoice.Source.");
                _warnedNoInput = true;
                return false;
            }
            stream = new AudioStreamMicrophone();
        }
        _captureBus = $"IronVoiceCapture{Owner.GetInstanceId()}";
        int bus = AudioServer.BusCount;
        AudioServer.AddBus(bus);
        AudioServer.SetBusName(bus, _captureBus);
        AudioServer.SetBusMute(bus, true); // Effects still run on a muted bus; the voice is not heard locally.
        _capture = new AudioEffectCapture { BufferLength = 0.5f };
        AudioServer.AddBusEffect(bus, _capture);
        _capturePlayer = new AudioStreamPlayer { Name = "IronVoiceCapture", Stream = stream, Bus = _captureBus };
        Owner.AddChild(_capturePlayer, false, Node.InternalMode.Back);
        _capturePlayer.Play();
        _encoder = new VoiceEncoder((int)AudioServer.GetMixRate(), Codec);
        _encoder.Gate.Threshold = _gateThreshold;
        return true;
    }

    private void StopCapture()
    {
        if (_capturePlayer != null && GodotObject.IsInstanceValid(_capturePlayer))
        {
            _capturePlayer.Stop();
            _capturePlayer.QueueFree();
        }
        _capturePlayer = null;
        if (_captureBus != null)
        {
            int bus = AudioServer.GetBusIndex(_captureBus);
            if (bus > 0)
                AudioServer.RemoveBus(bus);
        }
        _captureBus = null;
        _capture = null;
        _encoder = null;
    }

    // ---------------------------------------------------------------- playback

    private void OnReceived(Connection speaker, Guid voiceId, byte[] packet)
    {
        if (_disposed || Networking.IsDedicatedServer || !GodotObject.IsInstanceValid(Owner))
            return;
        if (VoiceObject is { } networkObject)
        {
            // Voice through an object plays only at that object.
            if (voiceId != networkObject.Id || speaker.Id != networkObject.OwnerId)
                return;
        }
        else if (voiceId != Guid.Empty)
        {
            return;
        }
        Receive(speaker, packet);
    }

    private void Receive(Connection speaker, byte[] packet)
    {
        if (!_speakers.TryGetValue(speaker.Id, out var entry))
        {
            entry = new Speaker { Decoder = new VoiceDecoder(), Player = CreatePlayer() };
            var decoder = entry.Decoder;
            decoder.FrameDecoded += frame => FrameDecoded?.Invoke(speaker, frame);
            _speakers[speaker.Id] = entry;
        }
        entry.Decoder.Receive(packet, Now);
    }

    private Node CreatePlayer()
    {
        var generator = new AudioStreamGenerator { MixRate = AudioServer.GetMixRate(), BufferLength = 0.5f };
        Node player;
        if (Worldspace && Owner is Node3D)
        {
            var p3 = new AudioStreamPlayer3D { Stream = generator, Bus = PlaybackBus, VolumeDb = Mathf.LinearToDb(Volume) };
            if (MaxDistance > 0)
                p3.MaxDistance = MaxDistance;
            player = p3;
        }
        else if (Worldspace && Owner is Node2D)
        {
            var p2 = new AudioStreamPlayer2D { Stream = generator, Bus = PlaybackBus, VolumeDb = Mathf.LinearToDb(Volume) };
            if (MaxDistance > 0)
                p2.MaxDistance = MaxDistance;
            player = p2;
        }
        else
        {
            player = new AudioStreamPlayer { Stream = generator, Bus = PlaybackBus, VolumeDb = Mathf.LinearToDb(Volume) };
        }
        player.Name = "IronVoicePlayer";
        Owner.AddChild(player, true, Node.InternalMode.Back);
        player.Call(AudioStreamPlayer.MethodName.Play);
        return player;
    }

    private void UpdatePlayback()
    {
        double now = Now;
        double elapsed = Math.Min(now - _lastPlayback, 0.25);
        _lastPlayback = now;
        int rate = (int)AudioServer.GetMixRate();
        foreach (var (id, speaker) in _speakers.ToList())
        {
            if (speaker.Decoder.IsIdle(now) && speaker.Decoder.BufferedSamples == 0)
            {
                RemoveSpeaker(id, speaker);
                continue;
            }
            var lipSync = speaker.Decoder.LipSync;
            lipSync.Scale = MorphScale;
            lipSync.SmoothTime = MorphSmoothTime;
            speaker.Playback ??= speaker.Player.Call(AudioStreamPlayer.MethodName.GetStreamPlayback).As<AudioStreamGeneratorPlayback>();
            if (speaker.Playback == null)
                continue;
            int frames = speaker.Playback.GetFramesAvailable();
            if (frames <= 0)
                continue;
            if (_playBuffer.Length < frames)
                _playBuffer = new float[frames];
            int read = speaker.Decoder.Read(_playBuffer.AsSpan(0, frames), rate);
            if (read == 0)
            {
                lipSync.Advance(elapsed);
                continue;
            }
            if (_stereo.Length != read)
                _stereo = new Vector2[read];
            for (int i = 0; i < read; i++)
                _stereo[i] = new Vector2(_playBuffer[i], _playBuffer[i]);
            speaker.Playback.PushBuffer(_stereo);
            SamplesPlayed += read;
        }
        UpdateFace();
    }

    private void UpdateFace()
    {
        if (Face is not { } face || !GodotObject.IsInstanceValid(face))
            return;
        int shape = face.FindBlendShapeByName(MouthBlendShape);
        if (shape >= 0)
            face.SetBlendShapeValue(shape, MouthOpen);
    }

    private void RemoveSpeaker(Guid id, Speaker speaker)
    {
        _speakers.Remove(id);
        if (GodotObject.IsInstanceValid(speaker.Player))
            speaker.Player.QueueFree();
    }

    private void ClearSpeakers()
    {
        foreach (var (id, speaker) in _speakers.ToList())
            RemoveSpeaker(id, speaker);
    }

    /// <summary>Stop capturing and playing and release the players and capture bus.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        NetworkVoice.Received -= OnReceived;
        if (_tree != null && GodotObject.IsInstanceValid(_tree))
            _tree.ProcessFrame -= Update;
        _tree = null;
        if (GodotObject.IsInstanceValid(Owner))
        {
            Owner.TreeExiting -= Dispose;
            if (_waitingForTree)
                Owner.TreeEntered -= Attach;
        }
        StopCapture();
        ClearSpeakers();
    }
}
