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
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AdvisorAccuracyCode;

/// <summary>
/// Reads AIow's decisions. AIow's session (<c>ModEntry.session</c>) keeps the decision it is showing hints for:
/// <c>requested</c>, a frame with one handle per legal action, and <c>prediction</c>, the model's answer with
/// one policy logit per handle. A new frame object means a new decision. AIow does not work out what the
/// player chose, so <see cref="PlayerInput"/> logs the player's inputs and they are matched to the handles of
/// the decision when the next one shows up, the way SpireAdvisor does it.
/// <para>Everything is looked up by name. If AIow changes so that a required name is gone, the hook is not
/// installed (logged once). Errors while running are logged once each and skip that step; if every frame
/// fails for a while, the hook switches itself off.</para>
/// </summary>
internal static class AiowHook
{
    public const string AssemblyName = "AIow";

    /// <summary>The AIow releases this hook was written against.</summary>
    private const string TestedRelease = "0.1.";

    private const int FailedFramesBeforeOff = 600;

    // Required.
    private static FieldInfo? _session;
    private static FieldInfo? _requested;
    private static FieldInfo? _prediction;
    private static PropertyInfo? _predictionResult;
    private static PropertyInfo? _logits;
    private static PropertyInfo? _handles;
    private static PropertyInfo? _hKind;
    private static PropertyInfo? _hA;
    private static PropertyInfo? _hRef;
    private static PropertyInfo? _hSlot;
    private static PropertyInfo? _hTool;

    // Optional.
    private static FieldInfo? _root;
    private static FieldInfo? _play;
    private static PropertyInfo? _playActive;

    /// <summary>One legal action of a decision, as AIow's handle names it.</summary>
    private sealed record Row(string Kind, object? A, object? Ref, int Slot, float Tool);

    /// <summary>The decision shown, as captured when AIow's answer for it arrived.</summary>
    private sealed record Pending(Asked Asked, Row[] Rows, Policy? Policy);

    private static Pending? _pending;
    private static object? _seenFrame;
    private static bool _captureDue;
    private static int _step;

    /// <summary>The card select prompt being followed and the card behind each of its option numbers.</summary>
    private static object? _prompt;
    private static readonly Dictionary<int, object?> PromptCards = new();

    private static int _failedFrames;
    private static bool _off;
    private static bool _warnedLogits;

    public static bool Hooked { get; private set; }

    public static bool Install(Harmony harmony, Assembly assembly)
    {
        try
        {
            Type entry = assembly.GetType("Sts2AiMod.ModEntry", throwOnError: true)!;
            Type session = entry.GetNestedType("Session", BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new TypeLoadException("Sts2AiMod.ModEntry+Session");

            _session = Field(entry, "session", session);
            _requested = Field(session, "requested");
            _prediction = Field(session, "prediction");
            _predictionResult = Property(_prediction.FieldType, "Result");
            _logits = Property(_predictionResult.PropertyType, "PolicyLogits", typeof(float[]));
            _handles = Property(_requested.FieldType, "Handles");
            Type handle = _handles.PropertyType.GetElementType() ?? throw new MissingMemberException("LiveFrame.Handles is not an array");
            _hKind = Property(handle, "Kind");
            _hA = Property(handle, "A");
            _hRef = Property(handle, "Ref");
            _hSlot = Property(handle, "Slot", typeof(int));
            _hTool = Property(handle, "Tool", typeof(float));
            MethodInfo tick = AccessTools.Method(session, "Tick") ?? throw new MissingMethodException(session.FullName, "Tick");

            _root = AccessTools.Field(session, "root");
            _play = AccessTools.Field(session, "play");
            _playActive = _play == null ? null : AccessTools.Property(_play.FieldType, "Active");
            if (_playActive?.PropertyType != typeof(bool))
            {
                _play = null;
                MainFile.Logger.Warn("AIow's AI play switch was not found; moves it plays itself will be scored like the player's.");
            }

            harmony.Patch(tick, postfix: new HarmonyMethod(typeof(AiowHook), nameof(TickPostfix)));

            // AIow's own moves (AI play, single step) go through its executor; without this they count as the player's.
            if (assembly.GetType("Sts2AiMod.HandleExec") is { } exec && AccessTools.Method(exec, "Execute") is { } execute)
            {
                harmony.Patch(execute, postfix: new HarmonyMethod(typeof(AiowHook), nameof(ExecutePostfix)));
            }
            else
            {
                MainFile.Logger.Warn("AIow's executor was not found; moves its single step plays will be scored like the player's.");
            }

            PlayerInput.Install(harmony);
            Hooked = true;
            AccuracyTracker.SetHooked(AccuracyTracker.Aiow);

            string? version = ReleaseVersion(assembly);
            MainFile.Logger.Info($"Hooked AIow {version ?? "(version unknown)"}.");
            if (version != null && !version.StartsWith(TestedRelease, StringComparison.Ordinal))
            {
                MainFile.Logger.Info($"This build was made for AIow {TestedRelease}x; if the match rate looks wrong, check for an update of Advisor Accuracy.");
            }

            return true;
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"AIow was found but this version cannot be read, so its match rate stays off: {e.Message}");
            return false;
        }
    }

