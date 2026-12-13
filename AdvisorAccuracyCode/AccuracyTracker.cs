using System.Text.Json.Nodes;

namespace AdvisorAccuracyCode;

/// <summary>
/// Follows the run being played and feeds its <see cref="RunLedger"/>: decisions as SpireAdvisor asks and
/// resolves them (from <see cref="AdvisorHook"/>), run saves and loads (from <see cref="SaveSync"/>). Only
/// single-player runs are tracked.
/// </summary>
internal static class AccuracyTracker
{
    /// <summary>Decision kinds that are scored (combat is never scored, nor anything shown during combat).</summary>
    private static readonly HashSet<string> ScoredKinds = new()
    {
        "Map", "CardReward", "Event", "Rest", "CardSelect", "Bundle", "Crystal", "Shop",
    };

    /// <summary>Test switch: also score SpireAdvisor's own auto-play moves and log every step.</summary>
    public static readonly bool Debug = Environment.GetEnvironmentVariable("ADVISOR_ACCURACY_DEBUG") == "1";

    // The game calls in from its save code as well as from the frame; nothing here is slow, so one lock will do.
    private static readonly object Gate = new();

    private static RunLedger? _ledger;

    /// <summary>
    /// The ledger of the run that was last played, kept so that the same run coming back (Continue, a floor
    /// restart) does not depend on its file having been written.
    /// </summary>
    private static RunLedger? _parked;

    /// <summary>The run in progress, or null when there is none to track.</summary>
    public static RunLedger? Ledger => _ledger;

    /// <summary>The tally of the run in progress (also read by the test harness).</summary>
    public static RunTally? Current => _ledger?.Tally;

    /// <summary>Every frame: notice the run starting, ending or changing, and keep the panel current.</summary>
    public static void Tick()
    {
        lock (Gate)
        {
            FollowRun();
        }

        AccuracyPanel.Sync(_ledger);
    }

    /// <summary>SpireAdvisor shows a new decision.</summary>
    public static void OnAsked(Asked asked)
    {
        lock (Gate)
        {
            FollowRun();
            if (LedgerFor(asked) is not { } ledger)
            {
                return;
            }

            ledger.OnAsked(asked);
            Store(ledger);
        }
    }

    /// <summary>
    /// SpireAdvisor worked out which action the player took on <paramref name="asked"/> (<paramref name="action"/>
    /// is -1 when it could not tell). <paramref name="notPlayers"/>: auto-play or assist made the move.
    /// </summary>
    public static void Record(Asked asked, int action, JsonObject? reply, bool notPlayers)
    {
        lock (Gate)
        {
            if (LedgerFor(asked) is not { } ledger)
            {
                return;
            }

            // A card select step that only confirms or cancels the cards already picked is not a choice of its own.
            if (asked.InCombat || !ScoredKinds.Contains(asked.Kind) || (asked.Kind == "CardSelect" && !asked.PicksCard))
            {
                return;
            }

            Policy? policy = Policy.From(reply, asked.Rows, asked.SameAs);
            bool scored = (!notPlayers || Debug) && policy is { CanScore: true } && action >= 0 && action < asked.Rows;
            if (Debug)
            {
                string why = scored ? "scored"
                    : action < 0 ? "not scored: SpireAdvisor could not tell what was chosen"
                    : policy == null ? "not scored: no usable reply from SpireAdvisor"
                    : !policy.CanScore ? "not scored: only one option allowed"
                    : "not scored: not the player's move";
                Trace($"step {asked.Step} {asked.Kind} action={action} best={policy?.BestRow} score={(policy != null && action >= 0 ? policy.Score(action) : -1):0.000} allowed={policy?.Unbanned} ({why})");
            }

            ledger.Record(asked, action, scored ? policy : null);
            Store(ledger);
        }
    }

    /// <summary>The game is writing a run save: everything chosen so far went through.</summary>
    public static void Commit(string? saveKey, long saveTime)
    {
        lock (Gate)
        {
            FollowRun();

            // While a run is being loaded its save is written back once (the reload count); no run is active
            // then, and RevertToSave has already dealt with that save.
            if (_ledger is not { } ledger || saveKey != ledger.Key)
            {
                return;
            }

            ledger.Commit(saveTime, RunIdentity.ActiveRun()?.CurrentRoom);

            // The choice that led to this save is usually still unresolved: SpireAdvisor works out what was
            // chosen only when the next decision shows up, after the save.
            AdvisorHook.MarkPendingSaved(ledger.Key, saveTime);
            Trace($"committed with save {saveTime}");
            Store(ledger);
        }
    }

    /// <summary>A run is about to be loaded from a save: go back to the tally remembered with that save.</summary>
    public static void RevertToSave(string? saveKey, long saveTime)
    {
        lock (Gate)
        {
            if (saveKey == null)
            {
                return;
            }

            RunLedger ledger = _ledger?.Key == saveKey ? _ledger : Open(saveKey);
            if (ledger.RevertTo(saveTime))
            {
                Trace($"reverted to the tally of save {saveTime}");
            }
            else
            {
                // The mod did not see this save being written (it was installed mid-run, or the save came from
                // another machine). The tally as it stands is the best guess for it; remembering it with this
                // save makes a later reload of the same save come back here instead of counting moves twice.
                MainFile.Logger.Info($"No accuracy was saved with this run save ({saveTime}, last known {ledger.Tally.Committed?.SaveTime.ToString() ?? "none"}); keeping the latest tally for it.");
                ledger.Tally.Commit(saveTime);
            }

            Store(ledger, force: true);

            // The run is not in progress yet; FollowRun picks the ledger up when it is.
            _ledger = null;
            _parked = ledger;
        }
    }

    /// <summary>Makes <see cref="_ledger"/> the ledger of the run in progress, or null when there is none.</summary>
    private static void FollowRun()
    {
        string? key = RunIdentity.ActiveKey();
        if (key == _ledger?.Key)
        {
            return;
        }

        if (_ledger is { } gone)
        {
            // The run ended or was left. Whatever was still waiting dies with it: leaving for the menu throws
            // away everything since the last save, and the tally goes back with it when the save is loaded.
            gone.DropUnconfirmed();
            Store(gone);
            _parked = gone;
            _ledger = null;
        }

        if (key != null)
        {
            _ledger = Open(key);
            Trace($"run {key}: {_ledger.Tally.WithShops(null).Count} move(s) so far");
        }
    }

    private static RunLedger Open(string key)
    {
        if (_parked is { } parked && parked.Key == key)
        {
            _parked = null;
            return parked;
        }

        return new RunLedger(TallyStore.Load(key), Debug ? Trace : null);
    }

    /// <summary>The ledger a decision belongs to: null if its run is not the one in progress any more.</summary>
    private static RunLedger? LedgerFor(Asked asked) =>
        _ledger is { } ledger && asked.RunKey == ledger.Key ? ledger : null;

    private static void Store(RunLedger ledger, bool force = false)
    {
        // On a failed write the ledger stays marked, so the next change tries again.
        if ((ledger.NeedsStoring || force) && TallyStore.Save(ledger.Tally))
        {
            ledger.MarkStored();
        }
    }

    private static void Trace(string message)
    {
        if (Debug)
        {
            MainFile.Logger.Info("[debug] " + message);
        }
    }
}
