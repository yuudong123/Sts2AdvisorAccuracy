using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.Fonts;
using MegaCrit.Sts2.Core.Nodes;

namespace AdvisorAccuracyCode;

/// <summary>
/// What the panel borrows from SpireAdvisor so the two look like one tool: its HUD fonts (chosen per game
/// language), its HUD scale setting, and whether its HUD is shown (F8 hides both). Read by name; anything missing
/// falls back to defaults.
/// </summary>
internal static class AdvisorStyle
{
    public static readonly Color Gold = new(0.86f, 0.70f, 0.38f);
    public static readonly Color GoldDim = new(0.62f, 0.50f, 0.30f);
    public static readonly Color Cream = new(0.95f, 0.91f, 0.82f);
    public static readonly Color Muted = new(0.66f, 0.64f, 0.60f);
    public static readonly Color Good = new(0.47f, 0.84f, 0.52f);
    public static readonly Color Mid = new(0.96f, 0.77f, 0.33f);
    public static readonly Color Bad = new(0.92f, 0.43f, 0.35f);
    public static readonly Color PanelBg = new(0.055f, 0.067f, 0.086f, 0.86f);

    private static FieldInfo? _bodyFont;
    private static FieldInfo? _boldFont;
    private static FieldInfo? _config;
    private static PropertyInfo? _hudScale;
    private static FieldInfo? _loop;
    private static FieldInfo? _hud;
    private static FieldInfo? _layer;

    public static void Bind(Assembly advisor)
    {
        Type? hud = advisor.GetType("SpireAdvisor.Ui.Hud");
        Type? entry = advisor.GetType("SpireAdvisor.Entry");
        _bodyFont = hud == null ? null : AccessTools.Field(hud, "BodyFont");
        _boldFont = hud == null ? null : AccessTools.Field(hud, "BoldFont");
        _layer = hud == null ? null : AccessTools.Field(hud, "_layer");
        _config = entry == null ? null : AccessTools.Field(entry, "Config");
        _hudScale = _config == null ? null : AccessTools.Property(_config.FieldType, "HudScale");
        _loop = entry == null ? null : AccessTools.Field(entry, "Loop");
        _hud = _loop == null ? null : AccessTools.Field(_loop.FieldType, "_hud");
    }

    public static Font? BodyFont => Get<Font>(_bodyFont) ?? GameFonts().Body;

    public static Font? BoldFont
    {
        get
        {
            Font? advisorBody = Get<Font>(_bodyFont);
            if (advisorBody != null)
            {
                return Get<Font>(_boldFont) ?? advisorBody;
            }

            (Font? body, Font? bold) = GameFonts();
            return bold ?? body;
        }
    }

    private static (Font? Body, Font? Bold) _gameFonts;
    private static string? _gameFontsLanguage;
    private static ulong _gameFontsTriedAt;

    /// <summary>
    /// The game's own fonts, picked the way SpireAdvisor picks its HUD fonts, for when SpireAdvisor is not there
    /// (AIow alone): the substitute font of a language that needs one, else the font of the game's labels.
    /// Looked up again when the language changes, and every two seconds while none is found.
    /// </summary>
    private static (Font? Body, Font? Bold) GameFonts()
    {
        try
        {
            string language = LocManager.Instance?.Language ?? "";
            ulong now = Time.GetTicksMsec();
            if (language == _gameFontsLanguage && (_gameFonts.Body != null || now - _gameFontsTriedAt < 2000))
            {
                return _gameFonts;
            }

            _gameFontsLanguage = language;
            _gameFontsTriedAt = now;
            if (language.Length > 0 && FontManager.NeedsFontSubstitution(language))
            {
                _gameFonts = (FontManager.GetSubstituteFont(language, FontType.Regular), FontManager.GetSubstituteFont(language, FontType.Bold));
            }
            else
            {
                Font? font = NGame.Instance?.FindChildren("*", "Label", true, false).OfType<Label>()
                    .Select(l => l.GetThemeFont("font"))
                    .FirstOrDefault(f => f != null && !string.IsNullOrEmpty(f.ResourcePath));
                _gameFonts = (font, null);
            }
        }
        catch (Exception e)
        {
            Errors.Report("Could not find the game's fonts, using the default font", e);
            _gameFonts = (null, null);
        }

        return _gameFonts;
    }

    public static float Scale
    {
        get
        {
            try
            {
                object? config = _config?.GetValue(null);
                return config != null && _hudScale?.GetValue(config) is float s ? Math.Clamp(s, 0.65f, 1.8f) : 1f;
            }
            catch
            {
                return 1f;
            }
        }
    }

    /// <summary>False only when SpireAdvisor's HUD exists and is hidden.</summary>
    public static bool AdvisorHudVisible
    {
        get
        {
            try
            {
                object? loop = _loop?.GetValue(null);
                object? hud = loop == null ? null : _hud?.GetValue(loop);
                return hud == null || _layer?.GetValue(hud) is not CanvasLayer layer || !GodotObject.IsInstanceValid(layer) || layer.Visible;
            }
            catch
            {
                return true;
            }
        }
    }

    /// <summary>Colour of an accuracy value, like SpireAdvisor colours its win rate.</summary>
    public static Color AccuracyColor(double v) => v >= 0.8 ? Good : v >= 0.6 ? Mid : Bad;

    private static T? Get<T>(FieldInfo? field) where T : class
    {
        try
        {
            return field?.GetValue(null) as T;
        }
        catch
        {
            return null;
        }
    }
}
