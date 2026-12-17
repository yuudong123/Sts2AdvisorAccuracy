using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Runs;

namespace AdvisorAccuracyCode;

/// <summary>
/// Follows the run being played and feeds one <see cref="RunLedger"/> per advisor mod: decisions as the advisor
/// asks and resolves them (from <see cref="AdvisorHook"/> for SpireAdvisor, <see cref="AiowHook"/> for AIow), run
/// saves and loads (from <see cref="SaveSync"/>). Only single-player runs are tracked. With both advisors
/// installed each keeps its own tally of the same run; the panel shows one of them.
/// </summary>
internal static class AccuracyTracker
{
    public const string SpireAdvisor = "SpireAdvisor";
    public const string Aiow = "AIow";

    /// <summary>Decision kinds that are scored (combat is never scored, nor anything shown during combat).</summary>
    private static readonly HashSet<string> ScoredKinds = new()
    {
        "Map", "CardReward", "Event", "Rest", "CardSelect", "Bundle", "Crystal", "Shop",
    };

    /// <summary>Test switch: also score the advisors' own auto-play moves and log every step.</summary>
    public static readonly bool Debug = Environment.GetEnvironmentVariable("ADVISOR_ACCURACY_DEBUG") == "1";

    /// <summary>One advisor's view of the run in progress.</summary>
    private sealed class Source(string name)
    {
        public string Name { get; } = name;

        public bool Hooked;

        public RunLedger? Ledger;

        /// <summary>
        /// The ledger of the run that was last played, kept so that the same run coming back (Continue, a floor
        /// restart) does not depend on its file having been written.
        /// </summary>
        public RunLedger? Parked;
    }

    // The game calls in from its save code as well as from the frame; nothing here is slow, so one lock will do.
    private static readonly object Gate = new();

    private static readonly Source[] Sources = { new(SpireAdvisor), new(Aiow) };

    /// <summary>The advisor whose tally the panel shows when both are installed (set by clicking the panel title).</summary>
    private static string? _preferred;

    /// <summary>Whether any advisor mod is hooked.</summary>
    public static bool AnyHooked => Sources.Any(s => s.Hooked);

    /// <summary>Whether more than one advisor mod is hooked (the panel then offers to switch).</summary>
    public static bool SeveralHooked => Sources.Count(s => s.Hooked) > 1;

    /// <summary>The advisor whose tally is shown.</summary>
    public static string? ShownSource => Shown()?.Name;

    /// <summary>The run in progress as the shown advisor tallies it, or null when there is none to track.</summary>
    public static RunLedger? Ledger => Shown()?.Ledger;

    /// <summary>The tally of the run in progress (also read by the test harness).</summary>
    public static RunTally? Current => Ledger?.Tally;

    /// <summary>An advisor mod was hooked: it gets its own tally from now on.</summary>
    public static void SetHooked(string source)
    {
        lock (Gate)
        {
            if (Find(source) is { } s)
            {
                s.Hooked = true;
            }
        }
    }

    /// <summary>The panel says which advisor to show (null: the default).</summary>
    public static void Prefer(string? source)
    {
        lock (Gate)
        {
            _preferred = source;
        }
    }

    /// <summary>Shows the next hooked advisor's tally; returns its name.</summary>
    public static string? ShowNext()
    {
        lock (Gate)
        {
            Source[] hooked = Sources.Where(s => s.Hooked).ToArray();
            if (hooked.Length == 0)
            {
                return null;
            }

            int at = Array.FindIndex(hooked, s => s.Name == Shown()?.Name);
            _preferred = hooked[(at + 1) % hooked.Length].Name;
            return _preferred;
        }
    }

    /// <summary>Every frame: notice the run starting, ending or changing, and keep the panel current.</summary>
    public static void Tick()
    {
        lock (Gate)
        {
            bool ended = RunManager.Instance is { HasRunEnded: true };
            foreach (Source s in Sources)
            {
                if (!s.Hooked)
                {
                    continue;
                }

                FollowRun(s);
                if (ended && s.Ledger is { WaitingCount: > 0 } ledger)
                {
                    // Victory or death: the last choices went through, there is no next decision to confirm them.
                    ledger.ConfirmAll();
                    Store(ledger);
                }
            }
        }

        AccuracyPanel.Sync();
    }

    /// <summary>The advisor shows a new decision.</summary>
    public static void OnAsked(string source, Asked asked)
    {
        lock (Gate)
        {
            if (Find(source) is not { } s)
            {
                return;
            }

            FollowRun(s);
            if (LedgerFor(s, asked) is not { } ledger)
            {
                return;
            }

            ledger.OnAsked(asked);
            Store(ledger);
        }
    }

    /// <summary>SpireAdvisor's reply for a resolved decision; see the other overload.</summary>
    public static void Record(Asked asked, int action, JsonObject? reply, bool notPlayers) =>
        Record(SpireAdvisor, asked, action, Policy.From(reply, asked.Rows, asked.SameAs), notPlayers);

