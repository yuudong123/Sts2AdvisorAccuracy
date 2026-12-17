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
    private static string SettingsPath() => Path.Combine(OS.GetUserDataDir(), "mod_configs", MainFile.ModId, "settings.json");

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
    private static RunLedger? _shown;
    private static int _shownVersion;
    private static string? _shownTitle;
    private static Vector2 _viewport;

    /// <summary>Rows are listed in a fixed order, so they do not jump around as the counts change.</summary>
    private static readonly string[] KindOrderList =
    {
        "Map", "CardReward", "Event", "Rest", "CardSelect", "Bundle", "Crystal", RunLedger.PotionKind, RunLedger.ShopCardSelectKind,
    };

    private static bool _settingsLoaded;
    private static Vector2 _position = new(24, 132);
    private static bool _collapsed;
    private static bool _dragging;
    private static Vector2 _dragOffset;
    private static Vector2 _pressedAt;

    /// <summary>The advisor whose tally to show when both are installed (null: the default).</summary>
    private static string? _advisor;

    /// <summary>Every frame: show the panel for <paramref name="ledger"/>'s run, or hide it when there is none.</summary>
    public static void Sync()
    {
        try
        {
            LoadSettings();
            RunLedger? ledger = AccuracyTracker.Ledger;
            NGame? game = NGame.Instance;
            if (game == null || !GodotObject.IsInstanceValid(game))
            {
                return;
            }

            bool visible = ledger != null && AdvisorStyle.AdvisorHudVisible;
            if (!Built)
            {
                if (!visible)
                {
                    return; // nothing to show yet, so nothing to build
                }

                Build(game);
            }
            else if (Math.Abs(_scale - AdvisorStyle.Scale) > 0.001f || (visible && !ReferenceEquals(_font, AdvisorStyle.BodyFont)))
            {
                // SpireAdvisor picks its fonts after start-up and again when the game language changes.
                Build(game);
            }

            if (_layer!.Visible != visible)
            {
                _layer.Visible = visible;
                _dragging = false;
            }

            if (!visible)
            {
                return;
            }

            KeepOnScreen();
            Refresh(ledger!);
        }
        catch (Exception e)
        {
            Errors.Report("Could not draw the match rate panel", e);
        }
    }

    /// <summary>Whether the panel's nodes exist (they go with the game's root node when that is replaced).</summary>
    private static bool Built =>
        _layer != null && GodotObject.IsInstanceValid(_layer) && _panel != null && GodotObject.IsInstanceValid(_panel);

    /// <summary>After the window changes size the saved position may lie outside it.</summary>
    private static void KeepOnScreen()
    {
        Vector2 viewport = _panel!.GetViewport()?.GetVisibleRect().Size ?? Vector2.Zero;
        if (viewport == _viewport || _dragging)
        {
            return;
        }

        _viewport = viewport;
        _panel.Position = Clamp(_position);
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
        if (AccuracyTracker.Debug)
        {
            MainFile.Logger.Info($"[debug] panel fonts: {_font?.ResourcePath ?? "(default)"} / {AdvisorStyle.BoldFont?.ResourcePath ?? "(default)"}");
        }
        _shown = null;
        _viewport = Vector2.Zero;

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

    private static void Refresh(RunLedger ledger)
    {
        string? source = AccuracyTracker.ShownSource;
        bool several = AccuracyTracker.SeveralHooked;

        // SpireAdvisor alone keeps the plain title it always had.
        string title = several || source != AccuracyTracker.SpireAdvisor ? $"{Text.Title} · {source}" : Text.Title;
        if (ReferenceEquals(ledger, _shown) && ledger.Version == _shownVersion && title == _shownTitle)
        {
            return;
        }

        RunTally tally = ledger.Tally;
        ShopVisit? open = ledger.Visit;
        (double? without, int moves) = tally.WithoutShops();
        (double? with, _) = tally.WithShops(open);
        List<(string Name, double? Value, int Count)> kinds = new();
        foreach ((string kind, Bucket b) in tally.Kinds.OrderBy(k => KindOrder(k.Key)))
        {
            if (b.Count > 0)
            {
                kinds.Add((Text.Kind(kind), b.Sum / b.Count, b.Count));
            }
        }

        (double? shops, int visits) = tally.ShopsOnly(open);
        if (visits > 0)
        {
            kinds.Add((Text.Kind("Shop"), shops, visits));
        }

        _shown = ledger;
        _shownVersion = ledger.Version;
        _shownTitle = title;
        _title!.Text = "◆ " + title;
        _title.TooltipText = string.Format(Text.Explain, source) + (several ? "\n" + Text.Switch : "");
        _title.MouseFilter = Control.MouseFilterEnum.Pass;
        SetValue(_without!, string.Format(Text.WithoutShops, Percent(without)), without);
        SetValue(_with!, string.Format(Text.WithShops, Percent(with)), with);
        _moves!.Text = string.Format(Text.Moves, moves);
        _miniText!.Text = $"◆ {title} {Percent(without)} · {Percent(with)}";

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

    private static int KindOrder(string kind)
    {
        int i = Array.IndexOf(KindOrderList, kind);
        return i < 0 ? KindOrderList.Length : i;
    }

    private static void SetValue(Label label, string text, double? value)
    {
        label.Text = text;
        label.AddThemeColorOverride("font_color", value.HasValue ? AdvisorStyle.AccuracyColor(value.Value) : AdvisorStyle.Muted);
    }

    private static void SetCollapsed(bool collapsed)
    {
        try
        {
            if (!Built)
            {
                return;
            }

            _collapsed = collapsed;
            ApplyCollapsed();
            _panel!.Position = Clamp(_panel.Position);
            SaveSettings();
        }
        catch (Exception e)
        {
            Errors.Report("Could not fold the match rate panel", e);
        }
    }

    private static void ApplyCollapsed()
    {
        _expanded!.Visible = !_collapsed;
        _mini!.Visible = _collapsed;
        _panel!.CustomMinimumSize = new Vector2(_collapsed ? 0 : 240 * _scale, 0);
        _panel.ResetSize();
    }

    /// <summary>Dragging: press on the panel, move, release. The position is saved on release.</summary>
    private static void OnGuiInput(InputEvent e)
    {
        try
        {
            if (!Built)
            {
                return;
            }

            if (e is InputEventMouseButton mb && mb.ButtonIndex == MouseButton.Left)
            {
                if (mb.Pressed)
                {
                    _dragging = true;
                    _dragOffset = mb.GlobalPosition - _panel!.Position;
                    _pressedAt = mb.GlobalPosition;
                }
                else if (_dragging)
                {
                    _dragging = false;
                    _position = _panel!.Position;

                    // A click on the title that did not move the panel switches advisor, when there are two.
                    if (mb.GlobalPosition.DistanceTo(_pressedAt) < 4 * _scale && AccuracyTracker.SeveralHooked
                        && _title != null && _title.IsVisibleInTree() && _title.GetGlobalRect().HasPoint(mb.GlobalPosition))
                    {
                        _advisor = AccuracyTracker.ShowNext();
                    }

                    SaveSettings();
                }

                _panel!.AcceptEvent();
            }
            else if (e is InputEventMouseMotion mm && _dragging)
            {
                _panel!.Position = Clamp(mm.GlobalPosition - _dragOffset);
                _panel.AcceptEvent();
            }
        }
        catch (Exception ex)
        {
            _dragging = false;
            Errors.Report("Could not move the match rate panel", ex);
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
            string path = SettingsPath();
            if (FileIO.Exists(path) && JsonNode.Parse(FileIO.ReadAllText(path)) is JsonObject s)
            {
                if (JsonRead.TryNumber(s["x"], out double x) && JsonRead.TryNumber(s["y"], out double y))
                {
                    _position = new Vector2((float)x, (float)y);
                }

                _collapsed = JsonRead.IsTrue(s["collapsed"]);
                _advisor = s["advisor"] is JsonValue a && a.TryGetValue(out string? name) ? name : null;
                AccuracyTracker.Prefer(_advisor);
            }
        }
        catch (Exception e)
        {
            Errors.Report("Could not read the panel settings, using the defaults", e);
        }
    }

    private static void SaveSettings()
    {
        try
        {
            string path = SettingsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            JsonObject s = new() { ["x"] = _position.X, ["y"] = _position.Y, ["collapsed"] = _collapsed };
            if (_advisor != null)
            {
                s["advisor"] = _advisor;
            }
            FileIO.WriteAllText(path, s.ToJsonString());
        }
        catch (Exception e)
        {
            Errors.Report("Could not save the panel settings", e);
        }
    }
}
