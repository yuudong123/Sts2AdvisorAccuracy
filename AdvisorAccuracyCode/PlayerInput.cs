using System.Collections;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;

namespace AdvisorAccuracyCode;

/// <summary>One input of the local player outside combat, as the game received it.</summary>
internal readonly record struct PlayerEvent(string Kind, object? Target = null, int Index = -1)
{
    public override string ToString() => $"{Kind} {Target?.GetType().Name ?? "-"} #{Index}";
}

/// <summary>
/// The local player's inputs outside combat since the last decision, for advisors that do not log them
/// themselves (AIow). Every patch only records its arguments; kinds are named after AIow's action kinds.
/// <para>SpireAdvisor logs inputs the same way (its <c>InputLog</c>); these entry points follow it, plus the
/// card select screens, which SpireAdvisor reads from its own selection state instead.</para>
/// </summary>
internal static class PlayerInput
{
    private const int MaxEvents = 64;

    private static readonly List<PlayerEvent> Log = new(8);

    private static bool _installed;

    public static IReadOnlyList<PlayerEvent> Events => Log;

    public static void Clear() => Log.Clear();

    public static void Install(Harmony h)
    {
        if (_installed)
        {
            return;
        }

        _installed = true;
        int patched = 0;
        int missing = 0;

        void Patch(Type type, string method, string handler, bool postfix = false)
        {
            try
            {
                MethodInfo? target = AccessTools.Method(type, method);
                if (target == null)
                {
                    missing++;
                    MainFile.Logger.Warn($"Input not followed: {type.Name}.{method} is missing in this game version.");
                    return;
                }

                HarmonyMethod patch = new(typeof(PlayerInput).GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Static));
                h.Patch(target, prefix: postfix ? null : patch, postfix: postfix ? patch : null);
                patched++;
            }
            catch (Exception e)
            {
                missing++;
                Errors.Report($"Could not follow {type.Name}.{method}", e);
            }
        }

