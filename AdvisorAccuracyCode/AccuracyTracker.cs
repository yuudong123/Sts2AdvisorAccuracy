using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using FileAccess = System.IO.File;

namespace AdvisorAccuracyCode;

/// <summary>
/// Scores the player's choices outside combat against SpireAdvisor's policy.
/// <para>A move scores the advisor's probability for the chosen option divided by the best option's (identical
/// options pooled), so the best option scores 100% and a near tie nearly 100%.</para>
/// <para>A shop visit counts as one move: the mean of its steps. A step is scored by the best of what was taken
/// there and what was on sale there and bought later in the same visit, so buying the advisor's two items in
/// the other order costs nothing unless the order changed what could be bought. Items are compared as objects,
/// so a Courier restock (a new item in an old slot) never counts as "on sale earlier".</para>
/// </summary>
internal static class AccuracyTracker
{
    /// <summary>Decision kinds that are scored (combat is never scored, nor anything shown during combat).</summary>
    private static readonly HashSet<string> ScoredKinds = new()
    {
        "Map", "CardReward", "Event", "Rest", "CardSelect", "Bundle", "Crystal", "Shop",
    };

    public const string ShopCardSelect = "ShopCardSelect";

    private static readonly string RunsDir = Path.Combine(OS.GetUserDataDir(), "mod_configs", MainFile.ModId, "runs");
    private const int KeptRuns = 100;

    /// <summary>Test switch: also score SpireAdvisor's own auto-play moves and log every scored move.</summary>
    private static readonly bool Debug = System.Environment.GetEnvironmentVariable("ADVISOR_ACCURACY_DEBUG") == "1";

    /// <summary>Run start time (Unix seconds); with the seed it tells a continued run from a new one.</summary>
    private static readonly System.Reflection.FieldInfo? StartTimeField = AccessTools.Field(typeof(RunManager), "_startTime");

    private static RunTally? _tally;
    private static ShopVisit? _visit;
    private static readonly List<Tentative> _tentative = new();

    public static RunTally? Current => _tally;

    public static ShopVisit? OpenVisit => _visit;

    public static string? RunKeyOf(RunState? run)
    {
        if (run == null)
        {
            return null;
        }

        object? start = StartTimeField?.GetValue(RunManager.Instance);
        return $"{run.Rng.StringSeed}_{start}";
    }

    /// <summary>Every frame (from SpireAdvisor's frame hook): follow run changes and keep the top bar current.</summary>
    public static void Tick()
    {
        RunState? run = RunManager.Instance.DebugOnlyGetState();
        string? key = RunKeyOf(run);
        if (key != _tally?.Key)
        {
            // Unconfirmed choices die with the run they were made in (Continue goes back to the save anyway).
            _tentative.Clear();
            CloseVisit();
            _tally = key == null ? null : Load(key);
        }

        // While a run is being loaded the state exists before the net service does, and the property reads it.
        RunManager manager = RunManager.Instance;
        AccuracyPanel.Sync(run != null && manager.NetService != null && manager.IsSingleplayerOrFakeMultiplayer);
    }

    public static void Record(Asked asked, int action, JsonObject? reply, bool notPlayers)
    {
        if (asked.RunKey == null)
        {
            return;
        }

        if (asked.RunKey != _tally?.Key)
        {
            CloseVisit();
            _tally = Load(asked.RunKey);
        }

        // A card select step that only confirms or cancels the cards already picked is not a choice of its own.
        if (asked.InCombat || !ScoredKinds.Contains(asked.Kind) || (asked.Kind == "CardSelect" && !asked.PicksCard))
        {
            return;
        }

        Policy? policy = Policy.From(reply, asked.Items.Length, asked.SameAs);
        bool valid = (!notPlayers || Debug) && policy != null && action >= 0 && action < asked.Items.Length && policy.Unbanned > 1;

        if (Debug)
        {
            MainFile.Logger.Info($"[debug] step {asked.Step} {asked.Kind} action={action} top={policy?.Top} score={(policy != null && action >= 0 ? policy.Score(action) : -1):0.000} unbanned={policy?.Unbanned} valid={valid} shopRoom={asked.InMerchantRoom} (pending)");
        }

        // Not counted yet: the choice may still be cancelled (see OnAsked).
        _tentative.Add(new Tentative(asked, action, valid ? policy : null));
    }

