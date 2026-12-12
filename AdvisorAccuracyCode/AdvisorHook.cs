using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Rewards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace AdvisorAccuracyCode;

/// <summary>
/// Reads SpireAdvisor's own bookkeeping instead of guessing what the player did. SpireAdvisor keeps the last
/// decision it asked the model about (<c>_asked*</c> fields of <c>AdvisorLoop</c>) until the next decision shows
/// up; then <c>ResolvePrevious</c> works out which of those actions the player took and stores it in
/// <c>_prevAction</c>. Everything is looked up by name, so a SpireAdvisor update that renames these turns the
/// mod off (logged once) rather than breaking the game.
/// </summary>
internal static class AdvisorHook
{
    public const string AssemblyName = "SpireAdvisor";
    private const string LoopTypeName = "SpireAdvisor.Advisor.AdvisorLoop";

    private static FieldInfo? _askedOpen;
    private static FieldInfo? _askedStep;
    private static FieldInfo? _askedKind;
    private static FieldInfo? _asked;
    private static FieldInfo? _askedReply;
    private static FieldInfo? _prevAction;
    private static FieldInfo? _autoPlay;
    private static PropertyInfo? _autoPlayEnabled;
    private static FieldInfo? _actionVerb;
    private static FieldInfo? _actionSource;
    private static FieldInfo? _refKind;
    private static FieldInfo? _refObject;

    private static readonly bool Debug = System.Environment.GetEnvironmentVariable("ADVISOR_ACCURACY_DEBUG") == "1";
    private static PropertyInfo? _lastScan;
    private static string? _lastScanText;

    private static Asked? _pending;
    private static int _lastSeenStep = -1;
    private static bool _failed;

    public static bool Hooked { get; private set; }

