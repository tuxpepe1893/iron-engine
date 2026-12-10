using System;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;
using GodotTools.Internals;
using static GodotTools.Internals.Globals;
using File = GodotTools.Utils.File;

namespace GodotTools.Build
{
    public partial class MSBuildPanel : EditorDock, ISerializationListener
    {
#nullable disable
        private MenuButton _buildMenuButton;
        private Button _openLogsFolderButton;
        private Label _reloadStatus;

        private BuildProblemsView _problemsView;
        private BuildOutputView _outputView;
#nullable enable

        public BuildInfo? LastBuildInfo { get; private set; }
        public bool IsBuildingOngoing { get; private set; }
        public BuildResult? BuildResult { get; private set; }

        private readonly object _pendingBuildLogTextLock = new object();
        private readonly StringBuilder _pendingBuildLogText = new StringBuilder();
        private string _remoteReloadStatus = string.Empty;
        private string _remoteReloadDiagnostic = string.Empty;
        private int _remoteReloadSessionId = -1;

        private bool _reloadProblemsShown;
        private Iron.HotReload.ReloadReport? _lastShownReport;

        /// <summary>A running game reported a reload: show the delta-or-swap decision, the timings, and any errors as clickable problems.</summary>
        public void SetRemoteReloadReport(int sessionId, Iron.HotReload.ReloadReport report)
        {
            _remoteReloadSessionId = sessionId;
            _remoteReloadStatus = " | " + string.Format(CultureInfo.InvariantCulture, "Game {0}: {1}".TTR(), sessionId, GetReloadHeadline(report));
            _remoteReloadDiagnostic = "\n" + string.Format(CultureInfo.InvariantCulture, "Game {0}: ".TTR(), sessionId) + GetReloadDetails(report);
            if (_reloadStatus != null) _reloadStatus.Visible = true;
            ShowReloadProblems(report);
        }

        private static string GetReloadHeadline(Iron.HotReload.ReloadReport report)
        {
            double milliseconds = (report.SaveToApplied > TimeSpan.Zero ? report.SaveToApplied : report.Stages.Total).TotalMilliseconds;
            string time = Iron.HotReload.ReloadReport.FormatDuration(milliseconds);
            int errors = 0;
            foreach (var diagnostic in report.Diagnostics)
            {
                if (diagnostic.IsError)
                    errors++;
            }
            return report.Result.Status switch
            {
                Iron.HotReload.ReloadStatus.Applied when report.Kind == Iron.HotReload.ReloadReport.KindDelta => string.Format(CultureInfo.InvariantCulture, "Hot reloaded (delta) {0}".TTR(), time),
                Iron.HotReload.ReloadStatus.Applied => string.Format(CultureInfo.InvariantCulture, "Reloaded (swap) {0}".TTR(), time),
                Iron.HotReload.ReloadStatus.Rejected or Iron.HotReload.ReloadStatus.Faulted when errors > 0 => string.Format(CultureInfo.InvariantCulture, "Reload failed: {0} errors".TTR(), errors),
                _ => GetReloadStatusText(report.Result.Status),
            };
        }

        private static string GetReloadDetails(Iron.HotReload.ReloadReport report)
        {
            var text = new StringBuilder();
            text.Append(report.Result.Generation);
            if (!string.IsNullOrEmpty(report.Kind) && report.Kind != Iron.HotReload.ReloadReport.KindNone)
                text.Append(" (").Append(report.Kind).Append(')');
            text.Append('\n').Append(report.Stages);
            if (!string.IsNullOrEmpty(report.Reason))
                text.Append('\n').Append(report.Reason);
            if (!string.IsNullOrEmpty(report.Result.Diagnostic) && report.Result.Diagnostic != report.Reason)
                text.Append('\n').Append(report.Result.Diagnostic);
            foreach (var note in report.MigrationNotes)
                text.Append('\n').Append(note.Severity).Append(": ").Append(note.Message);
            return text.ToString();
        }