    /// <summary>
    /// A new decision is on screen. If it is one of the decisions still waiting to be confirmed, shown again
    /// unchanged, the player cancelled back to it: that choice and everything chosen after it are dropped.
    /// Otherwise, unless it is a card select (picking cards is part of the choice that opened it), the waiting
    /// choices went through and are counted.
    /// </summary>
    public static void OnAsked(Asked asked)
    {
        if (asked.RunKey == null || asked.RunKey != _tally?.Key)
        {
            _tentative.Clear();
            return;
        }

        int reopened = _tentative.FindIndex(t => t.KeptReward && t.Asked.SameCardOffer(asked));
        if (reopened >= 0)
        {
            // The card reward skipped earlier is opened again: the skip was not the final answer.
            if (Debug)
            {
                MainFile.Logger.Info($"[debug] step {asked.Step} skipped card reward reopened: skip dropped");
            }

            _tentative.RemoveAt(reopened);
        }

        int again = _tentative.FindLastIndex(t => !t.KeptReward && t.Asked.SameDecision(asked));
        if (again >= 0)
        {
            if (Debug)
            {
                MainFile.Logger.Info($"[debug] step {asked.Step} {asked.Kind} shown again: dropped {_tentative.Count - again} cancelled choice(s)");
            }

            _tentative.RemoveRange(again, _tentative.Count - again);
            return;
        }

        bool roomChanged = _tentative.Count > 0 && !ReferenceEquals(_tentative[0].Asked.Room, asked.Room);
        if (roomChanged || asked.Kind != "CardSelect")
        {
            // A skipped card reward can still be reopened while the reward screen is up.
            ConfirmTentative(keepSkippedRewards: !roomChanged && asked.Kind is "Reward" or "CardReward");
        }

        bool shopRelated = asked.Kind == "Shop" || (asked.Kind == "CardSelect" && asked.InMerchantRoom);
        if (_visit != null && (!shopRelated || !ReferenceEquals(_visit.Room, asked.Room)))
        {
            CloseVisit();
        }
    }

    /// <summary>Counts the choices that went through, in the order they were made.</summary>
    private static void ConfirmTentative(bool keepSkippedRewards = false)
    {
        if (_tentative.Count == 0 || _tally == null)
        {
            _tentative.Clear();
            return;
        }

        bool changed = false;
        List<Tentative> kept = new();
        foreach (Tentative t in _tentative)
        {
            Asked asked = t.Asked;
            if (keepSkippedRewards && t.KeptReward)
            {
                kept.Add(t);
                continue;
            }

            if (_visit != null && !ReferenceEquals(_visit.Room, asked.Room))
            {
                CloseVisit();
            }

            if (asked.Kind == "Shop")
            {
                _visit ??= new ShopVisit(asked.Room);
                _visit.Steps.Add(new ShopStep(
                    t.Policy,
                    asked.Items,
                    t.Action,
                    t.Action >= 0 && t.Action < asked.Items.Length ? asked.Items[t.Action] : null));
                continue;
            }

            if (t.Policy == null)
            {
                continue;
            }

            string kind = asked.Kind == "CardSelect" && asked.InMerchantRoom ? ShopCardSelect : asked.Kind;
            _tally.Add(kind, t.Policy.Score(t.Action));
            changed = true;
            if (Debug)
            {
                MainFile.Logger.Info($"[debug] step {asked.Step} {kind} confirmed score={t.Policy.Score(t.Action):0.000}");
            }
        }

        _tentative.Clear();
        _tentative.AddRange(kept);
        if (changed)
        {
            Save(_tally);
        }
    }

