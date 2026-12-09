using Godot;
using GodotTools.Build;
using GodotTools.Internals;
using JetBrains.Annotations;

namespace GodotTools
{
    public partial class HotReloadAssemblyWatcher : Node
    {
#nullable disable
        private Timer _watchTimer;
#nullable enable

        // With C# hot reload on, the reload source (the in-process compiler or the project watcher) owns builds and
        // reloads. Polling the assembly's timestamp and reloading on focus would race it, so the classic path is
        // only for projects that have hot reload turned off.
        private static bool HotReloadOwnsReloads => Iron.HotReload.HotReload.Status != Iron.HotReload.ReloadStatus.Disabled;

        public override void _Notification(int what)
        {
            if (what == Node.NotificationWMWindowFocusIn)
            {
                if (HotReloadOwnsReloads)
                    return;

                RestartTimer();

                if (Internal.IsAssembliesReloadingNeeded())
                {
                    BuildManager.UpdateLastValidBuildDateTime();
                    Internal.ReloadAssemblies();
                }
            }
        }

        private void TimerTimeout()
        {
            if (HotReloadOwnsReloads)
            {
                _watchTimer.Stop();
                return;
            }

            if (Internal.IsAssembliesReloadingNeeded())
            {
                BuildManager.UpdateLastValidBuildDateTime();
                Internal.ReloadAssemblies();
            }
        }

        [UsedImplicitly]
        public void RestartTimer()
        {
            if (HotReloadOwnsReloads)
                return;

            // A window focus event can arrive while the editor shuts down, after this node left the tree.
            if (_watchTimer == null || !_watchTimer.IsInsideTree())
                return;

            _watchTimer.Stop();
            _watchTimer.Start();
        }

        public override void _Ready()
        {
            base._Ready();

            _watchTimer = new Timer
            {
                OneShot = false,
                WaitTime = 0.5f
            };
            _watchTimer.Timeout += TimerTimeout;
            AddChild(_watchTimer);
            _watchTimer.Start();
        }
    }
}
