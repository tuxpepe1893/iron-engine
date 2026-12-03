using System.Collections.Generic;
using Godot;
using Iron.Networking;

/// <summary>
/// A networked node that talks through its own <see cref="IronVoice"/>: the host owns it and plays a 660 Hz tone into
/// it, so clients must hear 660 Hz there and nowhere else.
/// </summary>
public partial class VoiceTalker : Node3D
{
    public IronVoice? Voice;
    public readonly List<float> Heard = new();

    /// <summary>A speaking indicator the owner replicates (it also makes the type spawnable from code: the networking source generator registers a factory only for types with [Sync] members or RPCs).</summary>
    [Sync] public bool Talking { get; set; }

    public override void _Ready()
    {
        Voice = new IronVoice(this) { Source = VoiceTest.Tone(660, 0.3f), GateThreshold = 0.01f };
        Voice.FrameDecoded += (_, frame) => Heard.AddRange(frame);
    }

    public override void _Process(double delta)
    {
        if (Voice != null && !this.IsProxy())
            Talking = Voice.IsSpeaking;
    }
}
