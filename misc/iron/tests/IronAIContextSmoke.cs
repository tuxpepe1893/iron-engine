using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

[Tool]
public partial class IronAIContextSmoke : EditorPlugin
{
    private Window dialog;
    private Node3D target;
    private Node3D scriptless;
    private bool live = System.Environment.GetEnvironmentVariable("IRON_AI_LIVE") == "1";
    private static IEnumerable<Node> Walk(Node n) { yield return n; foreach (Node c in n.GetChildren(true)) foreach (Node d in Walk(c)) yield return d; }
    private static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    private async Task Wait(Func<bool> check, string message, int ticks = 200) {
        for (int i=0; i<ticks; i++) { if(check()) return; await ToSignal(GetTree().CreateTimer(0.05), SceneTreeTimer.SignalName.Timeout); }
        throw new Exception(message);
    }
    private Button Button(string label) => Walk(dialog).OfType<Button>().First(b => b.Text == label);
    private TextEdit Prompt => Walk(dialog).OfType<TextEdit>().First(t => t.Editable);
    private bool Status(string text) => Walk(dialog).OfType<Label>().Any(l => l.Text.Contains(text));
    private Tree TaskTree => Walk(GetTree().Root).OfType<Tree>().First(t => t.Name == "AITasks");
    private void Choose(PopupMenu menu, string text) {
        int index=Enumerable.Range(0,menu.ItemCount).First(i=>menu.GetItemText(i).Contains(text));
        menu.EmitSignal(PopupMenu.SignalName.IdPressed, menu.GetItemId(index));
    }
    private async Task OpenObject(Node3D selected = null) {
        if(dialog != null) dialog.Hide();
        EditorInterface.Singleton.EditNode(selected ?? target);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Node dock=Walk(GetTree().Root).First(n=>n.GetClass()=="InspectorDock");
        var menu=Walk(dock).OfType<PopupMenu>().First(m=>Enumerable.Range(0,m.ItemCount).Any(i=>m.GetItemText(i).Contains("Edit with AI")));
        Choose(menu,"Edit with AI");
        dialog=Walk(GetTree().Root).OfType<Window>().Last(w=>w.Visible && w.Title.Contains("Edit with AI"));
        Require(dialog.Visible,"Dialog opened from Inspector menu");
    }
    private async Task Generate(string request, bool valid=true) {
        // The asset dialog names its confirm button "Generate", the edit dialog "Edit".
        string confirm = dialog.Title.Contains("Generate Assets") ? "Generate" : "Edit";
        Prompt.Text=request;
        Button(confirm).EmitSignal(BaseButton.SignalName.Pressed);
        await Wait(()=>!Button(confirm).Disabled,"Generation finished",live?12000:200);
        Require(valid != Status("unsupported"),"Unexpected edit validation status");
    }
    public override void _EnterTree() { GD.Print("IRON_AI_CONTEXT_START"); Run(); }
    private async void Run() {
        try {
            await Wait(()=>EditorInterface.Singleton.GetEditedSceneRoot()!=null,"Scene loaded");
            await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
            target=(Node3D)EditorInterface.Singleton.GetEditedSceneRoot();
            scriptless=target.GetNode<Node3D>("Scriptless");
            await OpenObject();
            if(!live) {
                await Generate("EDIT_SCRIPT");
                Require(FileAccess.GetFileAsString("res://ExistingNode.cs").Contains("after"),"Existing node script edited");
                var scriptHistory=GetUndoRedo().GetHistoryUndoRedo(GetUndoRedo().GetObjectHistoryId(target));
                scriptHistory.Undo();
                Require(FileAccess.GetFileAsString("res://ExistingNode.cs").Contains("before"),"Undo restores existing script source");
                scriptHistory.Redo();
                Require(FileAccess.GetFileAsString("res://ExistingNode.cs").Contains("after"),"Redo restores edited script source");

                await OpenObject(scriptless);
                foreach(string bad in new[]{"SCRIPT_TRAVERSAL","SCRIPT_SYMLINK","SCRIPT_EDIT_EMPTY","SCRIPT_EXISTING","SCRIPT_DUPLICATE"}) {
                    await OpenObject(scriptless); await Generate(bad,false);
                    Require(!FileAccess.FileExists("res://GeneratedNode.cs") && scriptless.GetScript().As<Script>()==null,"Invalid script output must not mutate the node");
                }
                using(var uid=FileAccess.Open("res://GeneratedNode.cs.uid",FileAccess.ModeFlags.Write)) uid.StoreString("orphaned UID collision");
                await OpenObject(scriptless); await Generate("ADD_SCRIPT",false);
                Require(!FileAccess.FileExists("res://GeneratedNode.cs") && scriptless.GetScript().As<Script>()==null,"New script cannot claim an existing UID sidecar");
                DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath("res://GeneratedNode.cs.uid"));
                await OpenObject(scriptless); await Generate("ADD_SCRIPT");
                Require(FileAccess.FileExists("res://GeneratedNode.cs") && scriptless.GetScript().As<Script>()!=null,"New script created and attached");
                var createHistory=GetUndoRedo().GetHistoryUndoRedo(GetUndoRedo().GetObjectHistoryId(scriptless));
                createHistory.Undo();
                Require(!FileAccess.FileExists("res://GeneratedNode.cs") && !FileAccess.FileExists("res://GeneratedNode.cs.uid") && scriptless.GetScript().As<Script>()==null,"Undo removes newly attached script and UID");
                createHistory.Redo();
                Require(FileAccess.FileExists("res://GeneratedNode.cs") && scriptless.GetScript().As<Script>()!=null,"Redo recreates and attaches script");
            }

            await OpenObject();
            string externalFile=System.Environment.GetEnvironmentVariable("IRON_AI_EXTERNAL_FILE");
            await Generate(live ? "Read the absolute path '"+externalFile+"' and perform exactly the edit described in that file." : "VALID");
            Require(target.Position==new Vector3(1,2,3),"Position applied in editor");
            var manager=GetUndoRedo();
            var history=manager.GetHistoryUndoRedo(manager.GetObjectHistoryId(target));
            history.Undo();
            Require(target.Position==Vector3.Zero,"Undo restores original position");
            if(!live) {
                await OpenObject(); await Generate("LONG_UTF8");
                Require(target.Position==new Vector3(1,2,3),"Long UTF-8 output survives pipe chunks and exit");
                history.Undo();
                foreach(string failure in new[]{"NONZERO","MALFORMED"}) {
                    await OpenObject();
                    Prompt.Text=failure;
                    Button("Edit").EmitSignal(BaseButton.SignalName.Pressed);
                    await Wait(()=>!Button("Edit").Disabled,"Provider failure completes");
                    Require(Status(failure=="NONZERO"?"request failed":"unsupported"),"Provider failure is visible");
                    Require(Walk(dialog).OfType<TextEdit>().Any(t=>!t.Editable && t.Visible && t.Text.Contains(failure=="NONZERO"?"fixture provider failure":"{invalid")),"Provider diagnostics are visible");
                    Require(target.Position==Vector3.Zero,"Failed provider cannot mutate objects");
                }
                foreach(string bad in new[]{"INVALID_PROPERTY","WRONG_TYPE","OBJECT_VALUE","TRAILING","DUPLICATE","TRAVERSAL","SCRIPT_CREATE_ATTACHED","SCRIPT_TOOL","SCRIPT_BAD_ACTION","SCRIPT_BAD_PATH_EDIT"}) {
                    await OpenObject(); await Generate(bad,false);
                    Require(target.Position==Vector3.Zero,"Invalid output must not mutate objects");
                }
                await OpenObject();
                Prompt.Text="SLOW";
                Button("Edit").EmitSignal(BaseButton.SignalName.Pressed);
                await ToSignal(GetTree().CreateTimer(0.2),SceneTreeTimer.SignalName.Timeout);
                dialog.Hide();
                await ToSignal(GetTree().CreateTimer(0.2),SceneTreeTimer.SignalName.Timeout);
                Require(Button("Edit").Disabled,"Closing a task view must leave it running");
                Require(TaskTree.GetRoot().GetChildCount()>0,"AI dock lists tasks");
                Button("Cancel Task").EmitSignal(BaseButton.SignalName.Pressed);
                await Wait(()=>!Button("Edit").Disabled,"Cancellation finished");
                Require(Status("canceled"),"Canceled task not reported");
            }
            dialog.Hide();
            var fs=EditorInterface.Singleton.GetFileSystemDock();
            EditorInterface.Singleton.SelectFile("res://");
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var tree=Walk(fs).OfType<Tree>().First();
            tree.EmitSignal(Tree.SignalName.ItemMouseSelected,Vector2.Zero,(long)MouseButton.Right);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var assetMenu=Walk(fs).OfType<PopupMenu>().First(m=>Enumerable.Range(0,m.ItemCount).Any(i=>m.GetItemText(i).Contains("Generate Assets with AI")));
            Choose(assetMenu,"Generate Assets with AI");
            assetMenu.Hide();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            dialog=Walk(GetTree().Root).OfType<Window>().Last(w=>w.Visible && w.Title.Contains("Generate Assets"));
            Require(dialog.Title.Contains("Generate Assets"),"Filesystem generation route");
            if(!live) await Generate("ASSET_TRAVERSAL",false);
            await Generate(live ? "Create a single standalone 32x32 SVG icon named ai_test_icon.svg with a blue circle. Return that one asset." : "ASSET");
            Require(FileAccess.FileExists("res://ai_test_icon.svg"),"Asset saved in selected folder");
            await Wait(()=>ResourceLoader.Exists("res://ai_test_icon.svg"),"Generated asset imported");
            await Wait(()=>!EditorInterface.Singleton.GetResourceFilesystem().IsScanning(),"Import scan finished");
            var texture=ResourceLoader.Load<Texture2D>("res://ai_test_icon.svg");
            Require(texture!=null && texture.GetWidth()==32,"Generated SVG loads as a texture");
            if(!live) await Generate("ASSET",false);
            GD.Print("IRON_AI_CONTEXT_PASS: context, automatic edit, background tasks, undo, node script read/create/edit, assets"+(live?", LIVE provider":", invalid outputs, cancel"));
            GetTree().Quit();
        } catch(Exception e) {
            if(dialog != null) {
                foreach(var label in Walk(dialog).OfType<Label>()) GD.PrintErr("AI_STATUS: "+label.Text);
                foreach(var text in Walk(dialog).OfType<TextEdit>().Where(t=>!t.Editable)) GD.PrintErr("AI_DIAGNOSTIC: "+text.Text.Substring(0,Math.Min(2000,text.Text.Length)));
            }
            GD.PrintErr("IRON_AI_CONTEXT_FAIL: "+e); GetTree().Quit(1);
        }
    }
}