        // Compile errors of a reload appear in the problems view next to the editor's own build output, so a click opens the line.
        private void ShowReloadProblems(Iron.HotReload.ReloadReport report)
        {
            if (_problemsView == null || ReferenceEquals(_lastShownReport, report))
                return;
            _lastShownReport = report;
            if (IsBuildingOngoing)
                return;

            bool failed = report.Result.Status is Iron.HotReload.ReloadStatus.Rejected or Iron.HotReload.ReloadStatus.Faulted;
            var items = new System.Collections.Generic.List<Iron.HotReload.ReloadDiagnostic>();
            if (failed)
                items.AddRange(report.Diagnostics);
            foreach (var note in report.MigrationNotes)
                if (note.Severity != "info")
                    items.Add(note);
            // Notes of a successful swap never replace the output of a build the developer ran: only a failed reload does.
            if (!failed && BuildResult != null && !_reloadProblemsShown)
                return;
            if (items.Count > 0)
            {
                var diagnostics = new System.Collections.Generic.List<BuildDiagnostic>();
                foreach (var item in items)
                {
                    diagnostics.Add(new BuildDiagnostic
                    {
                        Type = item.IsError ? BuildDiagnostic.DiagnosticType.Error : BuildDiagnostic.DiagnosticType.Warning,
                        File = item.File,
                        Line = item.Line,
                        Column = item.Column,
                        Code = item.Id,
                        Message = item.Message,
                        ProjectFile = item.File != null ? GodotSharpDirs.ProjectCsProjPath : null,
                    });
                }
                _problemsView.SetDiagnostics(diagnostics);
                _reloadProblemsShown = true;
                UpdateBuildStateIcon();
            }
            else if (_reloadProblemsShown)
            {
                _problemsView.Clear();
                _reloadProblemsShown = false;
                UpdateBuildStateIcon();
            }
        }

        public void SetRemoteReloadStatus(int sessionId, string status, string generation, double milliseconds, string diagnostic, double buildMilliseconds)
        {
            _remoteReloadSessionId = sessionId;
            // The game sends the ReloadStatus name.
            string statusText = Enum.TryParse(status, out Iron.HotReload.ReloadStatus parsed) ? GetReloadStatusText(parsed) : status;
            _remoteReloadStatus = " | " + string.Format(CultureInfo.InvariantCulture, "Game {0}: {1}".TTR(), sessionId, statusText);
            _remoteReloadDiagnostic = "\n" + string.Format(CultureInfo.InvariantCulture, "Game {0}: {1}, build {2:F1} ms, pause {3:F1} ms".TTR(), sessionId, generation, buildMilliseconds, milliseconds) + "\n" + diagnostic;
            if (_reloadStatus != null) _reloadStatus.Visible = true;
        }

        private static string GetReloadStatusText(Iron.HotReload.ReloadStatus status)
        {
            return status switch
            {
                Iron.HotReload.ReloadStatus.Disabled => "Disabled".TTR(),
                Iron.HotReload.ReloadStatus.Idle => "Idle".TTR(),
                Iron.HotReload.ReloadStatus.Building => "Building".TTR(),
                Iron.HotReload.ReloadStatus.WaitingForSafePoint => "Waiting for a safe point".TTR(),
                Iron.HotReload.ReloadStatus.Reloading => "Reloading".TTR(),
                Iron.HotReload.ReloadStatus.Applied => "Applied".TTR(),
                Iron.HotReload.ReloadStatus.Rejected => "Rejected".TTR(),
                Iron.HotReload.ReloadStatus.Faulted => "Faulted".TTR(),
                _ => status.ToString(),
            };
        }

        public void ClearRemoteReloadStatus(int sessionId)
        {
            if (_remoteReloadSessionId != sessionId) return;
            _remoteReloadSessionId = -1;
            _remoteReloadStatus = string.Empty;
            _remoteReloadDiagnostic = string.Empty;
            if (_reloadStatus == null) return;
            _reloadStatus.Visible = Godot.Bridge.DevelopmentReload.Enabled;
            _Process(0);
        }

        public void UpdateBuildStateIcon()
        {
            Texture2D? icon = null;
            if (IsBuildingOngoing)
                icon = GetThemeIcon("Stop", "EditorIcons");
            else if (_problemsView.WarningCount > 0 && _problemsView.ErrorCount > 0)
                icon = GetThemeIcon("ErrorWarning", "EditorIcons");
            else if (_problemsView.ErrorCount > 0)
                icon = GetThemeIcon("Error", "EditorIcons");
            else if (_problemsView.WarningCount > 0)
                icon = GetThemeIcon("Warning", "EditorIcons");

            DockIcon = icon;
            ForceShowIcon = icon != null;
        }

