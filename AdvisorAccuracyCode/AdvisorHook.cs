using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Rewards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AdvisorAccuracyCode;

/// <summary>
/// Reads SpireAdvisor's own bookkeeping instead of guessing what the player did. SpireAdvisor keeps the last
/// decision it asked its model about (the <c>_asked*</c> fields of <c>AdvisorLoop</c>) open until the next
/// decision shows up; then <c>ResolvePrevious</c> works out which of those actions the player took, stores it in
/// <c>_prevAction</c> and closes the decision. In one <c>OnFrame</c> call it resolves the old decision first and
/// opens the new one after.
/// <para>Everything is looked up by name. If SpireAdvisor changes so that a required name is gone, the hook is
/// not installed and the mod stays idle (logged once). Errors while running are logged once each and skip that
/// step; if every frame fails for a while, the hook switches itself off.</para>
/// </summary>
internal static class AdvisorHook
{
    public const string AssemblyName = "SpireAdvisor";

    /// <summary>The SpireAdvisor releases this hook was written against (1.9.x).</summary>
    private const string TestedRelease = "1.9.";

    private const string LoopTypeName = "SpireAdvisor.Advisor.AdvisorLoop";
    private const int FailedFramesBeforeOff = 600;

    // Required.
    private static FieldInfo? _askedOpen;
    private static FieldInfo? _askedStep;
    private static FieldInfo? _askedKind;
    private static FieldInfo? _asked;
    private static FieldInfo? _askedReply;
    private static FieldInfo? _prevAction;
    private static FieldInfo? _actionVerb;
    private static FieldInfo? _actionSource;
    private static FieldInfo? _refKind;
    private static FieldInfo? _refObject;

    // Optional: without them a little precision is lost, nothing more.
    private static FieldInfo? _autoPlay;
    private static PropertyInfo? _autoPlayEnabled;
    private static FieldInfo? _inputEvents;
    private static FieldInfo? _refIndex;
    private static FieldInfo? _askedSelection;
    private static FieldInfo? _selectionPrompt;
    private static FieldInfo? _askedPicked;
    private static PropertyInfo? _lastScan;

    /// <summary>The decision SpireAdvisor has open, as captured when it was first shown.</summary>
    private static Asked? _pending;

    /// <summary>Whether SpireAdvisor had a decision open when its current <c>ResolvePrevious</c> call began.</summary>
    private static bool _resolvingOpen;

    private static int _failedFrames;
    private static bool _off;
    private static string? _lastScanText;

    public static bool Hooked { get; private set; }