    /// <summary>The game just built a run save: remember the tally as of that save.</summary>
    public static void Commit(long saveTime)
    {
        RunState? run = RunManager.Instance.DebugOnlyGetState();
        string? key = RunKeyOf(run);
        if (key == null)
        {
            return;
        }

        if (key != _tally?.Key)
        {
            CloseVisit();
            _tally = Load(key);
        }

        // The save holds the outcome of every choice made so far, so they all went through.
        ConfirmTentative();

        // A save made after leaving a shop (entering the next room) must include that visit.
        if (_visit != null && !ReferenceEquals(_visit.Room, run!.CurrentRoom))
        {
            CloseVisit();
        }

        _tally!.Commit(saveTime);
        if (Debug)
        {
            MainFile.Logger.Info($"[debug] committed with save {saveTime}");
        }
        Save(_tally);
    }

    /// <summary>A run is being loaded from a save: go back to the tally committed with it.</summary>
    public static void RevertToSave(string key, long saveTime)
    {
        _visit = null;
        _tentative.Clear();
        RunTally tally = Load(key);
        if (tally.Committed is { } committed && committed.SaveTime == saveTime)
        {
            tally.Revert();
            Save(tally);
            if (Debug)
            {
                MainFile.Logger.Info($"[debug] reverted to the tally of save {saveTime}");
            }
        }
        else
        {
            MainFile.Logger.Info($"No accuracy saved with this run save ({saveTime}, last committed {tally.Committed?.SaveTime.ToString() ?? "none"}); keeping the latest tally.");
        }

        _tally = tally;
    }

    private static void CloseVisit()
    {
        ShopVisit? visit = _visit;
        _visit = null;
        if (visit == null || _tally == null)
        {
            return;
        }

        double? score = visit.Score();
        if (Debug)
        {
            MainFile.Logger.Info($"[debug] shop visit closed: {visit.Steps.Count} steps, score={score}");
        }

        if (score.HasValue)
        {
            _tally.Shops.Add(score.Value);
            Save(_tally);
        }
    }

    private static RunTally Load(string key)
    {
        RunTally tally = new(key);
        try
        {
            string path = PathOf(key);
            if (FileAccess.Exists(path) && JsonNode.Parse(FileAccess.ReadAllText(path)) is JsonObject root)
            {
                ReadInto(root, tally.Kinds, tally.Shops);
                if (root["committed"] is JsonObject c && (long?)c["save_time"] is long saveTime)
                {
                    TallyState committed = new(saveTime);
                    ReadInto(c, committed.Kinds, committed.Shops);
                    tally.Committed = committed;
                }
            }
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"Could not read the saved accuracy of this run, starting it over: {e.Message}");
        }

        return tally;
    }

    private static void ReadInto(JsonObject root, Dictionary<string, Bucket> kinds, List<double> shops)
    {
        if (root["kinds"] is JsonObject k)
        {
            foreach ((string kind, JsonNode? node) in k)
            {
                if (node is JsonObject b)
                {
                    kinds[kind] = new Bucket((double?)b["sum"] ?? 0, (int?)b["n"] ?? 0);
                }
            }
        }

        if (root["shops"] is JsonArray s)
        {
            foreach (JsonNode? v in s)
            {
                if (v != null)
                {
                    shops.Add((double)v);
                }
            }
        }
    }

    private static void Write(JsonObject root, Dictionary<string, Bucket> kinds, List<double> shops)
    {
        JsonObject k = new();
        foreach ((string kind, Bucket b) in kinds)
        {
            k[kind] = new JsonObject { ["sum"] = b.Sum, ["n"] = b.Count };
        }

        JsonArray s = new();
        foreach (double v in shops)
        {
            s.Add(v);
        }

        root["kinds"] = k;
        root["shops"] = s;
    }

    private static void Save(RunTally tally)
    {
        try
        {
            JsonObject root = new() { ["version"] = 1 };
            Write(root, tally.Kinds, tally.Shops);
            if (tally.Committed is { } committed)
            {
                JsonObject c = new() { ["save_time"] = committed.SaveTime };
                Write(c, committed.Kinds, committed.Shops);
                root["committed"] = c;
            }

            Directory.CreateDirectory(RunsDir);
            string path = PathOf(tally.Key);
            bool isNew = !FileAccess.Exists(path);
            FileAccess.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            if (isNew)
            {
                Prune();
            }
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"Could not save accuracy: {e.Message}");
        }
    }

    private static void Prune()
    {
        FileInfo[] files = new DirectoryInfo(RunsDir).GetFiles("*.json");
        foreach (FileInfo old in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeptRuns))
        {
            old.Delete();
        }
    }

    private static string PathOf(string key)
    {
        char[] bad = Path.GetInvalidFileNameChars();
        string name = new(key.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        return Path.Combine(RunsDir, name + ".json");
    }
}

