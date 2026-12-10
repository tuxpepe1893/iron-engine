using Iron.Networking;

namespace Iron.Networking.Tests;

/// <summary>Voice chat: codecs, resampling, the gate, packetizing and the host relay rules.</summary>
internal static class VoiceTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    public static void RunAll()
    {
        CodecsRoundTrip();
        ResamplerKeepsPitch();
        GateHoldsAndPreRolls();
        EncoderDecoderStream();
        RelayRules();
        LipSyncFollowsThePlayedVoice();
    }

    private static float[] Sine(int rate, float frequency, float amplitude, int samples, int offset = 0)
    {
        var data = new float[samples];
        for (int i = 0; i < samples; i++)
            data[i] = amplitude * MathF.Sin(2 * MathF.PI * frequency * (i + offset) / rate);
        return data;
    }

    private static float Peak(IEnumerable<float> samples) => samples.Select(MathF.Abs).DefaultIfEmpty(0).Max();

    /// <summary>Estimate the frequency of a sine from its upward zero crossings.</summary>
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

    private static double Snr(ReadOnlySpan<float> reference, ReadOnlySpan<float> decoded)
    {
        double signal = 0, noise = 0;
        for (int i = 0; i < reference.Length; i++)
        {
            signal += reference[i] * reference[i];
            noise += (reference[i] - decoded[i]) * (reference[i] - decoded[i]);
        }
        return 10 * Math.Log10(signal / Math.Max(noise, 1e-12));
    }

    public static void CodecsRoundTrip()
    {
        var adpcm = (ImaAdpcmVoiceCodec)VoiceCodecs.Create(VoiceCodecs.ImaAdpcm)!;
        var decoder = new ImaAdpcmVoiceCodec();
        Check(adpcm.SampleRate == 16000 && adpcm.FrameSamples == 320 && adpcm.FrameBytes == 164, "ADPCM frame layout");
        var bytes = new byte[1024];
        var output = new float[320];
        double worst = double.MaxValue;
        for (int frame = 0; frame < 10; frame++)
        {
            var input = Sine(16000, 440, 0.5f, 320, frame * 320);
            int length = adpcm.Encode(input, bytes);
            Check(length == 164, $"ADPCM frame is {length} bytes");
            Check(decoder.Decode(bytes.AsSpan(0, length), output) == 320, "ADPCM decode");
            if (frame > 0) // The first frame adapts the step size from scratch.
                worst = Math.Min(worst, Snr(input, output));
        }
        Check(worst > 20, $"ADPCM signal-to-noise {worst:F1} dB");
        // Frames are self-contained: a fresh decoder can decode a frame from the middle of a stream.
        var input2 = Sine(16000, 300, 0.3f, 320, 999);
        int len2 = adpcm.Encode(input2, bytes);
        Check(new ImaAdpcmVoiceCodec().Decode(bytes.AsSpan(0, len2), output) == 320 && Snr(input2, output) > 20, "ADPCM frames decode independently");
        Check(decoder.Decode(bytes.AsSpan(0, 10), output) == 0, "truncated ADPCM frame refused");
        bytes[2] = 200;
        Check(decoder.Decode(bytes.AsSpan(0, 164), output) == 0, "bad step index refused");

        var pcm = VoiceCodecs.Create(VoiceCodecs.Pcm16)!;
        var input3 = Sine(16000, 1000, 0.9f, 320);
        int len3 = pcm.Encode(input3, bytes);
        Check(len3 == 640 && pcm.Decode(bytes.AsSpan(0, len3), output) == 320 && Snr(input3, output) > 80, "PCM16 is near-lossless");

        // Custom codecs.
        Check(VoiceCodecs.Create(77) == null, "unknown codec");
        VoiceCodecs.Register(77, () => new Pcm16VoiceCodec());
        Check(VoiceCodecs.IsRegistered(77) && VoiceCodecs.Create(77) is Pcm16VoiceCodec, "registered codec");
        bool threw = false;
        try
        {
            VoiceCodecs.Default = 99;
        }
        catch (ArgumentException)
        {
            threw = true;
        }
        Check(threw && VoiceCodecs.Default == VoiceCodecs.ImaAdpcm, "default must be registered");
        Console.WriteLine("PASS voice codecs: IMA ADPCM quality and frame independence, PCM16, registration");
    }

    public static void ResamplerKeepsPitch()
    {
        var input = Sine(48000, 1000, 0.5f, 48000);
        var down = new List<float>();
        var resampler = new VoiceResampler(48000, 16000);
        // Odd chunk sizes: state must carry across calls.
        for (int i = 0; i < input.Length; i += 777)
            resampler.Process(input.AsSpan(i, Math.Min(777, input.Length - i)), down);
        Check(Math.Abs(down.Count - 16000) <= 2, $"48k -> 16k gives {down.Count} samples");
        double frequency = Frequency(down, 16000);
        Check(Math.Abs(frequency - 1000) < 5, $"pitch after downsampling {frequency:F1} Hz");
        float peak = Peak(down.Skip(100));
        Check(peak is > 0.4f and < 0.55f, $"amplitude after downsampling {peak}");

        var up = new List<float>();
        new VoiceResampler(16000, 44100).Process(down.ToArray(), up);
        Check(Math.Abs(up.Count - 44100) <= 4, $"16k -> 44.1k gives {up.Count} samples");
        Check(Math.Abs(Frequency(up, 44100) - 1000) < 5, "pitch after upsampling");

        // Content above the output's Nyquist frequency is filtered, not folded back at full strength.
        var high = new List<float>();
        new VoiceResampler(48000, 16000).Process(Sine(48000, 15000, 0.5f, 4800), high);
        Check(Peak(high.Skip(50)) < 0.25f, $"15 kHz tone attenuated when downsampling to 16 kHz ({Peak(high.Skip(50))})");
        Console.WriteLine("PASS voice resampler keeps pitch and amplitude across chunk boundaries and filters aliasing");
    }

    public static void GateHoldsAndPreRolls()
    {
        var encoder = new VoiceEncoder(16000, VoiceCodecs.Pcm16);
        encoder.Gate.Threshold = 0.1f;
        encoder.Push(new float[320 * 10]); // 200 ms of silence.
        Check(!encoder.HasPacket && !encoder.IsSpeaking, "silence is gated");
        encoder.Push(Sine(16000, 500, 0.5f, 320));
        Check(encoder.IsSpeaking && encoder.FramesSent == 1 + encoder.Gate.PreRollFrames, $"gate opens with pre-roll ({encoder.FramesSent} frames)");
        encoder.Push(new float[320 * 15]); // 300 ms: within the hold time.
        Check(encoder.FramesSent == 4 + 15, $"hold time keeps sending ({encoder.FramesSent})");
        encoder.Push(new float[320 * 5]);
        Check(!encoder.IsSpeaking && encoder.FramesSent == 4 + 15, $"gate closes after the hold time ({encoder.FramesSent})");

        var open = new VoiceEncoder(48000, VoiceCodecs.Pcm16);
        open.Gate.Threshold = 0;
        open.Push(new float[960 * 3]);
        Check(open.FramesSent == 3, "threshold 0 sends silence too");
        Console.WriteLine("PASS voice gate: threshold, pre-roll frames and hold time");
    }

    public static void LipSyncFollowsThePlayedVoice()
    {
        var lip = new VoiceLipSync();
        Check(lip.MouthOpen == 0, "a new mouth is closed");
        // One second of a 0.3 tone, 20 ms at a time: RMS 0.21 times a scale of 3 is 0.64.
        for (int i = 0; i < 50; i++)
            lip.Advance(Sine(16000, 440, 0.3f, 320, i * 320), 16000);
        Check(Math.Abs(lip.MouthOpen - 0.636f) < 0.02f, $"the mouth opens to the scaled loudness ({lip.MouthOpen})");
        lip.Advance(Sine(16000, 440, 0.3f, 320), 16000);
        Check(lip.MouthOpen < 0.65f, "and stays there");
        lip.Advance(0.1);
        float after100ms = lip.MouthOpen;
        Check(after100ms is > 0.2f and < 0.3f, $"silence closes it with the smoothing time: 0.64 -> {after100ms} after 0.1 s");
        lip.Advance(2.0);
        Check(lip.MouthOpen == 0, "a second of silence closes it completely");

        var loud = new VoiceLipSync { Scale = 100, SmoothTime = 0 };
        loud.Advance(Sine(16000, 440, 0.5f, 320), 16000);
        Check(loud.MouthOpen == 1, "the value is capped at 1 and a smoothing time of 0 follows at once");
        var quiet = new VoiceLipSync { Scale = 0 };
        quiet.Advance(Sine(16000, 440, 0.5f, 320), 16000);
        Check(quiet.MouthOpen == 0, "a scale of 0 keeps the mouth shut");

        // Through the decoder, as IronVoice plays it: tone in, mouth open, then the stream ends and it closes.
        var encoder = new VoiceEncoder(48000);
        encoder.Gate.Threshold = 0;
        var decoder = new VoiceDecoder();
        int offset = 0;
        var output = new float[800];
        float peakOpen = 0;
        for (int tick = 0; tick < 40; tick++)
        {
            encoder.Push(Sine(48000, 440, 0.5f, 800, offset));
            offset += 800;
            while (encoder.TakePacket() is { } packet)
                decoder.Receive(packet, tick / 60.0);
            decoder.Read(output, 48000);
            peakOpen = Math.Max(peakOpen, decoder.LipSync.MouthOpen);
        }
        Check(peakOpen > 0.5f, $"a played tone opens the mouth ({peakOpen})");
        for (int tick = 0; tick < 30; tick++)
            if (decoder.Read(output, 48000) == 0)
                decoder.LipSync.Advance(1 / 60.0);
        Check(decoder.LipSync.MouthOpen < 0.05f, $"it closes once the voice has played out ({decoder.LipSync.MouthOpen})");
        Console.WriteLine("PASS voice lip sync: the mouth follows the loudness of the played voice and closes in silence");
    }

    public static void EncoderDecoderStream()
    {
        var encoder = new VoiceEncoder(48000);
        Check(encoder.CodecId == VoiceCodecs.ImaAdpcm, "default codec");
        encoder.Gate.Threshold = 0;
        var packets = new List<byte[]>();
        int offset = 0;
        for (int tick = 0; tick < 30; tick++) // 30 ticks of ~33 ms.
        {
            encoder.Push(Sine(48000, 440, 0.6f, 1600, offset));
            offset += 1600;
            while (encoder.TakePacket() is { } packet)
                packets.Add(packet);
        }
        Check(packets.Count >= 25 && packets.All(p => p.Length <= NetworkVoice.MaxPacketBytes), $"{packets.Count} packets");
        Check(VoiceEncoder.TryReadHeader(packets[0], out byte codec, out ushort seq, out int frames) && codec == VoiceCodecs.ImaAdpcm && seq == 0 && frames >= 1, "packet header");

        var decoder = new VoiceDecoder();
        var heard = new List<float>();
        decoder.FrameDecoded += f => heard.AddRange(f);
        foreach (var packet in packets)
            Check(decoder.Receive(packet, 0), "receive");
        Check(decoder.FramesDecoded == encoder.FramesSent && decoder.FramesConcealed == 0, $"all frames decoded ({decoder.FramesDecoded}/{encoder.FramesSent})");
        Check(Math.Abs(Frequency(heard, 16000) - 440) < 5 && Peak(heard.Skip(400)) is > 0.5f and < 0.7f, "decoded voice keeps pitch and level");

        // Playback at the device rate, after the jitter buffer fills.
        var output = new float[48000];
        int read = decoder.Read(output, 48000);
        Check(read > 0 && Math.Abs(Frequency(output.AsSpan(0, read).ToArray(), 48000) - 440) < 5, $"read {read} samples at 48 kHz");

        // Duplicates and late packets are dropped, gaps are concealed with silence.
        int dropped = decoder.FramesDropped;
        decoder.Receive(packets[3], 0);
        Check(decoder.FramesDropped > dropped, "duplicate dropped");
        encoder.Push(Sine(48000, 440, 0.6f, 960 * 2));
        var skipped = encoder.TakePacket()!;
        encoder.Push(Sine(48000, 440, 0.6f, 960));
        var after = encoder.TakePacket()!;
        VoiceEncoder.TryReadHeader(skipped, out _, out _, out int skippedFrames);
        decoder.Receive(after, 0);
        Check(decoder.FramesConcealed == skippedFrames, $"lost frames concealed ({decoder.FramesConcealed}/{skippedFrames})");
        decoder.Receive(skipped, 0);
        Check(decoder.FramesDropped > dropped + 1, "late packet dropped");

        // Malformed packets and unknown codecs.
        Check(!decoder.Receive(new byte[] { 1, 0 }, 0), "short packet");
        Check(!decoder.Receive(new byte[] { 99, 0, 0, 1, 1, 0 }, 0), "unknown codec");
        Check(!decoder.Receive(new byte[] { 1, 0, 0, 1, 200 }, 0), "truncated frame");
        Check(decoder.IsSpeaking(0.1) && decoder.IsIdle(2.0), "speaking and idle");
        Console.WriteLine("PASS voice stream: packets, ordering, duplicates, loss concealment, jitter buffer and playback rate");
    }

    public static void RelayRules()
    {
        var lan = new Lan();
        var host = lan.Host("vhost");
        var alice = lan.Join("alice");
        var bob = lan.Join("bob");
        var heard = new List<string>();
        void OnReceived(Connection speaker, Guid voiceId, byte[] packet) =>
            heard.Add($"{Connection.Local.Name}<-{speaker.Name}:{(voiceId == Guid.Empty ? "-" : "obj")}:{packet.Length}");
        NetworkVoice.Received += OnReceived;
        try
        {
            var packet = new byte[] { 1, 0, 0, 1, 1, 0 };
            List<string> Say(Machine who, Guid voiceId = default, Connection.Filter? filter = null)
            {
                heard.Clear();
                who.Run(() => Check(NetworkVoice.Send(packet, voiceId, filter), "send"));
                lan.Pump(0.1);
                return heard.OrderBy(x => x, StringComparer.Ordinal).ToList();
            }

            Check(string.Join(",", Say(alice)) == "bob<-alice:-:6,vhost<-alice:-:6", $"broadcast: {string.Join(",", heard)}");
            Check(string.Join(",", Say(host)) == "alice<-vhost:-:6,bob<-vhost:-:6", $"host speaks: {string.Join(",", heard)}");
            var bobFilter = alice.Run(() => new Connection.Filter(Connection.Filter.FilterType.Include, c => c.Name == "bob"));
            Check(string.Join(",", Say(alice, filter: bobFilter)) == "bob<-alice:-:6", $"filtered: {string.Join(",", heard)}");
            Check(alice.Run(() => !NetworkVoice.Send(new byte[NetworkVoice.MaxPacketBytes + 1])), "oversized packet refused");
            lan.Pump(0.5);
            Check(!alice.Run(() => NetworkVoice.IsSpeaking(Connection.Host!)), "host stopped speaking at alice");
            Say(host);
            Check(alice.Run(() => NetworkVoice.IsSpeaking(Connection.Host!)), "host heard speaking at alice");

            // Host-side rule.
            NetworkVoice.CanHear = (speaker, listener) => !(speaker.Name == "alice" && listener.Name == "bob");
            Check(string.Join(",", Say(alice)) == "vhost<-alice:-:6", $"CanHear blocks bob: {string.Join(",", heard)}");
            NetworkVoice.CanHear = null;

            // Host mute stops the relay; a client mute only affects that client.
            var aliceAtHost = host.Run(() => Connection.All.First(c => c.Name == "alice"));
            host.Run(() => NetworkVoice.SetMuted(aliceAtHost, true));
            Check(Say(alice).Count == 0 && host.Run(() => NetworkVoice.IsMuted(aliceAtHost)), "host mute");
            host.Run(() => NetworkVoice.SetMuted(aliceAtHost, false));
            var aliceAtBob = bob.Run(() => Connection.All.First(c => c.Name == "alice"));
            bob.Run(() => NetworkVoice.SetMuted(aliceAtBob, true));
            Check(string.Join(",", Say(alice)) == "vhost<-alice:-:6", $"bob mutes alice: {string.Join(",", heard)}");
            bob.Run(() => NetworkVoice.SetMuted(aliceAtBob, false));

            // Voice through an object: only its owner may use it.
            var player = new Player { Prefab = "player", Name = "talker" };
            alice.World.Root.Add(player);
            alice.Run(() => Check(alice.System.Spawn(player, new NetworkSpawnOptions(), NetworkMode.Object), "spawn"));
            lan.Pump(0.3);
            var playerId = alice.Run(() => Networking.FindObjectOf(player)!.Id);
            Check(string.Join(",", Say(alice, playerId)) == "bob<-alice:obj:6,vhost<-alice:obj:6", $"voice through an owned object: {string.Join(",", heard)}");
            Check(Say(bob, playerId).Count == 0, "voice through someone else's object is dropped by the host");
            Check(Say(alice, Guid.NewGuid()).Count == 0, "voice through an unknown object is dropped");
        }
        finally
        {
            NetworkVoice.Received -= OnReceived;
            NetworkVoice.CanHear = null;
        }
        Console.WriteLine("PASS voice relay: broadcast, filters, host CanHear rule, mutes, object ownership and packet limits");
    }
}
