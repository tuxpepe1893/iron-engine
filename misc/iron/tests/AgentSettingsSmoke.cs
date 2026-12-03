using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

[Tool]
public partial class AgentSettingsSmoke : EditorPlugin
{
    private Node pane;
    private static IEnumerable<Node> Walk(Node node) { yield return node; foreach (Node child in node.GetChildren()) foreach (Node descendant in Walk(child)) yield return descendant; }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private async Task Wait(Func<bool> condition, string message) { for (int i = 0; i < 300; i++) { if (condition()) return; await ToSignal(GetTree().CreateTimer(0.05), SceneTreeTimer.SignalName.Timeout); } throw new Exception(message + ": " + string.Join(" | ", Walk(pane).OfType<Label>().Select(l => l.Text))); }
    private Button Button(string text) => Walk(pane).OfType<Button>().First(b => b.Text == text);
    private bool Status(string text) => Walk(pane).OfType<Label>().Any(l => l.Text.Contains(text));
    private static void Choose(OptionButton button, string text) { int index = Enumerable.Range(0, button.ItemCount).FirstOrDefault(i => button.GetItemText(i).Replace("…", "...") == text.Replace("…", "..."), -1); if (index < 0) throw new Exception("Missing " + text + " in " + string.Join(" | ", Enumerable.Range(0, button.ItemCount).Select(button.GetItemText))); button.Select(index); button.EmitSignal(OptionButton.SignalName.ItemSelected, index); }
    private static void Browse(Tree tree, string provider)
    {
        for (var item = tree.GetRoot().GetFirstChild(); item != null; item = item.GetNext())
        {
            if (item.GetMetadata(0).AsString() != provider) continue;
            item.Select(0, true);
            tree.EmitSignal(Tree.SignalName.ItemSelected);
            return;
        }
        throw new Exception("Missing provider row " + provider);
    }
    private static string ActiveProvider(string home)
    {
        using var saved = JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(home, "providers.json")));
        return saved.RootElement.GetProperty("active_provider").GetString();
    }

    public override void _EnterTree() { GD.Print("AGENT_SETTINGS_START"); Run(); }

    private async void Run()
    {
        try
        {
            await ToSignal(GetTree().CreateTimer(3), SceneTreeTimer.SignalName.Timeout);
            pane = Walk(GetTree().Root).First(n => n.GetClass() == "AgentSettings");
            Require(pane.Name == "AI", "AI tab name");
            var dialog = pane.GetParent().GetParent() as Window;
            dialog.PopupCentered();
            var tabs = (TabContainer)pane.GetParent();
            tabs.CurrentTab = tabs.GetTabIdxFromControl((Control)pane);
            var choices = Walk(pane).OfType<OptionButton>().ToArray();
            var provider = choices[0];
            var picker = choices[1];
            var effort = choices[2];
            var providers = Walk(pane).OfType<Tree>().Single();
            var fields = Walk(pane).OfType<LineEdit>().ToArray();
            var model = fields.First(f => f.PlaceholderText.Contains("CLI default"));

            await Wait(() => !Button("Refresh Models").Disabled, "Codex account check");
            Button("Refresh Models").EmitSignal(BaseButton.SignalName.Pressed);
            await Wait(() => !Button("Refresh Models").Disabled && Status("Loaded "), "Codex models");
            Require(Status("Loaded "), "Codex model discovery");
            Require(picker.ItemCount > 2, "Codex choices populated");
            bool live = System.Environment.GetEnvironmentVariable("IRON_AGENT_SETTINGS_INSTALLED") == "1";
            if (!live) {
                Choose(picker, "Codex Second");
                Require(model.Text == "codex-second", "Paginated model selection");
                Require(effort.ItemCount == 3, "Model-supported reasoning efforts");
                Choose(effort, "High");
                string failure = System.IO.Path.Combine(System.Environment.GetEnvironmentVariable("IRON_ENGINE_AI_HOME"), "fail-models");
                System.IO.File.WriteAllText(failure, "1");
                Button("Refresh Models").EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(() => !Button("Refresh Models").Disabled, "Failed model refresh exits");
                Require(model.Text == "codex-second" && picker.ItemCount == 4, "Refresh failure preserves existing choices");
                System.IO.File.Delete(failure);
                Choose(picker, "Codex First");
                Require(model.Text == "codex-first", "Existing picker remains usable after a failed refresh");
                Choose(picker, "CLI Default");
                Require(model.Text == "" && effort.Selected == 0, "CLI defaults restored");
            }
            Choose(picker, "Custom Model...");
            Require(model.Visible, "Custom model input shown");
            model.Text = "gpt-test";
            model.EmitSignal(LineEdit.SignalName.TextSubmitted, model.Text);
            Choose(effort, "High");

            string home = System.Environment.GetEnvironmentVariable("IRON_ENGINE_AI_HOME");
            Require(ActiveProvider(home) == "codex", "Codex remains the initial saved default");
            Browse(providers, "cursor");
            await Wait(() => !Button("Refresh Models").Disabled, "Browsed Cursor models");
            Require(providers.GetSelected().GetMetadata(0).AsString() == "cursor", "Cursor row selected for editing");
            Require(provider.GetItemText(provider.Selected) == "Codex CLI", "Browsing a provider preserves the displayed default");
            Require(ActiveProvider(home) == "codex", "Browsing a provider preserves the saved default");
            Require(Walk(pane).OfType<Label>().Any(label => label.Text == "Cursor Agent"), "Browsed row loads the Cursor form");
            Choose(picker, "Custom Model...");
            model.Text = "cursor-browse-test";
            model.EmitSignal(LineEdit.SignalName.TextSubmitted, model.Text);
            using (var saved = JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(home, "providers.json"))))
            {
                Require(saved.RootElement.GetProperty("active_provider").GetString() == "codex", "Editing an alternative provider preserves the saved default");
                Require(saved.RootElement.GetProperty("cursor").GetProperty("model").GetString() == "cursor-browse-test", "Alternative provider model is saved independently");
            }
            Require(provider.GetItemText(provider.Selected) == "Codex CLI", "Editing an alternative provider preserves the displayed default");
            dialog.Hide();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            dialog.PopupCentered();
            tabs.CurrentTab = tabs.GetTabIdxFromControl((Control)pane);
            await Wait(() => !Button("Refresh Models").Disabled, "Reopened default Codex models");
            Require(provider.GetItemText(provider.Selected) == "Codex CLI" && ActiveProvider(home) == "codex", "Reopening restores the persisted default");
            Require(providers.GetSelected().GetMetadata(0).AsString() == "codex", "Reopened provider row matches the default");
            Require(Walk(pane).OfType<Label>().Any(label => label.Text == "Codex CLI") && model.Text == "gpt-test", "Reopened form matches the selected default row");
            Require(effort.GetSelectedMetadata().AsString() == "high", "Reopening preserves the default provider reasoning effort");

            Choose(provider, "Agy CLI");
            await Wait(() => !Button("Refresh Models").Disabled, "Agy models");
            Require(ActiveProvider(home) == "agy" && providers.GetSelected().GetMetadata(0).AsString() == "agy", "Explicit default selection persists and selects its provider row");
            Require(Status("Loaded ") && picker.ItemCount > 2, "Agy models populated");
            if (!live) { Choose(picker, "Agy Second"); Require(model.Text == "agy-second", "Agy model selection"); }
            Choose(picker, "Custom Model...");
            Require(Button("Log In").Disabled && Button("Log Out").Disabled, "Agy owns authentication");
            model.Text = "agy-test";
            model.EmitSignal(LineEdit.SignalName.TextSubmitted, model.Text);
            Choose(effort, "High");

            Choose(provider, "Cursor Agent");
            await Wait(() => !Button("Refresh Models").Disabled, "Cursor models");
            Require(Status("Loaded ") && picker.ItemCount > 2, "Cursor models populated");
            if (!live) { Choose(picker, "Cursor Second"); Require(model.Text == "cursor-second", "Cursor model selection"); }
            Choose(picker, "Custom Model...");
            Require(effort.Disabled, "Cursor uses model parameter overrides for effort");
            model.Text = "cursor-test";
            model.EmitSignal(LineEdit.SignalName.TextSubmitted, model.Text);

            using (var saved = JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(home, "providers.json"))))
            {
                Require(saved.RootElement.GetProperty("active_provider").GetString() == "cursor", "Default provider saved");
                Require(saved.RootElement.GetProperty("codex").GetProperty("model").GetString() == "gpt-test", "Codex model saved");
                Require(saved.RootElement.GetProperty("codex").GetProperty("effort").GetString() == "high", "Codex effort saved");
                Require(saved.RootElement.GetProperty("agy").GetProperty("model").GetString() == "agy-test", "Agy model saved");
                Require(saved.RootElement.GetProperty("cursor").GetProperty("model").GetString() == "cursor-test", "Cursor model saved");
            }
            Choose(provider, "Codex CLI");
            await Wait(() => !Button("Refresh Models").Disabled, "Restored Codex models");
            Require(model.Text == "gpt-test" && model.Visible, "Custom model survives provider switches");
            Require(effort.GetSelectedMetadata().AsString() == "high", "Reasoning survives provider switches");
            Require(ActiveProvider(home) == "codex" && providers.GetSelected().GetMetadata(0).AsString() == "codex", "Explicit default restore persists and selects its provider row");
            dialog.Hide();
            GD.Print("AGENT_SETTINGS_PASS: host Codex default, independent provider browsing/editing, explicit default persistence, close/reopen row/form alignment, Agy and Cursor alternatives, live model menus, pagination, default/custom selection, reasoning and saved preferences");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("AGENT_SETTINGS_FAIL: " + error);
            GetTree().Quit(1);
        }
    }
}