    public static bool Install(Harmony harmony, Assembly assembly)
    {
        try
        {
            Type loop = assembly.GetType(LoopTypeName, throwOnError: true)!;
            Type legalAction = assembly.GetType("SpireHost.Driver.LegalAction", throwOnError: true)!;
            Type gameRef = assembly.GetType("SpireHost.Driver.GameRef", throwOnError: true)!;

            _askedOpen = Field(loop, "_askedOpen", typeof(bool));
            _askedStep = Field(loop, "_askedStep", typeof(int));
            _askedKind = Field(loop, "_askedKind");
            _asked = Field(loop, "_asked");
            _askedReply = Field(loop, "_askedReply");
            _prevAction = Field(loop, "_prevAction", typeof(int));
            _actionVerb = Field(legalAction, "Verb");
            _actionSource = Field(legalAction, "Source");
            _refKind = Field(gameRef, "Kind");
            _refObject = Field(gameRef, "Object");

            MethodInfo onFrame = Method(loop, "OnFrame");
            MethodInfo resolve = Method(loop, "ResolvePrevious");

            _autoPlay = AccessTools.Field(loop, "_autoPlay");
            _autoPlayEnabled = _autoPlay?.FieldType.GetProperty("Enabled");
            _inputEvents = assembly.GetType("SpireAdvisor.Game.InputLog")?.GetField("Events", BindingFlags.Public | BindingFlags.Static);
            _lastScan = AccessTools.Property(loop, "LastScan");

            // For card selects that take several cards: which prompt a step belongs to, which option each row
            // picks and what is already picked. Without these each pick is scored on its own.
            _refIndex = AccessTools.Field(gameRef, "Index");
            _askedSelection = AccessTools.Field(loop, "_askedSelection");
            _selectionPrompt = _askedSelection == null ? null : AccessTools.Field(_askedSelection.FieldType, "Prompt");
            _askedPicked = AccessTools.Field(loop, "_askedPicked");
            if (_refIndex?.FieldType != typeof(int) || _selectionPrompt == null || _askedPicked?.FieldType != typeof(int[]))
            {
                _selectionPrompt = null;
                MainFile.Logger.Warn("SpireAdvisor's card select details were not found; picks in a select that takes several cards are scored one by one.");
            }
            if (_autoPlayEnabled == null || _autoPlayEnabled.PropertyType != typeof(bool))
            {
                _autoPlay = null;
                MainFile.Logger.Warn("SpireAdvisor's auto-play switch was not found; moves it plays itself will be scored like the player's.");
            }

            harmony.Patch(resolve,
                prefix: new HarmonyMethod(typeof(AdvisorHook), nameof(ResolvePrefix)),
                postfix: new HarmonyMethod(typeof(AdvisorHook), nameof(ResolvePostfix)));
            harmony.Patch(onFrame, postfix: new HarmonyMethod(typeof(AdvisorHook), nameof(OnFramePostfix)));

            // The single-step assist key is newer than the rest; without it there is nothing to tell apart.
            if (AccessTools.Method(loop, "AssistTop") is { } assist && assist.ReturnType == typeof(bool))
            {
                harmony.Patch(assist, postfix: new HarmonyMethod(typeof(AdvisorHook), nameof(AssistPostfix)));
            }

            AdvisorStyle.Bind(assembly);
            Hooked = true;
            AccuracyTracker.SetHooked(AccuracyTracker.SpireAdvisor);

            string? version = ReleaseVersion(assembly);
            MainFile.Logger.Info($"Hooked SpireAdvisor {version ?? "(version unknown)"}.");
            if (version != null && !version.StartsWith(TestedRelease, StringComparison.Ordinal))
            {
                MainFile.Logger.Info($"This build was made for SpireAdvisor {TestedRelease}x; if the match rate looks wrong, check for an update of Advisor Accuracy.");
            }

            return true;
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"SpireAdvisor was found but this version cannot be read, so the match rate stays off: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// SpireAdvisor's release number. Its assembly version stays 1.0.0.0, so this comes from the mod manifest
    /// beside the DLL; null if that cannot be read.
    /// </summary>
    private static string? ReleaseVersion(Assembly assembly)
    {
        try
        {
            string? dir = Path.GetDirectoryName(assembly.Location);
            string manifest = dir == null ? "" : Path.Combine(dir, AssemblyName + ".json");
            if (File.Exists(manifest) && JsonNode.Parse(File.ReadAllText(manifest)) is JsonObject root
                && root["version"] is JsonValue v && v.TryGetValue(out string? text))
            {
                return text;
            }
        }
        catch (Exception e)
        {
            Errors.Report("Could not read SpireAdvisor's version", e);
        }

        return null;
    }

    /// <summary>A run is being loaded from a save: the decision SpireAdvisor had open belongs to what is discarded.</summary>
    public static void ForgetPending() => _pending = null;

    /// <summary>
    /// The open decision of run <paramref name="runKey"/>, if the player has already acted on it. Asked while
    /// the game writes a run save: that save then holds the choice's outcome, although SpireAdvisor will only
    /// work out what was chosen after the save.
    /// </summary>
    public static Asked? OpenDecisionActedOn(string runKey)
    {
        try
        {
            return _pending is { } asked && asked.RunKey == runKey && PlayerActedOn(asked) ? asked : null;
        }
        catch (Exception e)
        {
            Errors.Report("Could not tie the open decision to the run save", e);
            return null;
        }
    }

    /// <summary>
    /// Whether the player has made an input since the decision opened. SpireAdvisor logs the inputs it will match
    /// against the decision; card picks in a card select are not among them, and the game never saves with one
    /// still unanswered.
    /// </summary>
    private static bool PlayerActedOn(Asked asked)
    {
        if (asked.Kind == "CardSelect" || _inputEvents?.GetValue(null) is not ICollection events)
        {
            return true;
        }

        return events.Count > 0;
    }

    private static FieldInfo Field(Type type, string name, Type? fieldType = null)
    {
        FieldInfo field = AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);
        if (fieldType != null && field.FieldType != fieldType)
        {
            throw new MissingFieldException($"{type.FullName}.{name} is {field.FieldType.Name}, not {fieldType.Name}");
        }

        return field;
    }

    private static MethodInfo Method(Type type, string name) =>
        AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name);