        Patch(typeof(ActionQueueSynchronizer), nameof(ActionQueueSynchronizer.RequestEnqueue), nameof(PreEnqueue));
        Patch(typeof(MapSelectionSynchronizer), nameof(MapSelectionSynchronizer.OnLocalPlayerVotedFor), nameof(PreMapVote));
        Patch(typeof(EventSynchronizer), nameof(EventSynchronizer.ChooseLocalOption), nameof(PreEventOption));
        Patch(typeof(NEventRoom), nameof(NEventRoom.OptionButtonClicked), nameof(PreEventOptionButton));
        Patch(typeof(RestSiteSynchronizer), nameof(RestSiteSynchronizer.ChooseLocalOption), nameof(PreRestOption));
        Patch(typeof(MerchantSynchronizer), nameof(MerchantSynchronizer.PurchaseLocalEntry), nameof(PrePurchase));
        Patch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.SelectLocalReward), nameof(PreReward));
        Patch(typeof(RewardsSetSynchronizer), nameof(RewardsSetSynchronizer.SkipLocalRewardsSet), nameof(PreLeave));
        Patch(typeof(TreasureRoomRelicSynchronizer), nameof(TreasureRoomRelicSynchronizer.PickRelicLocally), nameof(PreRelic));
        Patch(typeof(TreasureRoomRelicSynchronizer), nameof(TreasureRoomRelicSynchronizer.SkipRelicLocally), nameof(PreRelicSkip));
        Patch(typeof(RunManager), nameof(RunManager.Proceed), nameof(PreLeave));
        Patch(typeof(RunManager), nameof(RunManager.ProceedFromTerminalRewardsScreen), nameof(PreLeave));
        Patch(typeof(NMerchantRoom), "OnProceedButtonReleased", nameof(PreLeave));
        Patch(typeof(NMerchantInventory), nameof(NMerchantInventory.Close), nameof(PreInventoryClose));
        Patch(typeof(NRestSiteRoom), "OnProceedButtonReleased", nameof(PreLeave));
        Patch(typeof(NCardRewardSelectionScreen), "SelectCard", nameof(PreRewardCard));
        Patch(typeof(NCardRewardSelectionScreen), "OnAlternateRewardSelected", nameof(PreRewardAlternative));
        Patch(typeof(NChooseABundleSelectionScreen), "ConfirmSelection", nameof(PreBundleConfirm));
        Patch(typeof(NChooseABundleSelectionScreen), "OnSkipButtonReleased", nameof(PreSkip));
        Patch(typeof(CrystalSphereMinigame), nameof(CrystalSphereMinigame.CellClicked), nameof(PreCrystalCell));
        Patch(typeof(NChooseACardSelectionScreen), "SelectHolder", nameof(PreChooseACard));
        Patch(typeof(NChooseACardSelectionScreen), "OnSkipButtonReleased", nameof(PreLeave));

        // The card grids: a click picks or unpicks a card; then confirm, back out of the preview, or close.
        foreach (Type grid in new[]
                 {
                     typeof(NDeckCardSelectScreen), typeof(NDeckUpgradeSelectScreen), typeof(NDeckTransformSelectScreen),
                     typeof(NDeckEnchantSelectScreen), typeof(NSimpleCardSelectScreen),
                 })
        {
            Patch(grid, "OnCardClicked", nameof(PostCardClicked), postfix: true);
            if (grid != typeof(NSimpleCardSelectScreen))
            {
                Patch(grid, "ConfirmSelection", nameof(PreConfirm));
                Patch(grid, "CancelSelection", nameof(PreUnpickAll));
                Patch(grid, "CloseSelection", nameof(PreLeave));
            }
        }

        Patch(typeof(NDeckTransformSelectScreen), "CompleteSelection", nameof(PreConfirm));
        MainFile.Logger.Info($"Following the player's inputs at {patched} game entry points{(missing > 0 ? $" ({missing} missing)" : "")}.");
    }

    /// <summary>A private field of the game, or null if this game version does not have it.</summary>
    private static object? Read(object instance, string field)
    {
        try
        {
            return AccessTools.Field(instance.GetType(), field)?.GetValue(instance);
        }
        catch (Exception e)
        {
            Errors.Report($"Could not read {instance.GetType().Name}.{field}", e);
            return null;
        }
    }

    private static void Add(string kind, object? target = null, int index = -1)
    {
        // Combat is never scored, and its inputs would only make the decision around it unreadable.
        if (Log.Count < MaxEvents && !(CombatManager.Instance?.IsInProgress ?? false))
        {
            Log.Add(new PlayerEvent(kind, target, index));
        }
    }

    private static Player? LocalPlayer()
    {
        RunState? run = RunManager.Instance?.DebugOnlyGetState();
        return run != null && run.Players.Count == 1 ? run.Players[0] : null;
    }

    private static PotionModel? PotionAt(Player? player, uint slot) =>
        player?.PotionSlots is { } slots && slot < slots.Count ? slots[(int)slot] : null;

    private static void PreEnqueue(GameAction action)
    {
        switch (action)
        {
            case UsePotionAction use:
                Add("UsePotion", PotionAt(use.Player, use.PotionIndex), (int)use.PotionIndex);
                break;
            case DiscardPotionGameAction discard when Read(discard, "_potionSlotIndex") is uint slot:
                Add("DiscardPotion", PotionAt(LocalPlayer(), slot), (int)slot);
                break;
        }
    }

    private static void PreMapVote(MapCoord coord) => Add("MapMove", coord);

    private static void PreEventOption(int index) => Add("EventOption", null, index);

    private static void PreEventOptionButton(NEventRoom __instance, EventOption option, int index)
    {
        // Proceed options finish the event without a vote; SpireAdvisor logs them here for the same reason.
        if (option == null || option.IsLocked || !option.IsProceed || Read(__instance, "_event") is not EventModel { IsFinished: false })
        {
            return;
        }

        Add("EventOption", option, index);
    }

    private static void PreRestOption(int index) => Add("RestOption", null, index);

    private static void PrePurchase(MerchantEntry entry)
    {
        if (entry != null && entry.IsStocked && entry.EnoughGold)
        {
            Add("Buy", entry);
        }
    }

    private static void PreReward(Reward reward)
    {
        if (reward != null && !reward.SuccessfullySelected)
        {
            Add("TakeReward", reward);
        }
    }

    private static void PreRelic(int? index) => Add(index.HasValue ? "PickRelic" : "SkipRelic", null, index ?? -1);

    private static void PreRelicSkip() => Add("SkipRelic");

    private static void PreLeave() => Add("Leave");

    private static void PreSkip() => Add("Skip");

    private static void PreInventoryClose(NMerchantInventory __instance)
    {
        if (__instance.IsOpen)
        {
            Add("Leave");
        }
    }

    private static void PreRewardCard(NCardHolder cardHolder) => Add("PickCardReward", cardHolder?.CardNode?.Model);

    private static void PreRewardAlternative(int index) => Add("CardRewardAlt", null, index);

    private static void PreBundleConfirm(NChooseABundleSelectionScreen __instance)
    {
        if (Read(__instance, "_selectedBundle") is NCardBundle { Bundle: { Count: > 0 } bundle })
        {
            Add("PickBundle", bundle[0]);
        }
    }

    private static void PreCrystalCell(CrystalSphereMinigame __instance, CrystalSphereCell clickedCell)
    {
        if (clickedCell != null)
        {
            Add("MinigameCell", clickedCell, (int)__instance.CrystalSphereTool);
        }
    }

    private static void PreChooseACard(NCardHolder cardHolder) => Add("SelectCard", cardHolder?.CardNode?.Model);

    private static void PostCardClicked(object __instance, CardModel card)
    {
        if (card == null)
        {
            return;
        }

        bool picked = SelectedCards(__instance) is { } selected && selected.Cast<object>().Contains(card);
        Add(picked ? "SelectCard" : "Unpick", card);
    }

    private static void PreConfirm() => Add("ConfirmSelection");

    private static void PreUnpickAll() => Add("Unpick");

    /// <summary>The cards picked so far on a card grid screen, or null if it does not say.</summary>
    public static IEnumerable? SelectedCards(object? screen)
    {
        try
        {
            return screen == null ? null : AccessTools.Field(screen.GetType(), "_selectedCards")?.GetValue(screen) as IEnumerable;
        }
        catch (Exception e)
        {
            Errors.Report("Could not read the picked cards", e);
            return null;
        }
    }

    /// <summary>How many cards a card grid screen takes at most, or null if it does not say.</summary>
    public static int? MaxSelect(object? screen)
    {
        try
        {
            object? prefs = screen == null ? null : AccessTools.Field(screen.GetType(), "_prefs")?.GetValue(screen);
            return prefs != null && AccessTools.Property(prefs.GetType(), "MaxSelect")?.GetValue(prefs) is int max ? max : null;
        }
        catch (Exception e)
        {
            Errors.Report("Could not read how many cards a selection takes", e);
            return null;
        }
    }
}
