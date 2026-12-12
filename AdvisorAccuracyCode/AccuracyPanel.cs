using System.Text.Json.Nodes;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using FileIO = System.IO.File;

namespace AdvisorAccuracyCode;

/// <summary>
/// A floating panel styled like SpireAdvisor's HUD (dark panel, gold trim, same fonts and scale). Drag it anywhere;
/// the fold button shrinks it to one line. Position and fold state are saved. Hidden with SpireAdvisor's HUD (F8).
/// </summary>
internal static class AccuracyPanel
{
    private static readonly string SettingsPath = Path.Combine(OS.GetUserDataDir(), "mod_configs", MainFile.ModId, "settings.json");

    private static CanvasLayer? _layer;
    private static PanelContainer? _panel;
    private static VBoxContainer? _expanded;
    private static HBoxContainer? _mini;
    private static Label? _title;
    private static Label? _without;
    private static Label? _with;
    private static Label? _moves;
    private static Label? _miniText;
    private static Button? _foldButton;
    private static Button? _unfoldButton;
    private static GridContainer? _kinds;
    private static float _scale = 1f;
    private static Font? _font;
    private static string? _rendered;

    private static bool _settingsLoaded;
    private static Vector2 _position = new(24, 132);
    private static bool _collapsed;
    private static bool _dragging;
    private static Vector2 _dragOffset;

    public static void Sync(bool inRun)
    {
        NGame? game = NGame.Instance;
        if (game == null || !GodotObject.IsInstanceValid(game))
        {
            return;
        }

        if (_layer == null || !GodotObject.IsInstanceValid(_layer) || Math.Abs(_scale - AdvisorStyle.Scale) > 0.001f)
        {
            Build(game);
        }

        bool visible = inRun && AdvisorStyle.AdvisorHudVisible;
        if (_layer!.Visible != visible)
        {
            _layer.Visible = visible;
            _dragging = false;
        }

        if (!visible)
        {
            return;
        }

        if (!ReferenceEquals(_font, AdvisorStyle.BodyFont))
        {
            Build(game); // SpireAdvisor picks its fonts after start-up and again when the game language changes.
        }

        Refresh();
    }

    private static void Build(NGame game)
    {
        LoadSettings();
        if (_layer != null && GodotObject.IsInstanceValid(_layer))
        {
            _layer.QueueFree();
        }

        _scale = AdvisorStyle.Scale;
        _font = AdvisorStyle.BodyFont;
        _rendered = null;

        _layer = new CanvasLayer { Layer = 90, Name = "AdvisorAccuracyHud", Visible = false };
        game.AddChild(_layer);

        _panel = new PanelContainer { Name = "Panel", MouseFilter = Control.MouseFilterEnum.Stop };
        StyleBoxFlat box = new()
        {
            BgColor = AdvisorStyle.PanelBg,
            BorderColor = new Color(AdvisorStyle.Gold, 0.85f),
            ShadowColor = new Color(0f, 0f, 0f, 0.45f),
            ShadowSize = (int)(10 * _scale),
        };
        box.SetBorderWidthAll(Math.Max(1, (int)(2 * _scale)));
        box.SetCornerRadiusAll((int)(10 * _scale));
        box.SetContentMarginAll(12 * _scale);
        _panel.AddThemeStyleboxOverride("panel", box);
        _panel.GuiInput += OnGuiInput;
        _layer.AddChild(_panel);

        VBoxContainer outer = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        outer.AddThemeConstantOverride("separation", 0);
        _panel.AddChild(outer);

        _mini = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _mini.AddThemeConstantOverride("separation", (int)(8 * _scale));
        outer.AddChild(_mini);
        _miniText = MakeLabel(_mini, "", 14, AdvisorStyle.Gold, bold: true);
        _unfoldButton = MakeButton(_mini, "+");
        _unfoldButton.Pressed += () => SetCollapsed(false);

        _expanded = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _expanded.AddThemeConstantOverride("separation", (int)(4 * _scale));
        outer.AddChild(_expanded);

        HBoxContainer head = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        head.AddThemeConstantOverride("separation", (int)(6 * _scale));
        _expanded.AddChild(head);
        _title = MakeLabel(head, "", 17, AdvisorStyle.Gold, bold: true);
        head.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        _foldButton = MakeButton(head, "–");
        _foldButton.Pressed += () => SetCollapsed(true);

        HFlowContainer metrics = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        metrics.AddThemeConstantOverride("h_separation", (int)(14 * _scale));
        metrics.AddThemeConstantOverride("v_separation", (int)(2 * _scale));
        _expanded.AddChild(metrics);
        _without = MakeLabel(metrics, "", 18, AdvisorStyle.Cream, bold: true);
        _with = MakeLabel(metrics, "", 15, AdvisorStyle.Cream);
        _moves = MakeLabel(metrics, "", 15, AdvisorStyle.Muted);

        _kinds = new GridContainer { Columns = 3, MouseFilter = Control.MouseFilterEnum.Ignore };
        _kinds.AddThemeConstantOverride("h_separation", (int)(12 * _scale));
        _kinds.AddThemeConstantOverride("v_separation", (int)(1 * _scale));
        _expanded.AddChild(_kinds);

        _panel.CustomMinimumSize = new Vector2(240 * _scale, 0);
        ApplyCollapsed();
        _panel.Position = Clamp(_position);
    }