/// <summary>The advisor's probabilities for one decision, by action row.</summary>
internal sealed class Policy
{
    private readonly double[] _prob;
    private readonly bool[] _banned;
    private readonly double[] _optionProb;
    private readonly double _best;

    public int Top { get; }

    public int Unbanned { get; }

    private Policy(double[] prob, bool[] banned, int top, string?[]? sameAs)
    {
        _prob = prob;
        _banned = banned;
        Top = top;
        Unbanned = banned.Count(b => !b);

        // Identical options (two copies of one card in a shop) are one choice: the model may split its
        // probability between them, so each row stands for the copies' total.
        _optionProb = new double[prob.Length];
        for (int i = 0; i < prob.Length; i++)
        {
            if (banned[i])
            {
                continue;
            }

            string? key = sameAs != null && i < sameAs.Length ? sameAs[i] : null;
            for (int j = 0; j < prob.Length; j++)
            {
                if (!banned[j] && (j == i || (key != null && j < sameAs!.Length && sameAs[j] == key)))
                {
                    _optionProb[i] += prob[j];
                }
            }
        }

        _best = _optionProb.DefaultIfEmpty(0).Max();
    }

    /// <summary>
    /// The move's score: the probability of the chosen option relative to the best option, so the best option
    /// scores 100% and a near tie (49.9% against 50.1%) scores nearly 100%. Banned rows score 0.
    /// </summary>
    public double Score(int row)
    {
        if (row < 0 || row >= _prob.Length || _banned[row])
        {
            return 0.0;
        }

        if (_best <= 0)
        {
            return row == Top ? 1.0 : 0.0;
        }

        return Math.Min(1.0, _optionProb[row] / _best);
    }

    public static Policy? From(JsonObject? reply, int rows, string?[]? sameAs = null)
    {
        if (reply == null || reply["ok"]?.GetValue<bool>() != true || reply["actions"] is not JsonArray actions || actions.Count == 0)
        {
            return null;
        }

        double[] prob = new double[rows];
        bool[] banned = Enumerable.Repeat(true, rows).ToArray();
        int top = -1;
        foreach (JsonNode? node in actions)
        {
            if (node is not JsonObject a || a["row"] is null)
            {
                continue;
            }

            int row = (int)a["row"]!;
            if (row < 0 || row >= rows)
            {
                // The reply is for a different action list than the one SpireAdvisor resolved against.
                return null;
            }

            prob[row] = (double?)a["prob"] ?? 0;
            banned[row] = (bool?)a["banned"] ?? false;
            if (top < 0)
            {
                top = row; // SpireAdvisor sorts its actions best first.
            }
        }

        return top < 0 ? null : new Policy(prob, banned, top, sameAs);
    }
}

internal sealed record ShopStep(Policy? Policy, object?[] Items, int Chosen, object? ChosenItem);

internal sealed class ShopVisit
{
    public ShopVisit(AbstractRoom? room) => Room = room;

    public AbstractRoom? Room { get; }

    public List<ShopStep> Steps { get; } = new();