    public static bool Install(Harmony harmony, Assembly assembly)
    {
        try
        {
            Type loop = assembly.GetType(LoopTypeName, throwOnError: true)!;
            Type legalAction = assembly.GetType("SpireHost.Driver.LegalAction", throwOnError: true)!;
            Type gameRef = assembly.GetType("SpireHost.Driver.GameRef", throwOnError: true)!;

            _askedOpen = Field(loop, "_askedOpen");
            _askedStep = Field(loop, "_askedStep");
            _askedKind = Field(loop, "_askedKind");
            _asked = Field(loop, "_asked");
            _askedReply = Field(loop, "_askedReply");
            _prevAction = Field(loop, "_prevAction");
            _autoPlay = Field(loop, "_autoPlay");
            _autoPlayEnabled = _autoPlay.FieldType.GetProperty("Enabled")
                               ?? throw new MissingMemberException(_autoPlay.FieldType.FullName, "Enabled");
            _actionVerb = Field(legalAction, "Verb");
            _actionSource = Field(legalAction, "Source");
            _refKind = Field(gameRef, "Kind");
            _refObject = Field(gameRef, "Object");

            MethodInfo onFrame = AccessTools.Method(loop, "OnFrame")
                                 ?? throw new MissingMethodException(LoopTypeName, "OnFrame");
            MethodInfo resolve = AccessTools.Method(loop, "ResolvePrevious")
                                 ?? throw new MissingMethodException(LoopTypeName, "ResolvePrevious");
            MethodInfo assist = AccessTools.Method(loop, "AssistTop")
                                ?? throw new MissingMethodException(LoopTypeName, "AssistTop");

            harmony.Patch(resolve, postfix: new HarmonyMethod(typeof(AdvisorHook), nameof(ResolvePostfix)));
            harmony.Patch(onFrame, postfix: new HarmonyMethod(typeof(AdvisorHook), nameof(OnFramePostfix)));
            harmony.Patch(assist, postfix: new HarmonyMethod(typeof(AdvisorHook), nameof(AssistPostfix)));

            _lastScan = AccessTools.Property(loop, "LastScan");
            AdvisorStyle.Bind(assembly);
            Hooked = true;
            MainFile.Logger.Info($"Hooked SpireAdvisor {assembly.GetName().Version}.");
            return true;
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"SpireAdvisor found but could not be hooked, so accuracy stays off: {e.Message}");
            return false;
        }
    }

    /// <summary>A run was reloaded: the decision SpireAdvisor had open belongs to the discarded timeline.</summary>
    public static void ForgetPending()
    {
        _pending = null;
        _lastSeenStep = -1;
    }

    private static FieldInfo Field(Type type, string name) =>
        AccessTools.Field(type, name) ?? throw new MissingFieldException(type.FullName, name);

    /// <summary>Notes each new asked decision while the game still shows it (room, combat, shop items).</summary>
    private static void OnFramePostfix(object __instance)
    {
        if (_failed)
        {
            return;
        }

        try
        {
            if (Debug)
            {
                LogScan(__instance);
            }

            bool open = (bool)_askedOpen!.GetValue(__instance)!;
            int step = (int)_askedStep!.GetValue(__instance)!;
            if (!open || step == _lastSeenStep)
            {
                SafeTick();
                return;
            }

            _lastSeenStep = step;
            _pending = Capture(__instance, step);
            SafeTick();
            AccuracyTracker.OnAsked(_pending);
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    /// <summary>The player has acted on the asked decision: score it.</summary>
    private static void ResolvePostfix(object __instance)
    {
        if (_failed)
        {
            return;
        }

        try
        {
            Asked? asked = _pending;
            _pending = null;
            if (asked == null)
            {
                return;
            }

            int action = (int)_prevAction!.GetValue(__instance)!;
            JsonObject? reply = _askedReply!.GetValue(__instance) as JsonObject;
            object? autoPlay = _autoPlay!.GetValue(__instance);
            bool auto = autoPlay != null && (bool)_autoPlayEnabled!.GetValue(autoPlay)!;
            AccuracyTracker.Record(asked, action, reply, auto || asked.Assisted);
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    /// <summary>F9 played the advisor's top action for the player: that move is not the player's.</summary>
    private static void AssistPostfix(bool __result)
    {
        if (__result && _pending != null)
        {
            _pending.Assisted = true;
        }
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
        RunState? run = RunManager.Instance.DebugOnlyGetState();
        AbstractRoom? room = run?.CurrentRoom;
        IList actions = (IList)_asked!.GetValue(loop)!;
        object?[] items = new object?[actions.Count];
        bool[] proceed = new bool[actions.Count];
        bool picksCard = false;
        bool[] keepsReward = new bool[actions.Count];
        string?[] sameAs = new string?[actions.Count];
        List<object?> offered = new();
        List<object?> signature = new();
        Player? player = run?.Players.FirstOrDefault();
        if (player != null)
        {
            signature.Add(player.Gold);
            signature.Add(player.Creature.CurrentHp);
            signature.Add(player.Deck.Cards.Count);
            signature.Add(player.Relics.Count);
            signature.Add(player.PotionSlots.Count(potion => potion != null));
        }

        for (int i = 0; i < actions.Count; i++)
        {
            object action = actions[i]!;
            string verb = _actionVerb!.GetValue(action)!.ToString()!;
            proceed[i] = verb == "Proceed";
            picksCard |= verb == "SelectCard";
            object source = _actionSource!.GetValue(action)!;
            string refKind = _refKind!.GetValue(source)!.ToString()!;
            object? refObject = _refObject!.GetValue(source);
            signature.Add(verb);
            signature.Add(refKind);
            signature.Add(refObject);
            if (verb == "PickOfferCard")
            {
                offered.Add(refObject);
            }

            // Skip on a card reward closes the screen but leaves the reward on the reward screen.
            keepsReward[i] = refObject is CardRewardAlternative alt && alt.AfterSelected == PostAlternateCardRewardAction.EndSelectionAndDoNotCompleteReward;
            if (refKind == "ShopEntry" && refObject is MerchantEntry entry)
            {
                items[i] = ShopItem(entry);
            }

            string? content = ContentKey(items[i] ?? refObject);
            sameAs[i] = content == null ? null : verb + "|" + content;
        }

        return new Asked
        {
            Step = step,
            Kind = _askedKind!.GetValue(loop)!.ToString()!,
            InCombat = CombatManager.Instance.IsInProgress,
            Room = room,
            InMerchantRoom = room is MerchantRoom,
            RunKey = AccuracyTracker.RunKeyOf(run),
            Items = items,
            Proceed = proceed,
            PicksCard = picksCard,
            Signature = signature.ToArray(),
            KeepsReward = keepsReward,
            SameAs = sameAs,
            OfferedCards = offered.ToArray(),
        };
    }

    /// <summary>
    /// What is for sale in a shop slot. The Courier restocks a bought slot by refilling the same entry object
    /// (<c>MerchantEntry.RestockAfterPurchase</c>), so the slot cannot stand for the item; the item object can.
    /// </summary>
    private static object ShopItem(MerchantEntry entry) => entry switch
    {
        MerchantCardEntry card => (object?)card.CreationResult ?? entry,
        MerchantRelicEntry relic => (object?)relic.Model ?? entry,
        MerchantPotionEntry potion => (object?)potion.Model ?? entry,
        _ => entry,
    };

    /// <summary>
    /// Run bookkeeping and the panel touch game state that can be half-built for a frame (loading a run), so an
    /// error there skips the frame instead of turning the mod off. Logged once per kind of error.
    /// </summary>
    private static void SafeTick()
    {
        try
        {
            AccuracyTracker.Tick();
        }
        catch (Exception e)
        {
            if (_tickErrors.Add(e.GetType().FullName + e.StackTrace?.Split('\n').FirstOrDefault()))
            {
                MainFile.Logger.Warn($"Skipped a frame after an error: {e}");
            }
        }
    }

    private static readonly HashSet<string> _tickErrors = new();

    /// <summary>
    /// What an option gives, for telling identical options apart from different ones: two copies of the same card
    /// (same upgrade and enchantment), potion or relic are the same choice. Null for anything else.
    /// </summary>
    private static string? ContentKey(object? target) => target switch
    {
        CardCreationResult result => ContentKey(result.Card),
        CardModel card => $"card:{card.Id}:{card.CurrentUpgradeLevel}:{card.Enchantment?.Id}",
        PotionModel potion => $"potion:{potion.Id}",
        RelicModel relic => $"relic:{relic.Id}",
        _ => null,
    };

    private static void Fail(Exception e)
    {
        _failed = true;
        MainFile.Logger.Warn($"Accuracy turned off after an error reading SpireAdvisor: {e}");
    }
}

/// <summary>One decision SpireAdvisor asked the model about, as it looked when it was shown.</summary>
internal sealed class Asked
{
    public int Step;
    public string Kind = "";
    public bool InCombat;
    public AbstractRoom? Room;
    public bool InMerchantRoom;
    public string? RunKey;

    /// <summary>Per action row: the shop item it buys, or null.</summary>
    public object?[] Items = Array.Empty<object?>();

    /// <summary>Per action row: whether it leaves (PROCEED).</summary>
    public bool[] Proceed = Array.Empty<bool>();

    /// <summary>Whether any action selects a card (a card select that only offers confirm/cancel does not).</summary>
    public bool PicksCard;

    public bool Assisted;

    /// <summary>
    /// What the decision looked like: the player's gold, HP, deck size, relic and potion counts, then every action
    /// (verb, target kind, target object). Cancelling a choice brings the same decision back with the same
    /// signature; a choice that went through changes it.
    /// </summary>
    public object?[] Signature = Array.Empty<object?>();

    /// <summary>Per action row: a key shared by rows that give exactly the same thing (null = unlike any other).</summary>
    public string?[] SameAs = Array.Empty<string?>();

    /// <summary>Per action row: whether taking it leaves a card reward on the reward screen to reopen (Skip).</summary>
    public bool[] KeepsReward = Array.Empty<bool>();

    /// <summary>The cards a card reward offers (the same objects every time the reward is opened).</summary>
    public object?[] OfferedCards = Array.Empty<object?>();

    /// <summary>Whether this is the same card reward reopened, whatever was taken from the reward screen meanwhile.</summary>
    public bool SameCardOffer(Asked other)
    {
        if (Kind != "CardReward" || other.Kind != "CardReward" || !ReferenceEquals(Room, other.Room)
            || OfferedCards.Length == 0 || OfferedCards.Length != other.OfferedCards.Length)
        {
            return false;
        }

        for (int i = 0; i < OfferedCards.Length; i++)
        {
            if (!ReferenceEquals(OfferedCards[i], other.OfferedCards[i]))
            {
                return false;
            }
        }

        return true;
    }

    public bool SameDecision(Asked other)
    {
        if (Kind != other.Kind || !ReferenceEquals(Room, other.Room) || Signature.Length != other.Signature.Length)
        {
            return false;
        }

        for (int i = 0; i < Signature.Length; i++)
        {
            object? a = Signature[i];
            object? b = other.Signature[i];
            bool same = a is string || a is ValueType ? Equals(a, b) : ReferenceEquals(a, b);
            if (!same)
            {
                return false;
            }
        }

        return true;
    }
}
