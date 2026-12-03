using Godot;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

public partial class TextHighlightSmoke : Node
{
    private async Task Frame() => await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    public override async void _Ready()
    {
        try
        {
            var text = new TextEdit { Size = new Vector2(1000, 500), SyntaxHighlighter = new DenseHighlighter() };
            AddChild(text);
            text.Text = new string('a', DenseHighlighter.Count);
            text.SetCaretColumn(DenseHighlighter.Count);
            text.GrabFocus();
            var timer = Stopwatch.StartNew();
            GD.Print("IRON_TEXT_HIGHLIGHT_START");
            await Frame();
            await Frame();
            GD.Print($"IRON_TEXT_HIGHLIGHT_DRAW ms={timer.ElapsedMilliseconds}");
            if (timer.ElapsedMilliseconds > 3000) throw new Exception("Long-line redraw stalled the UI");
            text.MinimapDraw = true;
            text.QueueRedraw();
            await Frame();
            text.Editable = false;
            text.QueueRedraw();
            await Frame();
            // Mixed-direction text must resolve colors by logical columns.
            DenseHighlighter.Unordered = true;
            text.SyntaxHighlighter.ClearHighlightingCache();
            text.Text = "abc אבג xyz";
            text.TextDirection = Godot.Control.TextDirection.Rtl;
            text.SetCaretColumn(0);
            await Frame();
            using var image = GetViewport().GetTexture().GetImage();
            int red = 0, green = 0, blue = 0;
            for (int y = 0; y < Math.Min(100, image.GetHeight()); y++)
            for (int x = 0; x < image.GetWidth(); x++) {
                var color = image.GetPixel(x, y);
                if (color.R > .25f && color.R > color.G * 1.5f && color.R > color.B * 1.5f) red++;
                if (color.G > .25f && color.G > color.R * 1.5f && color.G > color.B * 1.5f) green++;
                if (color.B > .25f && color.B > color.R * 1.5f && color.B > color.G * 1.5f) blue++;
            }
            if (red == 0 || green == 0 || blue == 0) throw new Exception($"Unordered bidirectional colors missing: {red}/{green}/{blue}");
            GD.Print($"IRON_TEXT_HIGHLIGHT_COLORS red={red} green={green} blue={blue}");
            GD.Print($"IRON_TEXT_HIGHLIGHT_PASS elapsed_ms={timer.ElapsedMilliseconds}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PrintErr(error); GetTree().Quit(1); }
    }
}

public partial class DenseHighlighter : SyntaxHighlighter
{
    public const int Count = 30000;
    public static bool Unordered;
    public override Godot.Collections.Dictionary _GetLineSyntaxHighlighting(int line)
    {
        var colors = new Godot.Collections.Dictionary();
        if (Unordered) {
            colors[8] = new Godot.Collections.Dictionary { ["color"] = Colors.Blue };
            colors[0] = new Godot.Collections.Dictionary { ["color"] = Colors.Red };
            colors[4] = new Godot.Collections.Dictionary { ["color"] = Colors.Green };
            return colors;
        }
        for (int i = 0; i < Count; i++)
            colors[i] = new Godot.Collections.Dictionary { ["color"] = i % 2 == 0 ? Colors.Red : Colors.Blue };
        return colors;
    }
}