    /// <summary>A run is being loaded from a save: the decision on screen belongs to what is discarded.</summary>
    public static void ForgetPending()
    {
        _pending = null;
        _seenFrame = null;
        _captureDue = false;
        PlayerInput.Clear();
    }

    /// <summary>
    /// The decision on screen of run <paramref name="runKey"/>, if the player has already acted on it. Asked
    /// while the game writes a run save: that save then holds the choice's outcome, although it is matched to
    /// the decision only when the next one shows up.
    /// </summary>
    public static Asked? OpenDecisionActedOn(string runKey)
    {
        Asked? asked = _pending?.Asked;
        return asked != null && asked.RunKey == runKey && (asked.Kind == "CardSelect" || PlayerInput.Events.Count > 0) ? asked : null;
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

    private static PropertyInfo Property(Type type, string name, Type? propertyType = null)
    {
        PropertyInfo property = AccessTools.Property(type, name) ?? throw new MissingMemberException(type.FullName, name);
        if (propertyType != null && property.PropertyType != propertyType)
        {
            throw new MissingMemberException($"{type.FullName}.{name} is {property.PropertyType.Name}, not {propertyType.Name}");
        }

        return property;
    }

    /// <summary>AIow's release number, from its manifest beside the DLL; null if that cannot be read.</summary>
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
            Errors.Report("Could not read AIow's version", e);
        }