    private static void ResolvePrefix(object __instance)
    {
        if (_off)
        {
            return;
        }

        try
        {
            _resolvingOpen = _askedOpen!.GetValue(__instance) is true;
        }
        catch (Exception e)
        {
            _resolvingOpen = false;
            Errors.Report("Could not read SpireAdvisor's open decision", e);
        }
    }

    /// <summary>SpireAdvisor has closed its open decision: pass on what it says the player chose.</summary>
    private static void ResolvePostfix(object __instance)
    {
        if (_off)
        {
            return;
        }

        // Whatever happens below, the decision is closed on SpireAdvisor's side.
        Asked? asked = _pending;
        _pending = null;
        bool wasOpen = _resolvingOpen;
        _resolvingOpen = false;
        if (asked == null || !wasOpen)
        {
            // Nothing was open: SpireAdvisor had dropped the decision (it resets when its model or a run
            // changes) and asks again from scratch.
            return;
        }

        try
        {
            int action = _prevAction!.GetValue(__instance) is int a ? a : -1;
            JsonObject? reply = _askedReply!.GetValue(__instance) as JsonObject;
            AccuracyTracker.Record(asked, action, reply, AutoPlayOn(__instance) || asked.Assisted);
        }
        catch (Exception e)
        {
            Errors.Report("Could not score a choice", e);
        }
    }

    /// <summary>Every frame: capture a newly opened decision while the game still shows it, then tick.</summary>
    private static void OnFramePostfix(object __instance)
    {
        if (_off)
        {
            return;
        }

        bool ok = true;
        Asked? opened = null;
        try
        {
            if (AccuracyTracker.Debug)
            {
                LogScan(__instance);
            }

            bool open = _askedOpen!.GetValue(__instance) is true;
            int step = _askedStep!.GetValue(__instance) is int s ? s : -1;
            if (!open)
            {
                // Closed without a resolve: SpireAdvisor dropped the decision.
                _pending = null;
            }
            else if (_pending == null || _pending.Step != step)
            {
                // SpireAdvisor numbers decisions from 1 again in every new or reloaded run, so the number
                // only says "new" when it differs; a resolved decision has already cleared _pending.
                _pending = null;
                _pending = opened = Capture(__instance, step);
            }
        }
        catch (Exception e)
        {
            ok = false;
            Errors.Report("Could not read SpireAdvisor's decision", e);
        }

        try
        {
            AccuracyTracker.Tick();
            if (opened != null)
            {
                AccuracyTracker.OnAsked(AccuracyTracker.SpireAdvisor, opened);
            }
        }
        catch (Exception e)
        {
            ok = false;
            Errors.Report("Could not update the match rate", e);
        }

        if (ok)
        {
            _failedFrames = 0;
        }
        else if (++_failedFrames >= FailedFramesBeforeOff)
        {
            _off = true;
            _pending = null;
            MainFile.Logger.Warn("The match rate is switched off until the game restarts: reading SpireAdvisor failed on every frame (see the warnings above).");
        }
    }

    /// <summary>The assist key played SpireAdvisor's top action for the player: that move is not the player's.</summary>
    private static void AssistPostfix(bool __result)
    {
        if (__result && _pending is { } asked)
        {
            asked.Assisted = true;
        }
    }

    private static bool AutoPlayOn(object loop)
    {
        object? autoPlay = _autoPlay?.GetValue(loop);
        return autoPlay != null && _autoPlayEnabled!.GetValue(autoPlay) is true;
    }

    private static void LogScan(object loop)
    {
        object? scan = _lastScan?.GetValue(loop);
        if (scan == null)
        {
            return;
        }

        string text = $"{AccessTools.Field(scan.GetType(), "State")?.GetValue(scan)} {AccessTools.Field(scan.GetType(), "Note")?.GetValue(scan)}";
        if (text != _lastScanText)
        {
            _lastScanText = text;
            MainFile.Logger.Info($"[debug] advisor scan: {text}");
        }
    }

