using Godot;
using Iron.Gameplay;
using System;
using System.Threading;
using System.Threading.Tasks;

public partial class DelaysTest : Node
{
    private partial class Probe : Component
    {
        public Task Wait(float seconds, CancellationToken ct = default) => Task.DelaySeconds(seconds, ct);
        public Task WaitMs(int ms) => Task.Delay(ms);
    }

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
        var tree = GetTree();
        var scale = Engine.TimeScale;
        try
        {
            var owner = new Node();
            AddChild(owner);
            var probe = owner.AddComponent<Probe>();
            int calls = 0;
            using var cancel = new CancellationTokenSource();
            probe.Invoke(0.02f, () => calls += 10, cancel.Token);
            var canceled = probe.Wait(10, cancel.Token);
            cancel.Cancel();
            probe.Invoke(0.05f, () => calls++);
            var wait = probe.WaitMs(50);
            tree.Paused = true;
            await Frames(6);
            Check(canceled.IsCanceled && !wait.IsCompleted && calls == 0, "Cancellation and paused clock");
            tree.Paused = false;
            Engine.TimeScale = 0.25;
            await Frames(6);
            Check(!wait.IsCompleted && calls == 0, "Scaled clock");
            Engine.TimeScale = 1;
            await Frames(6);
            Check(wait.IsCompletedSuccessfully && calls == 1, "One delayed callback");

            probe.Invoke(0.02f, () => calls++);
            probe.Enabled = false;
            var disabledWait = probe.Wait(0.02f);
            await Frames(5);
            Check(disabledWait.IsCompletedSuccessfully && calls == 1, "Inactive callback suppressed");
            probe.Enabled = true;
            var previous = probe.Wait(10);
            owner.ProcessMode = ProcessModeEnum.Disabled;
            owner.ProcessMode = ProcessModeEnum.Inherit;
            await Frames(2);
            Check(previous.IsCanceled && probe.Wait(0).IsCompletedSuccessfully, "Owner activation lifetime");

            probe.Invoke(0.02f, () => calls++);
            var destroyed = probe.Wait(10);
            probe.Destroy();
            var another = owner.AddComponent<Probe>();
            var deleted = another.Wait(10);
            another.Invoke(0.02f, () => calls++);
            owner.QueueFree();
            await Frames(5);
            Check(destroyed.IsCanceled && deleted.IsCanceled && calls == 1, "Component and owner deletion");
            GD.Print("IRON_GAMEPLAY_DELAYS_PASS");
            tree.Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            tree.Quit(1);
        }
        finally
        {
            Engine.TimeScale = scale;
            tree.Paused = false;
        }
    }
}