    /// <summary>
    /// The advisor worked out which action the player took on <paramref name="asked"/> (<paramref name="action"/>
    /// is -1 when it could not tell). <paramref name="policy"/> is the advisor's answer, null when it had none
    /// usable. <paramref name="notPlayers"/>: the advisor's auto-play or assist made the move.
    /// </summary>
    public static void Record(string source, Asked asked, int action, Policy? policy, bool notPlayers)
    {
        lock (Gate)
        {
            if (Find(source) is not { } s || LedgerFor(s, asked) is not { } ledger)
            {
                return;
            }

            // A card select step that only confirms or cancels the cards already picked is not a choice of its own.
            if (asked.InCombat || !ScoredKinds.Contains(asked.Kind) || (asked.Kind == "CardSelect" && !asked.PicksCard))
            {
                return;
            }

            bool known = action >= 0 && action < asked.Rows;
            string? kind = policy != null && known ? RunLedger.KindOfChoice(asked, action, policy) : null;
            bool scored = (!notPlayers || Debug) && kind != null;
            if (Debug)
            {
                string why = scored ? $"scored as {kind}"
                    : !known ? "not scored: could not tell what was chosen"
                    : policy == null ? "not scored: no usable answer from the advisor"
                    : kind == null ? "not scored: no real choice (one option, potions aside)"
                    : "not scored: not the player's move";
                Trace(s, $"step {asked.Step} {asked.Kind} action={action} best={policy?.BestRow} score={(policy != null && known ? policy.Score(action) : -1):0.000} allowed={policy?.Unbanned} ({why})");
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
            foreach (Source s in Sources)
            {
                if (!s.Hooked)
                {
                    continue;
                }

                FollowRun(s);

                // While a run is being loaded its save is written back once (the reload count); no run is active
                // then, and RevertToSave has already dealt with that save.
                if (saveKey == null || s.Ledger is not { } ledger || FileKey(s, saveKey) != ledger.Key)
                {
                    continue;
                }

                // The choice that led to this save is usually still unresolved: the advisor works out what was
                // chosen only when the next decision shows up, after the save.
                Asked? open = s.Name == SpireAdvisor ? AdvisorHook.OpenDecisionActedOn(saveKey) : AiowHook.OpenDecisionActedOn(saveKey);
                ledger.Commit(saveTime, RunIdentity.ActiveRun()?.CurrentRoom, open);
                Trace(s, $"committed with save {saveTime}");
                Store(ledger);
            }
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

            foreach (Source s in Sources)
            {
                if (!s.Hooked)
                {
                    continue;
                }

                string key = FileKey(s, saveKey);
                RunLedger ledger = s.Ledger?.Key == key ? s.Ledger : Open(s, key);
                if (ledger.RevertTo(saveTime))
                {
                    Trace(s, $"reverted to the tally of save {saveTime}");
                }
                else
                {
                    // The mod did not see this save being written (it was installed mid-run, or the save came
                    // from another machine). The tally as it stands is the best guess for it; remembering it with
                    // this save makes a later reload of the same save come back here instead of counting twice.
                    MainFile.Logger.Info($"No {s.Name} accuracy was saved with this run save ({saveTime}, last known {ledger.Tally.Committed?.SaveTime.ToString() ?? "none"}); keeping the latest tally for it.");
                    ledger.Tally.Commit(saveTime);
                }

                Store(ledger, force: true);

                // The run is not in progress yet; FollowRun picks the ledger up when it is.
                s.Ledger = null;
                s.Parked = ledger;
            }
        }
    }

    private static Source? Find(string source) => Array.Find(Sources, s => s.Name == source);

    /// <summary>The preferred advisor if it is hooked, else the first hooked one.</summary>
    private static Source? Shown() =>
        Array.Find(Sources, s => s.Hooked && s.Name == _preferred) ?? Array.Find(Sources, s => s.Hooked);

    /// <summary>
    /// The tally file of a run for an advisor. SpireAdvisor's keeps the plain run key, as before AIow was
    /// supported, so existing tallies stay valid.
    /// </summary>
    private static string FileKey(Source s, string runKey) => s.Name == SpireAdvisor ? runKey : runKey + "_" + s.Name;

    /// <summary>Makes the advisor's ledger the one of the run in progress, or null when there is none.</summary>
    private static void FollowRun(Source s)
    {
        string? runKey = RunIdentity.ActiveKey();
        string? key = runKey == null ? null : FileKey(s, runKey);
        if (key == s.Ledger?.Key)
        {
            return;
        }

        if (s.Ledger is { } gone)
        {
            // The run ended or was left. Whatever was still waiting dies with it: leaving for the menu throws
            // away everything since the last save, and the tally goes back with it when the save is loaded.
            gone.DropUnconfirmed();
            Store(gone);
            s.Parked = gone;
            s.Ledger = null;
        }

        if (key != null)
        {
            s.Ledger = Open(s, key);
            Trace(s, $"run {key}: {s.Ledger.Tally.WithShops(null).Count} move(s) so far");
        }
    }

    private static RunLedger Open(Source s, string key)
    {
        if (s.Parked is { } parked && parked.Key == key)
        {
            s.Parked = null;
            return parked;
        }

        return new RunLedger(TallyStore.Load(key), Debug ? message => Trace(s, message) : null);
    }

    /// <summary>The ledger a decision belongs to: null if its run is not the one in progress any more.</summary>
    private static RunLedger? LedgerFor(Source s, Asked asked) =>
        s.Ledger is { } ledger && asked.RunKey != null && FileKey(s, asked.RunKey) == ledger.Key ? ledger : null;

    private static void Store(RunLedger ledger, bool force = false)
    {
        // On a failed write the ledger stays marked, so the next change tries again.
        if ((ledger.NeedsStoring || force) && TallyStore.Save(ledger.Tally))
        {
            ledger.MarkStored();
        }
    }

    private static void Trace(Source s, string message)
    {
        if (Debug)
        {
            MainFile.Logger.Info($"[debug] {(s.Name == SpireAdvisor ? "" : s.Name + " ")}{message}");
        }
    }
}