        private enum BuildMenuOptions
        {
            BuildProject,
            RebuildProject,
            CleanProject,
            ToggleHotReload,
            ToggleFastReload,
            ToggleInProcessCompiler,
        }

        private const string HotReloadEnabledSetting = "dotnet/hot_reload/enabled";
        private const string HotReloadDeltaSetting = "dotnet/hot_reload/delta_updates";
        private const string HotReloadCompilerSetting = "dotnet/hot_reload/compiler";

        // Project settings are read when the game and the editor start, so a change applies from the next run.
        private void ToggleHotReloadSetting(BuildMenuOptions option)
        {
            switch (option)
            {
                case BuildMenuOptions.ToggleHotReload:
                    ProjectSettings.SetSetting(HotReloadEnabledSetting, !ProjectSettings.GetSetting(HotReloadEnabledSetting, true).AsBool());
                    break;
                case BuildMenuOptions.ToggleFastReload:
                    ProjectSettings.SetSetting(HotReloadDeltaSetting, !ProjectSettings.GetSetting(HotReloadDeltaSetting, true).AsBool());
                    break;
                case BuildMenuOptions.ToggleInProcessCompiler:
                    // "auto" uses the in-process compiler whenever the build ships it; "dotnet" always runs dotnet build.
                    ProjectSettings.SetSetting(HotReloadCompilerSetting,
                        ProjectSettings.GetSetting(HotReloadCompilerSetting, "auto").AsString() == "dotnet" ? "auto" : "dotnet");
                    break;
            }
            ProjectSettings.Save();
            UpdateHotReloadMenuChecks();
        }

        private void UpdateHotReloadMenuChecks()
        {
            var menu = _buildMenuButton?.GetPopup();
            if (menu == null)
                return;
            menu.SetItemChecked(menu.GetItemIndex((int)BuildMenuOptions.ToggleHotReload), ProjectSettings.GetSetting(HotReloadEnabledSetting, true).AsBool());
            menu.SetItemChecked(menu.GetItemIndex((int)BuildMenuOptions.ToggleFastReload), ProjectSettings.GetSetting(HotReloadDeltaSetting, true).AsBool());
            menu.SetItemChecked(menu.GetItemIndex((int)BuildMenuOptions.ToggleInProcessCompiler), ProjectSettings.GetSetting(HotReloadCompilerSetting, "auto").AsString() != "dotnet");
        }

        private void BuildMenuOptionPressed(long id)
        {
            switch ((BuildMenuOptions)id)
            {
                case BuildMenuOptions.BuildProject:
                    BuildProject();
                    break;

                case BuildMenuOptions.RebuildProject:
                    RebuildProject();
                    break;

                case BuildMenuOptions.CleanProject:
                    CleanProject();
                    break;

                case BuildMenuOptions.ToggleHotReload:
                case BuildMenuOptions.ToggleFastReload:
                case BuildMenuOptions.ToggleInProcessCompiler:
                    ToggleHotReloadSetting((BuildMenuOptions)id);
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(id), id, "Invalid build menu option");
            }
        }

        public void BuildProject()
        {
            if (Godot.Bridge.DevelopmentReload.Enabled && Iron.HotReload.HotReload.Status != Iron.HotReload.ReloadStatus.Disabled)
            {
                Iron.HotReload.HotReload.RequestReload();
                return;
            }
            if (!File.Exists(GodotSharpDirs.ProjectCsProjPath))
                return; // No project to build.

            if (!BuildManager.BuildProjectBlocking("Debug"))
                return; // Build failed.

            // Notify running game for hot-reload.
            Internal.EditorDebuggerNodeReloadScripts();

            // Hot-reload in the editor.
            GodotSharpEditor.Instance.GetNode<HotReloadAssemblyWatcher>("HotReloadAssemblyWatcher").RestartTimer();

            if (Internal.IsAssembliesReloadingNeeded())
            {
                BuildManager.UpdateLastValidBuildDateTime();
                Internal.ReloadAssemblies();
            }
        }

        private void RebuildProject()
        {
            if (!File.Exists(GodotSharpDirs.ProjectCsProjPath))
                return; // No project to build.

            if (!BuildManager.BuildProjectBlocking("Debug", rebuild: true))
                return; // Build failed.

            // Notify running game for hot-reload.
            Internal.EditorDebuggerNodeReloadScripts();

            // Hot-reload in the editor.
            GodotSharpEditor.Instance.GetNode<HotReloadAssemblyWatcher>("HotReloadAssemblyWatcher").RestartTimer();

            if (Internal.IsAssembliesReloadingNeeded())
            {
                BuildManager.UpdateLastValidBuildDateTime();
                Internal.ReloadAssemblies();
            }
        }