    private static Asked Capture(object loop, int step)
    {
        RunState? run = RunIdentity.ActiveRun();
        AbstractRoom? room = run?.CurrentRoom;
        IList actions = _asked!.GetValue(loop) as IList ?? Array.Empty<object>();
        int rows = actions.Count;

        object?[] items = new object?[rows];
        bool[] keepsReward = new bool[rows];
        string?[] sameAs = new string?[rows];
        bool[] potionRow = new bool[rows];
        int[] option = new int[rows];
        bool picksCard = false;
        List<object?> offered = new();
        List<object?> signature = new(5 + rows * 3);

        Player? player = run?.Players.FirstOrDefault();
        if (player != null)
        {
            signature.Add(player.Gold);
            signature.Add(player.Creature?.CurrentHp ?? 0);
            signature.Add(player.Deck?.Cards.Count ?? 0);
            signature.Add(player.Relics?.Count ?? 0);
            signature.Add(player.PotionSlots?.Count(potion => potion != null) ?? 0);
        }

        for (int i = 0; i < rows; i++)
        {
            object? action = actions[i];
            string verb = action == null ? "" : _actionVerb!.GetValue(action)?.ToString() ?? "";
            object? source = action == null ? null : _actionSource!.GetValue(action);
            string refKind = source == null ? "" : _refKind!.GetValue(source)?.ToString() ?? "";
            object? refObject = source == null ? null : _refObject!.GetValue(source);

            signature.Add(verb);
            signature.Add(refKind);
            signature.Add(refObject);
            picksCard |= verb == "SelectCard";
            potionRow[i] = verb is "UsePotion" or "DiscardPotion";
            option[i] = verb == "SelectCard" && source != null && _refIndex?.GetValue(source) is int index ? index : -1;
            if (verb == "PickOfferCard")
            {
                offered.Add(refObject);
            }

            // Skip on a card reward closes the screen but leaves the reward on the reward screen.
            keepsReward[i] = refObject is CardRewardAlternative { AfterSelected: PostAlternateCardRewardAction.EndSelectionAndDoNotCompleteReward };
            int cost = 0;
            if (refKind == "ShopEntry" && refObject is MerchantEntry entry)
            {
                items[i] = ShopItem(entry);
                cost = entry.Cost; // the same thing at another price is another choice
            }

            string? content = ContentKey(items[i] ?? refObject);
            sameAs[i] = content == null ? null : $"{verb}|{content}|{cost}";
        }

        string kind = _askedKind!.GetValue(loop)?.ToString() ?? "";
        object? prompt = null;
        int[] picked = Array.Empty<int>();
        if (kind == "CardSelect" && _selectionPrompt != null && _askedSelection!.GetValue(loop) is { } selection)
        {
            prompt = _selectionPrompt.GetValue(selection);
            picked = _askedPicked!.GetValue(loop) is int[] counts ? (int[])counts.Clone() : picked;
        }

        return new Asked
        {
            Step = step,
            Kind = kind,
            InCombat = CombatManager.Instance?.IsInProgress ?? false,
            Room = room,
            InShopRoom = room is MerchantRoom,
            RunKey = RunIdentity.ActiveKey(),
            Rows = rows,
            Items = items,
            PicksCard = picksCard,
            Signature = signature.ToArray(),
            KeepsReward = keepsReward,
            SameAs = sameAs,
            OfferedCards = offered.ToArray(),
            PotionRow = potionRow,
            Prompt = prompt,
            Option = option,
            Picked = picked,
        };
    }

    /// <summary>
    /// What is for sale in a shop slot. The Courier restocks a bought slot by refilling the same entry object
    /// (<c>MerchantEntry.RestockAfterPurchase</c>), so the slot cannot stand for the item; the item object can.
    /// </summary>
    internal static object ShopItem(MerchantEntry entry) => entry switch
    {
        MerchantCardEntry card => (object?)card.CreationResult ?? entry,
        MerchantRelicEntry relic => (object?)relic.Model ?? entry,
        MerchantPotionEntry potion => (object?)potion.Model ?? entry,
        _ => entry,
    };

    /// <summary>
    /// What an option gives, for telling identical options apart from different ones: two copies of the same card
    /// (same upgrade and enchantment), potion or relic are the same choice. Null for anything else.
    /// </summary>
    internal static string? ContentKey(object? target) => target switch
    {
        CardCreationResult result => ContentKey(result.Card),
        CardModel card => $"card:{card.Id}:{card.CurrentUpgradeLevel}:{card.Enchantment?.Id}",
        PotionModel potion => $"potion:{potion.Id}",
        RelicModel relic => $"relic:{relic.Id}",
        _ => null,
    };
}