        return null;
    }

    /// <summary>Every frame of AIow's session: follow the decision it shows, then tick.</summary>
    private static void TickPostfix(object __instance)
    {
        if (_off)
        {
            return;
        }

        bool ok = true;
        Asked? opened = null;
        try
        {
            object? frame = _requested!.GetValue(__instance);
            if (!ReferenceEquals(frame, _seenFrame))
            {
                _seenFrame = frame;
                _captureDue = frame != null;
                if (frame != null)
                {
                    OnNewFrame();
                }
            }

            if (_captureDue && frame != null && _prediction!.GetValue(__instance) is Task { IsCompletedSuccessfully: true } prediction)
            {
                _captureDue = false;
                opened = OnAnswered(__instance, frame, prediction);
            }
        }
        catch (Exception e)
        {
            ok = false;
            _captureDue = false;
            Errors.Report("Could not read AIow's decision", e);
        }

        try
        {
            AccuracyTracker.Tick();
            if (opened != null)
            {
                AccuracyTracker.OnAsked(AccuracyTracker.Aiow, opened);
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
            MainFile.Logger.Warn("The AIow match rate is switched off until the game restarts: reading AIow failed on every frame (see the warnings above).");
        }
    }

    /// <summary>
    /// AIow shows a new frame. If the player acted on the decision shown before, that decision is over: match
    /// the inputs to it. Without an input it may still be the same decision (AIow builds a new frame after any
    /// pause); the answer for the new frame tells.
    /// </summary>
    private static void OnNewFrame()
    {
        if (_pending == null)
        {
            PlayerInput.Clear();
            return;
        }

        if (PlayerInput.Events.Count == 0)
        {
            return;
        }

        Pending p = _pending;
        _pending = null;
        int action = Match(p.Rows, PlayerInput.Events);
        if (AccuracyTracker.Debug)
        {
            MainFile.Logger.Info($"[debug] AIow step {p.Asked.Step} inputs: {string.Join(", ", PlayerInput.Events)} -> row {action}");
        }

        PlayerInput.Clear();
        AccuracyTracker.Record(AccuracyTracker.Aiow, p.Asked, action, p.Policy, p.Asked.Assisted || AiPlayOn());
    }

    /// <summary>AIow's answer for the frame on screen arrived: this is the decision the player now sees.</summary>
    private static Asked? OnAnswered(object session, object frame, Task prediction)
    {
        Row[] rows = ReadRows(frame);
        if (rows.Length == 0)
        {
            return null;
        }

        object? root = _root?.GetValue(session);
        Asked asked = Capture(rows, root);

        if (_pending is { } old)
        {
            if (old.Asked.SameDecision(asked))
            {
                return null; // the same decision in a new frame: keep following the one already open
            }

            // The decision shown before closed without any input of the player's (a map peek, an AIow reset).
            _pending = null;
        }

        if (asked.InCombat)
        {
            PlayerInput.Clear();
            return null;
        }

        if (PlayerInput.Events.Count > 0)
        {
            // The player chose before the advice was there.
            if (AccuracyTracker.Debug)
            {
                MainFile.Logger.Info($"[debug] AIow {asked.Kind} chosen before the advice: not followed");
            }

            return null;
        }

        float[]? logits = _predictionResult!.GetValue(prediction) is { } result ? _logits!.GetValue(result) as float[] : null;
        Policy? policy = null;
        if (logits != null && logits.Length == rows.Length)
        {
            (double[] prob, bool[] banned) = Policy.Softmax(logits);
            policy = Policy.FromProbabilities(prob, banned, asked.SameAs);
        }
        else if (!_warnedLogits)
        {
            _warnedLogits = true;
            MainFile.Logger.Warn($"AIow's answer does not have one value per action ({logits?.Length ?? 0} for {rows.Length}); those decisions are not scored.");
        }

        asked.Step = ++_step;
        _pending = new Pending(asked, rows, policy);
        if (AccuracyTracker.Debug)
        {
            MainFile.Logger.Info($"[debug] AIow step {asked.Step} {asked.Kind}: {string.Join(" | ", rows.Select(r => r.Kind))} logits [{string.Join(", ", logits?.Select(l => l.ToString("0.###")) ?? Array.Empty<string>())}]");
        }

        return asked;
    }

    private static Row[] ReadRows(object frame)
    {
        if (_handles!.GetValue(frame) is not Array handles)
        {
            return Array.Empty<Row>();
        }

        Row[] rows = new Row[handles.Length];
        for (int i = 0; i < rows.Length; i++)
        {
            rows[i] = handles.GetValue(i) is { } h ? ReadRow(h) : new Row("", null, null, -1, 0f);
        }

        return rows;
    }

    /// <summary>
    /// The decision kind, in SpireAdvisor's names: from the actions on offer, or for a decision of only leaving
    /// and potions, from the screen.
    /// </summary>
    private static string KindOf(Row[] rows, object? root, AbstractRoom? room)
    {
        foreach (Row r in rows)
        {
            string? kind = r.Kind switch
            {
                "MapMove" => "Map",
                "PickCardReward" or "CardRewardAlt" => "CardReward",
                "EventOption" => "Event",
                "RestOption" => "Rest",
                "SelectCard" or "ConfirmSelection" => "CardSelect",
                "PickBundle" => "Bundle",
                "MinigameCell" => "Crystal",
                "Buy" => "Shop",
                "TakeReward" => "Reward",
                "PickRelic" or "SkipRelic" => "Treasure",
                "PlayCard" or "EndTurn" => "Combat",
                _ => null,
            };
            if (kind != null)
            {
                return kind;
            }
        }

        return root switch
        {
            NRestSiteRoom => "Rest",
            NEventRoom => "Event",
            NMerchantRoom => "Shop",
            _ when room is MerchantRoom => "Shop",
            _ => "Other",
        };
    }

    private static Asked Capture(Row[] rows, object? root)
    {
        RunState? run = RunIdentity.ActiveRun();
        AbstractRoom? room = run?.CurrentRoom;
        string kind = KindOf(rows, root, room);
        int n = rows.Length;

        object?[] items = new object?[n];
        bool[] keepsReward = new bool[n];
        string?[] sameAs = new string?[n];
        bool[] potionRow = new bool[n];
        int[] option = new int[n];
        List<object?> offered = new();
        List<object?> signature = new(6 + n * 4);

        Player? player = run?.Players.FirstOrDefault();
        if (player != null)
        {
            signature.Add(player.Gold);
            signature.Add(player.Creature?.CurrentHp ?? 0);
            signature.Add(player.Deck?.Cards.Count ?? 0);
            signature.Add(player.Relics?.Count ?? 0);
            signature.Add(player.PotionSlots?.Count(potion => potion != null) ?? 0);
        }

        // A card reward lists its cards first, then its alternatives (numbered on after the cards).
        int cards = rows.Count(r => r.Kind == "PickCardReward");
        IList? alternatives = kind == "CardReward" && root != null ? AccessTools.Field(root.GetType(), "_extraOptions")?.GetValue(root) as IList : null;

        for (int i = 0; i < n; i++)
        {
            Row r = rows[i];
            signature.Add(r.Kind);
            signature.Add(r.A);
            signature.Add(r.Ref);
            signature.Add(r.Slot);
            potionRow[i] = r.Kind is "UsePotion" or "DiscardPotion";
            option[i] = r.Kind == "SelectCard" ? r.Slot : -1;
            if (r.Kind == "PickCardReward")
            {
                offered.Add(r.A);
            }

            if (r.Kind == "CardRewardAlt" && alternatives != null && r.Slot - cards >= 0 && r.Slot - cards < alternatives.Count)
            {
                // Skip closes the card reward but leaves it on the reward screen.
                keepsReward[i] = alternatives[r.Slot - cards] is CardRewardAlternative { AfterSelected: PostAlternateCardRewardAction.EndSelectionAndDoNotCompleteReward };
            }

            int cost = 0;
            if (r.Kind == "Buy" && (r.Ref ?? r.A) is MerchantEntry entry)
            {
                items[i] = AdvisorHook.ShopItem(entry);
                cost = entry.Cost; // the same thing at another price is another choice
            }

            // A bundle is named by its first card only, which does not make two bundles the same.
            string? content = r.Kind == "PickBundle" ? null : AdvisorHook.ContentKey(items[i] ?? r.A);
            sameAs[i] = content == null ? null : $"{r.Kind}|{content}|{cost}";
        }

        bool picksCard = false;
        object? prompt = null;
        int[] picked = Array.Empty<int>();
        if (kind == "CardSelect")
        {
            // The selection screen stands for the prompt: every pick of one prompt happens on it.
            prompt = root;
            if (!ReferenceEquals(prompt, _prompt))
            {
                _prompt = prompt;
                PromptCards.Clear();
            }

            foreach (Row r in rows.Where(r => r.Kind == "SelectCard" && r.Slot >= 0))
            {
                PromptCards[r.Slot] = r.A;
            }

            object[] selected = PlayerInput.SelectedCards(root)?.Cast<object>().ToArray() ?? Array.Empty<object>();
            picked = new int[PromptCards.Count == 0 ? 0 : PromptCards.Keys.Max() + 1];
            foreach ((int slot, object? card) in PromptCards)
            {
                picked[slot] = card != null && selected.Contains(card) ? 1 : 0;
            }

            signature.Add(selected.Length);

            // Once as many cards are picked as the prompt takes, what is left is confirming them, not a choice.
            int? max = PlayerInput.MaxSelect(root);
            picksCard = rows.Any(r => r.Kind == "SelectCard") && (max == null || selected.Length < max);
        }

        return new Asked
        {
            Kind = kind,
            InCombat = CombatManager.Instance?.IsInProgress ?? false,
            Room = room,
            InShopRoom = room is MerchantRoom,
            RunKey = RunIdentity.ActiveKey(),
            Rows = n,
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
    /// The row of <paramref name="rows"/> the inputs chose, or -1 when there was none, several that disagree, or
    /// one that matches no row. Inputs after the choice of a kind the decision did not offer come from what the
    /// choice led to: the game moving on by itself (a proceed option, a purchase that closes the shop), the
    /// confirm that finishes a card pick, or a screen AIow handles without asking (a reward screen opened by a
    /// Neow relic, a chest with one relic).
    /// </summary>
    private static int Match(Row[] rows, IReadOnlyList<PlayerEvent> events)
    {
        int found = -1;
        foreach (PlayerEvent e in events)
        {
            if (e.Kind == "Unpick")
            {
                return -1; // the earlier pick is taken back: the next decision shows what is still picked
            }

            int k = MatchOne(rows, e);
            if (k < 0)
            {
                // After the choice, an input of a kind this decision did not offer belongs to a screen the choice
                // led to that AIow does not ask about (a reward screen, a one-relic chest, leaving, confirming the
                // picked card).
                if (found >= 0 && !rows.Any(r => r.Kind == e.Kind))
                {
                    continue;
                }

                return -1;
            }

            if (found >= 0 && found != k)
            {
                return -1;
            }

            found = k;
        }

        return found;
    }

    private static int MatchOne(Row[] rows, PlayerEvent e)
    {
        int cards = rows.Count(r => r.Kind == "PickCardReward");
        for (int i = 0; i < rows.Length; i++)
        {
            Row r = rows[i];
            if (r.Kind != e.Kind)
            {
                continue;
            }

            bool ok = e.Kind switch
            {
                "MapMove" => r.A is MapPoint point && e.Target is MapCoord coord && point.coord.Equals(coord),
                "EventOption" => (e.Target != null && ReferenceEquals(r.A, e.Target)) || r.Slot == e.Index,
                "RestOption" or "PickRelic" => r.Slot == e.Index,
                "Buy" => ReferenceEquals(r.Ref, e.Target) || ReferenceEquals(r.A, e.Target),
                "TakeReward" or "PickCardReward" or "SelectCard" or "PickBundle" or "UsePotion" or "DiscardPotion" => ReferenceEquals(r.A, e.Target),
                "CardRewardAlt" => r.Slot - cards == e.Index,
                // AIow numbers the tools from 0 (small), the game from 1.
                "MinigameCell" => ReferenceEquals(r.Ref, e.Target) && (int)r.Tool == e.Index - 1,
                _ => true, // Leave, SkipRelic, ConfirmSelection
            };
            if (ok)
            {
                return i;
            }
        }

        // Another copy of the same card than the one AIow names (identical cards are one choice anyway).
        if (e.Kind is "SelectCard" or "PickCardReward" && AdvisorHook.ContentKey(e.Target) is { } key)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i].Kind == e.Kind && AdvisorHook.ContentKey(rows[i].A) == key)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    /// <summary>AIow carried out one of its handles itself: if it is a move of the open decision, that move is not the player's.</summary>
    private static void ExecutePostfix(object __result, object h)
    {
        try
        {
            if (_pending is not { } p || __result?.ToString() != "Executed" || h == null)
            {
                return;
            }

            Row done = ReadRow(h);
            if (p.Rows.Any(r => r.Kind == done.Kind && ReferenceEquals(r.A, done.A) && ReferenceEquals(r.Ref, done.Ref) && r.Slot == done.Slot))
            {
                p.Asked.Assisted = true;
            }
        }
        catch (Exception e)
        {
            Errors.Report("Could not tell AIow's own move apart", e);
        }
    }

    private static Row ReadRow(object h) => new(
        _hKind!.GetValue(h)?.ToString() ?? "",
        _hA!.GetValue(h),
        _hRef!.GetValue(h),
        _hSlot!.GetValue(h) is int slot ? slot : -1,
        _hTool!.GetValue(h) is float tool ? tool : 0f);

    private static bool AiPlayOn()
    {
        try
        {
            object? session = _session?.GetValue(null);
            object? play = session == null ? null : _play?.GetValue(session);
            return play != null && _playActive!.GetValue(play) is true;
        }
        catch (Exception e)
        {
            Errors.Report("Could not read AIow's AI play switch", e);
            return false;
        }
    }
}