    /// <summary>Mean step score, or null if no step could be scored.</summary>
    public double? Score()
    {
        double sum = 0;
        int n = 0;
        for (int t = 0; t < Steps.Count; t++)
        {
            ShopStep step = Steps[t];
            if (step.Policy == null)
            {
                continue;
            }

            double best = step.Policy.Score(step.Chosen);
            for (int row = 0; row < step.Items.Length; row++)
            {
                object? item = step.Items[row];
                if (item != null && BoughtAfter(t, item))
                {
                    best = Math.Max(best, step.Policy.Score(row));
                }
            }

            sum += best;
            n++;
        }

        return n == 0 ? null : sum / n;
    }

    private bool BoughtAfter(int t, object item)
    {
        for (int s = t + 1; s < Steps.Count; s++)
        {
            if (ReferenceEquals(Steps[s].ChosenItem, item))
            {
                return true;
            }
        }

        return false;
    }
}

internal readonly record struct Bucket(double Sum, int Count);

/// <summary>A choice that is made but may still be cancelled.</summary>
internal sealed record Tentative(Asked Asked, int Action, Policy? Policy)
{
    /// <summary>A card reward skip: the reward stays on the reward screen and may be reopened.</summary>
    public bool KeptReward => Asked.Kind == "CardReward" && Action >= 0 && Action < Asked.KeepsReward.Length && Asked.KeepsReward[Action];
}

internal sealed class TallyState
{
    public TallyState(long saveTime) => SaveTime = saveTime;

    public long SaveTime { get; }

    public Dictionary<string, Bucket> Kinds { get; } = new();

    public List<double> Shops { get; } = new();
}

internal sealed class RunTally
{
    public RunTally(string key) => Key = key;

    public string Key { get; }

    public Dictionary<string, Bucket> Kinds { get; } = new();

    public List<double> Shops { get; } = new();

    /// <summary>The tally as of the last run save, with that save's time.</summary>
    public TallyState? Committed { get; set; }

    public void Commit(long saveTime)
    {
        TallyState c = new(saveTime);
        foreach ((string kind, Bucket b) in Kinds)
        {
            c.Kinds[kind] = b;
        }

        c.Shops.AddRange(Shops);
        Committed = c;
    }

    public void Revert()
    {
        Kinds.Clear();
        Shops.Clear();
        foreach ((string kind, Bucket b) in Committed!.Kinds)
        {
            Kinds[kind] = b;
        }

        Shops.AddRange(Committed.Shops);
    }

    public void Add(string kind, double score)
    {
        Kinds.TryGetValue(kind, out Bucket b);
        Kinds[kind] = new Bucket(b.Sum + score, b.Count + 1);
    }

    /// <summary>Mean over moves outside shops.</summary>
    public (double? Mean, int Count) WithoutShops()
    {
        double sum = 0;
        int n = 0;
        foreach ((string kind, Bucket b) in Kinds)
        {
            if (kind is "Shop" or AccuracyTracker.ShopCardSelect)
            {
                continue;
            }

            sum += b.Sum;
            n += b.Count;
        }

        return (n == 0 ? null : sum / n, n);
    }

    /// <summary>Mean over all moves; each shop visit (the open one too) is one move.</summary>
    public (double? Mean, int Count) WithShops(ShopVisit? open)
    {
        double sum = 0;
        int n = 0;
        foreach ((string kind, Bucket b) in Kinds)
        {
            sum += b.Sum;
            n += b.Count;
        }

        foreach (double s in Shops)
        {
            sum += s;
            n++;
        }

        if (open?.Score() is double now)
        {
            sum += now;
            n++;
        }

        return (n == 0 ? null : sum / n, n);
    }

    public (double? Mean, int Count) ShopsOnly(ShopVisit? open)
    {
        List<double> all = new(Shops);
        if (open?.Score() is double now)
        {
            all.Add(now);
        }

        return (all.Count == 0 ? null : all.Average(), all.Count);
    }
}