    private static void Refresh()
    {
        RunTally? tally = AccuracyTracker.Current;
        ShopVisit? open = AccuracyTracker.OpenVisit;
        (double? without, int moves) = tally?.WithoutShops() ?? (null, 0);
        (double? with, _) = tally?.WithShops(open) ?? (null, 0);
        List<(string Name, double? Value, int Count)> kinds = new();
        if (tally != null)
        {
            foreach ((string kind, Bucket b) in tally.Kinds.OrderByDescending(k => k.Value.Count))
            {
                kinds.Add((Text.Kind(kind), b.Sum / b.Count, b.Count));
            }

            (double? shops, int visits) = tally.ShopsOnly(open);
            if (visits > 0)
            {
                kinds.Add((Text.Kind("Shop"), shops, visits));
            }
        }

        string key = $"{Text.Title}|{without}|{with}|{moves}|{string.Join(";", kinds)}";
        if (key == _rendered)
        {
            return;
        }

        _rendered = key;
        _title!.Text = "◆ " + Text.Title;
        _title.TooltipText = Text.Explain;
        _title.MouseFilter = Control.MouseFilterEnum.Pass;
        SetValue(_without!, string.Format(Text.WithoutShops, Percent(without)), without);
        SetValue(_with!, string.Format(Text.WithShops, Percent(with)), with);
        _moves!.Text = string.Format(Text.Moves, moves);
        _miniText!.Text = $"◆ {Text.Title} {Percent(without)} · {Percent(with)}";

        foreach (Node child in _kinds!.GetChildren())
        {
            _kinds.RemoveChild(child);
            child.QueueFree();
        }

        foreach ((string name, double? value, int count) in kinds)
        {
            MakeLabel(_kinds, name, 13, AdvisorStyle.Cream);
            Label v = MakeLabel(_kinds, Percent(value), 13, AdvisorStyle.Cream, bold: true);
            if (value.HasValue)
            {
                v.AddThemeColorOverride("font_color", AdvisorStyle.AccuracyColor(value.Value));
            }

            MakeLabel(_kinds, $"({count})", 12, AdvisorStyle.Muted);
        }

        _panel!.ResetSize();
    }

    private static void SetValue(Label label, string text, double? value)
    {
        label.Text = text;
        label.AddThemeColorOverride("font_color", value.HasValue ? AdvisorStyle.AccuracyColor(value.Value) : AdvisorStyle.Muted);
    }

    private static void SetCollapsed(bool collapsed)
    {
        _collapsed = collapsed;
        ApplyCollapsed();
        SaveSettings();
    }

    private static void ApplyCollapsed()
    {
        _expanded!.Visible = !_collapsed;
        _mini!.Visible = _collapsed;
        _panel!.CustomMinimumSize = new Vector2(_collapsed ? 0 : 240 * _scale, 0);
        _panel.ResetSize();
    }