        private void CleanProject()
        {
            if (!File.Exists(GodotSharpDirs.ProjectCsProjPath))
                return; // No project to build.

            _ = BuildManager.CleanProjectBlocking("Debug");
        }

        private void OpenLogsFolder() => OS.ShellOpen(
            $"file://{GodotSharpDirs.LogsDirPathFor("Debug")}"
        );

        private void BuildLaunchFailed(BuildInfo buildInfo, string cause)
        {
            IsBuildingOngoing = false;
            BuildResult = Build.BuildResult.Error;

            _problemsView.Clear();
            _reloadProblemsShown = false;
            _outputView.Clear();

            var diagnostic = new BuildDiagnostic
            {
                Type = BuildDiagnostic.DiagnosticType.Error,
                Message = cause,
            };

            _problemsView.SetDiagnostics(new[] { diagnostic });

            UpdateBuildStateIcon();
        }

        private void BuildStarted(BuildInfo buildInfo)
        {
            LastBuildInfo = buildInfo;
            IsBuildingOngoing = true;
            BuildResult = null;

            _problemsView.Clear();
            _reloadProblemsShown = false;
            _outputView.Clear();

            _problemsView.UpdateProblemsView();

            UpdateBuildStateIcon();
        }

        private void BuildFinished(BuildResult result)
        {
            IsBuildingOngoing = false;
            BuildResult = result;

            string csvFile = Path.Combine(LastBuildInfo!.LogsDirPath, BuildManager.MsBuildIssuesFileName);
            _problemsView.SetDiagnosticsFromFile(csvFile);

            _problemsView.UpdateProblemsView();

            UpdateBuildStateIcon();
        }

        private void UpdateBuildLogText()
        {
            lock (_pendingBuildLogTextLock)
            {
                _outputView.Append(_pendingBuildLogText.ToString());
                _pendingBuildLogText.Clear();
            }
        }

        private void StdOutputReceived(string? text)
        {
            lock (_pendingBuildLogTextLock)
            {
                if (_pendingBuildLogText.Length == 0)
                    CallDeferred(nameof(UpdateBuildLogText));
                _pendingBuildLogText.AppendLine(text);
            }
        }

        private void StdErrorReceived(string? text)
        {
            lock (_pendingBuildLogTextLock)
            {
                if (_pendingBuildLogText.Length == 0)
                    CallDeferred(nameof(UpdateBuildLogText));
                _pendingBuildLogText.AppendLine(text);
            }
        }

        public MSBuildPanel()
        {
            Name = "MSBuild".TTR();
            IconName = "BuildCSharp";
            DefaultSlot = EditorDock.DockSlot.Bottom;
            AvailableLayouts = DockLayout.Horizontal | DockLayout.Floating;
            Global = false;
            Transient = true;
        }

        public override void _Process(double delta)
        {
            if (_reloadStatus == null || !_reloadStatus.Visible) return;
            var report = Iron.HotReload.ReloadReport.Last;
            // Busy states win over the last result; once idle again the newest result is the headline.
            var status = Iron.HotReload.HotReload.Status;
            bool busy = status is Iron.HotReload.ReloadStatus.Building or Iron.HotReload.ReloadStatus.Reloading or Iron.HotReload.ReloadStatus.WaitingForSafePoint;
            _reloadStatus.Text = string.Format(CultureInfo.InvariantCulture, "C# reload: {0}".TTR(), report != null && !busy ? GetReloadHeadline(report) : GetReloadStatusText(status));
            _reloadStatus.TooltipText = report == null ? "" : GetReloadDetails(report);
            if (report != null)
                ShowReloadProblems(report);
            _reloadStatus.Text += _remoteReloadStatus;
            _reloadStatus.TooltipText += _remoteReloadDiagnostic;
        }

