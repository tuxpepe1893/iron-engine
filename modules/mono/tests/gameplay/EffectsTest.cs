using Godot;
using Iron.Gameplay;
using System;
using System.Linq;
using System.Threading.Tasks;
using Effect = Iron.Gameplay.Component.ITemporaryEffect;

public partial class EffectsTest : Node
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private async Task Frames(int count)
    {
        while (count-- > 0) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public override async void _Ready()
    {
        try
        {
            var parent = new Node();
            var plume = new Node();
            AddChild(parent);
            parent.AddChild(plume);
            var timer = plume.AddComponent<TemporaryEffect>();
            timer.DestroyAfterSeconds = 0;
            timer.BecomeOrphan = true;
            var flat = new GpuParticles2D { Lifetime = 0.1, SpeedScale = 0.5 };
            var spatial = new GpuParticles3D { Lifetime = 0.1 };
            var cpu2 = new CpuParticles2D { Lifetime = 0.1 };
            var cpu3 = new CpuParticles3D { Lifetime = 0.1 };
            var burst = new GpuParticles2D { Emitting = false, OneShot = true, Lifetime = 0.07 };
            foreach (var node in new Node[] { flat, spatial, cpu2, cpu3, burst }) plume.AddChild(node);
            burst.Emitting = true;
            NativeEffect.TrackHierarchy(plume);
            NativeEffect.TrackHierarchy(plume);
            Check(plume.GetComponentsInChildren<NativeEffect>().Count() == 5, "Idempotent native discovery");
            parent.Destroy();
            Check(plume.Parent == this && !flat.Emitting && !spatial.Emitting && !cpu2.Emitting && !cpu3.Emitting &&
                burst.Emitting, "Orphan stops loops and preserves a pending one-shot");
            await Frames(9);
            Check(!plume.IsDestroyed && flat.GetComponent<NativeEffect>().IsActive &&
                !spatial.GetComponent<NativeEffect>().IsActive, "Scaled GPU tail");
            await Frames(16);
            Check(!IsInstanceValid(plume), "Release after native particles finish");

            var owner = new Node();
            AddChild(owner);
            owner.AddComponent<TemporaryEffect>().DestroyAfterSeconds = 0;
            var animator = new AnimationPlayer();
            owner.AddChild(animator);
            var clips = new AnimationLibrary();
            var repeat = new Animation { LoopMode = Animation.LoopModeEnum.Linear };
            clips.AddAnimation("repeat", repeat);
            clips.AddAnimation("once", new Animation { Length = 0.12f });
            animator.AddAnimationLibrary("", clips);
            var tracking = animator.AddComponent<NativeEffect>();
            animator.Play("repeat");
            Effect.DisableLoopingEffects(owner);
            Check(!tracking.IsActive && repeat.LoopMode == Animation.LoopModeEnum.Linear, "Preserve shared animation");
            animator.Play("once");
            Effect.DisableLoopingEffects(owner);
            await Frames(3);
            Check(tracking.IsActive && !owner.IsDestroyed, "One-shot animation keeps owner alive");
            await Frames(10);
            Check(!IsInstanceValid(owner), "Animation completion releases owner");

            var players = new Node();
            AddChild(players);
            var loop = new AudioStreamWav { Data = new byte[80000], MixRate = 8000,
                LoopMode = AudioStreamWav.LoopModeEnum.Forward, LoopEnd = 80000 };
            var clip = new AudioStreamWav { Data = new byte[80000], MixRate = 8000 };
            var ui = new AudioStreamPlayer { Stream = clip };
            var stereo = new AudioStreamPlayer2D { Stream = loop };
            var surround = new AudioStreamPlayer3D { Stream = loop };
            players.AddChild(ui);
            players.AddChild(stereo);
            players.AddChild(surround);
            NativeEffect.TrackHierarchy(players);
            ui.Play();
            stereo.Play();
            surround.Play();
            await Frames(3);
            Check(players.GetComponentsInChildren<NativeEffect>().Count(effect => effect.IsActive) == 3,
                "Track all player types");
            Effect.DisableLoopingEffects(players);
            Check(ui.Playing && !stereo.Playing && !surround.Playing && loop.LoopMode == AudioStreamWav.LoopModeEnum.Forward,
                "Stop looping playback without changing shared audio or cutting off one-shots");
            ui.Stop();
            GD.Print("IRON_GAMEPLAY_EFFECTS_PASS");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            GetTree().Quit(1);
        }
    }
}