    private static void OnGuiInput(InputEvent e)
    {
        if (_panel == null)
        {
            return;
        }

        if (e is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
        {
            if (mb.Pressed)
            {
                _dragging = true;
                _dragOffset = mb.GlobalPosition - _panel.Position;
            }
            else if (_dragging)
            {
                _dragging = false;
                _position = _panel.Position;
                SaveSettings();
            }

            _panel.AcceptEvent();
        }
        else if (e is InputEventMouseMotion mm && _dragging)
        {
            _panel.Position = Clamp(mm.GlobalPosition - _dragOffset);
            _panel.AcceptEvent();
        }
    }

    private static Vector2 Clamp(Vector2 p)
    {
        Vector2 vp = _panel?.GetViewport()?.GetVisibleRect().Size ?? Vector2.Zero;
        if (vp.X <= 0 || vp.Y <= 0)
        {
            vp = new Vector2(1920, 1080);
        }

        float width = Math.Max(_panel?.Size.X ?? 0, 120 * _scale);
        return new Vector2(Math.Clamp(p.X, 0, Math.Max(0, vp.X - width)), Math.Clamp(p.Y, 0, Math.Max(0, vp.Y - 40)));
    }

    private static Label MakeLabel(Control parent, string text, int size, Color color, bool bold = false)
    {
        Label l = new() { Text = text, MouseFilter = Control.MouseFilterEnum.Ignore, VerticalAlignment = VerticalAlignment.Center };
        Font? font = bold ? AdvisorStyle.BoldFont : AdvisorStyle.BodyFont;
        if (font != null)
        {
            l.AddThemeFontOverride("font", font);
        }

        l.AddThemeFontSizeOverride("font_size", Math.Max(10, (int)(size * _scale)));
        l.AddThemeColorOverride("font_color", color);
        l.AddThemeColorOverride("font_outline_color", new Color(0f, 0f, 0f, 0.85f));
        l.AddThemeConstantOverride("outline_size", Math.Max(1, (int)(3 * _scale)));
        parent.AddChild(l);
        return l;
    }

    private static Button MakeButton(Control parent, string text)
    {
        Button b = new() { Text = text, FocusMode = Control.FocusModeEnum.None, MouseFilter = Control.MouseFilterEnum.Stop };
        if (AdvisorStyle.BodyFont is { } font)
        {
            b.AddThemeFontOverride("font", font);
        }

        b.AddThemeFontSizeOverride("font_size", Math.Max(10, (int)(12 * _scale)));
        b.AddThemeColorOverride("font_color", AdvisorStyle.Cream);
        b.AddThemeColorOverride("font_hover_color", AdvisorStyle.Cream);
        b.AddThemeColorOverride("font_pressed_color", AdvisorStyle.Cream);
        b.AddThemeStyleboxOverride("normal", ButtonBox(new Color(AdvisorStyle.Gold, 0.10f), new Color(AdvisorStyle.Gold, 0.50f)));
        b.AddThemeStyleboxOverride("hover", ButtonBox(new Color(AdvisorStyle.Gold, 0.24f), new Color(AdvisorStyle.Gold, 0.90f)));
        b.AddThemeStyleboxOverride("pressed", ButtonBox(new Color(AdvisorStyle.Gold, 0.34f), AdvisorStyle.Gold));
        parent.AddChild(b);
        return b;
    }

    private static StyleBoxFlat ButtonBox(Color bg, Color border)
    {
        StyleBoxFlat sb = new() { BgColor = bg, BorderColor = border };
        sb.SetBorderWidthAll(Math.Max(1, (int)(1 * _scale)));
        sb.SetCornerRadiusAll(Math.Max(3, (int)(5 * _scale)));
        sb.ContentMarginLeft = 7 * _scale;
        sb.ContentMarginRight = 7 * _scale;
        sb.ContentMarginTop = 2 * _scale;
        sb.ContentMarginBottom = 2 * _scale;
        return sb;
    }

    private static string Percent(double? v) => v.HasValue ? (v.Value * 100).ToString("0.0") + "%" : "--%";

    private static void LoadSettings()
    {
        if (_settingsLoaded)
        {
            return;
        }

        _settingsLoaded = true;
        try
        {
            if (FileIO.Exists(SettingsPath) && JsonNode.Parse(FileIO.ReadAllText(SettingsPath)) is JsonObject s)
            {
                _position = new Vector2((float?)s["x"] ?? _position.X, (float?)s["y"] ?? _position.Y);
                _collapsed = (bool?)s["collapsed"] ?? false;
            }
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"Could not read panel settings: {e.Message}");
        }
    }

    private static void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            JsonObject s = new() { ["x"] = _position.X, ["y"] = _position.Y, ["collapsed"] = _collapsed };
            FileIO.WriteAllText(SettingsPath, s.ToJsonString());
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"Could not save panel settings: {e.Message}");
        }
    }
}
