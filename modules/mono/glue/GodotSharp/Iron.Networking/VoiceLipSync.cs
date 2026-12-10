// Modelled on Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Scene/Components/Audio/VoiceComponent.cs (LipSync, MorphScale, MorphSmoothTime)
// Adapted to Iron Engine: s&box runs the Oculus lip-sync library and drives 15 visemes; Iron follows the loudness of
// the voice that is being played and exposes one value, how far the mouth is open.

namespace Iron.Networking;

/// <summary>
/// How far a speaker's mouth should be open, from the loudness of the voice as it is played. Feed it what
/// <see cref="VoiceDecoder.Read"/> returned; <see cref="MouthOpen"/> follows with a smoothing time, so it also
/// eases back to 0 when nothing is played.
/// </summary>
public sealed class VoiceLipSync
{
    /// <summary>Multiplies the loudness (RMS, 0-1) before it becomes <see cref="MouthOpen"/>; speech is rarely louder than 0.3. Default 3.</summary>
    public float Scale { get; set; } = 3f;

    /// <summary>Seconds the mouth takes to follow a change of loudness (about 63 % of the way). 0 follows at once. Default 0.1.</summary>
    public float SmoothTime { get; set; } = 0.1f;

    /// <summary>How far the mouth is open, 0 (closed) to 1.</summary>
    public float MouthOpen { get; private set; }

    /// <summary>Move <see cref="MouthOpen"/> towards the loudness of <paramref name="samples"/>, which play for <c>samples.Length / sampleRate</c> seconds.</summary>
    public void Advance(ReadOnlySpan<float> samples, int sampleRate)
    {
        if (samples.Length == 0 || sampleRate <= 0)
            return;
        double sum = 0;
        foreach (float sample in samples)
            sum += sample * sample;
        float target = (float)Math.Min(1.0, Math.Sqrt(sum / samples.Length) * Math.Max(0, Scale));
        Follow(target, samples.Length / (double)sampleRate);
    }

    /// <summary>Nothing played for <paramref name="seconds"/>: the mouth closes.</summary>
    public void Advance(double seconds) => Follow(0, seconds);

    /// <summary>Close the mouth at once.</summary>
    public void Reset() => MouthOpen = 0;

    private void Follow(float target, double seconds)
    {
        float blend = SmoothTime <= 0 ? 1f : (float)(1 - Math.Exp(-Math.Max(0, seconds) / SmoothTime));
        MouthOpen += (target - MouthOpen) * blend;
        if (MouthOpen < 0.001f && target == 0)
            MouthOpen = 0;
    }
}