        public override void _Ready()
        {
            base._Ready();

            var bottomPanelStylebox = EditorInterface.Singleton.GetBaseControl().GetThemeStylebox("BottomPanel", "EditorStyles");
            AddThemeConstantOverride("margin_top", -(int)bottomPanelStylebox.ContentMarginTop);
            AddThemeConstantOverride("margin_left", -(int)bottomPanelStylebox.ContentMarginLeft);
            AddThemeConstantOverride("margin_right", -(int)bottomPanelStylebox.ContentMarginRight);

            var tabs = new TabContainer();
            AddChild(tabs);

            var tabActions = new HBoxContainer
            {
                SizeFlagsVertical = SizeFlags.ExpandFill,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                Alignment = BoxContainer.AlignmentMode.End,
            };
            tabActions.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            tabs.GetTabBar().AddChild(tabActions);

            _buildMenuButton = new MenuButton
            {
                TooltipText = "Build".TTR(),
                Flat = true,
            };
            tabActions.AddChild(_buildMenuButton);
            // Labels ignore the mouse by default; pass it so the reload details tooltip shows.
            _reloadStatus = new Label
            {
                Visible = Godot.Bridge.DevelopmentReload.Enabled,
                MouseFilter = MouseFilterEnum.Pass,
            };
            tabActions.AddChild(_reloadStatus);

            var buildMenu = _buildMenuButton.GetPopup();
            buildMenu.AddItem("Build Project".TTR(), (int)BuildMenuOptions.BuildProject);
            buildMenu.AddItem("Rebuild Project".TTR(), (int)BuildMenuOptions.RebuildProject);
            buildMenu.AddItem("Clean Project".TTR(), (int)BuildMenuOptions.CleanProject);
            buildMenu.AddSeparator("C# Hot Reload (applies to the next run)".TTR());
            buildMenu.AddCheckItem("Hot Reload on Save".TTR(), (int)BuildMenuOptions.ToggleHotReload);
            buildMenu.AddCheckItem("Fast Updates for Method Bodies".TTR(), (int)BuildMenuOptions.ToggleFastReload);
            buildMenu.AddCheckItem("In-Process Compiler".TTR(), (int)BuildMenuOptions.ToggleInProcessCompiler);
            UpdateHotReloadMenuChecks();
            buildMenu.IdPressed += BuildMenuOptionPressed;

            _openLogsFolderButton = new Button
            {
                TooltipText = "Show Logs in File Manager".TTR(),
                Flat = true,
            };
            _openLogsFolderButton.Pressed += OpenLogsFolder;
            tabActions.AddChild(_openLogsFolderButton);

            _problemsView = new BuildProblemsView();
            tabs.AddChild(_problemsView);

            _outputView = new BuildOutputView();
            tabs.AddChild(_outputView);

            UpdateTheme();

            AddBuildEventListeners();
        }

        public override void _Notification(int what)
        {
            base._Notification(what);

            if (what == NotificationThemeChanged)
            {
                UpdateTheme();
            }
        }

        private void UpdateTheme()
        {
            // Nodes will be null until _Ready is called.
            if (_buildMenuButton == null)
                return;

            _buildMenuButton.Icon = GetThemeIcon("BuildCSharp", "EditorIcons");
            _openLogsFolderButton.Icon = GetThemeIcon("Filesystem", "EditorIcons");
        }

        private void AddBuildEventListeners()
        {
            BuildManager.BuildLaunchFailed += BuildLaunchFailed;
            BuildManager.BuildStarted += BuildStarted;
            BuildManager.BuildFinished += BuildFinished;
            // StdOutput/Error can be received from different threads, so we need to use CallDeferred.
            BuildManager.StdOutputReceived += StdOutputReceived;
            BuildManager.StdErrorReceived += StdErrorReceived;
        }

        public void OnBeforeSerialize()
        {
            // In case it didn't update yet. We don't want to have to serialize any pending output.
            UpdateBuildLogText();

            // NOTE:
            // Currently, GodotTools is loaded in its own load context. This load context is not reloaded, but the script still are.
            // Until that changes, we need workarounds like this one because events keep strong references to disposed objects.
            BuildManager.BuildLaunchFailed -= BuildLaunchFailed;
            BuildManager.BuildStarted -= BuildStarted;
            BuildManager.BuildFinished -= BuildFinished;
            // StdOutput/Error can be received from different threads, so we need to use CallDeferred
            BuildManager.StdOutputReceived -= StdOutputReceived;
            BuildManager.StdErrorReceived -= StdErrorReceived;
        }

        public void OnAfterDeserialize()
        {
            AddBuildEventListeners(); // Re-add them.
        }
    }
}
