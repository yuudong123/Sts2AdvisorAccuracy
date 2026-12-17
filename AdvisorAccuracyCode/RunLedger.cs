namespace AdvisorAccuracyCode;

/// <summary>
/// One run's scoring: the tally, the shop visit in progress, and the choices that are made but not yet certain.
/// No game or file access here, so the rules can be tested on their own.
/// <para><b>A choice counts once it goes through.</b> Each scored choice waits until the next decision shows up.
/// If that decision is one already waiting, shown again unchanged, the player cancelled back to it: that choice
/// and everything chosen after it are dropped. A card select does not confirm the choice that opened it (picking
/// the card is part of it); any other decision, a room change or a run save does.</para>
/// <para><b>The tally follows the run save.</b> Each save remembers the tally as it was; loading that save goes
/// back to it. The choice that caused a save (travelling on the map, the last choice of Neow) is resolved by
/// SpireAdvisor only after the save, yet the save holds its outcome, so it is added to the remembered tally too.</para>
/// <para><b>A shop visit is one move:</b> the mean of its steps (see <see cref="ShopVisit"/>).</para>
/// <para><b>A card select that takes several cards</b> is scored pick by pick, each pick by the best of what
/// was taken then and what was on offer then and taken later, so the order of the picks does not matter.</para>
/// <para><b>When the run ends</b> (victory or death) the waiting choices count: nothing can be cancelled.</para>
/// </summary>
internal sealed class RunLedger
{
    public const string ShopCardSelectKind = "ShopCardSelect";

    /// <summary>Using or discarding a potion outside combat, or passing up a potion SpireAdvisor wanted used.</summary>
    public const string PotionKind = "Potion";

    private readonly List<Tentative> _waiting = new();
    private readonly Action<string>? _trace;

    public RunLedger(RunTally tally, Action<string>? trace = null)
    {
        Tally = tally;
        _trace = trace;
    }

    public string Key => Tally.Key;

    public RunTally Tally { get; }

    /// <summary>The shop visit in progress, if any. It joins the tally when the player leaves the shop.</summary>
    public ShopVisit? Visit { get; private set; }

    /// <summary>Goes up whenever what the panel shows may have changed.</summary>
    public int Version { get; private set; }

    /// <summary>Whether the tally changed since <see cref="MarkStored"/>.</summary>
    public bool NeedsStoring { get; private set; }

    /// <summary>Choices made but not yet confirmed.</summary>
    public int WaitingCount => _waiting.Count;

    public void MarkStored() => NeedsStoring = false;

    /// <summary>
    /// The kind a choice is counted under, or null when it was no real choice.
    /// <para>While the player holds potions, SpireAdvisor adds "use" and "discard" rows to most decisions, so
    /// even a forced step (one path on the map, an event's leave page) has several rows. Such a step is a real
    /// choice only if a potion row was taken, or SpireAdvisor's best option was one; it then counts as a potion
    /// move. Otherwise a real choice needs two allowed options that are not potion rows.</para>
    /// </summary>
    public static string? KindOfChoice(Asked asked, int action, Policy policy)
    {
        if (!policy.CanScore)
        {
            return null;
        }

        int real = 0;
        for (int row = 0; row < policy.Rows; row++)
        {
            if (policy.IsAllowed(row) && !asked.IsPotionRow(row))
            {
                real++;
            }
        }

        bool tookPotion = asked.IsPotionRow(action);
        if (real < 2 && !tookPotion && !asked.IsPotionRow(policy.BestRow))
        {
            return null;
        }

        if (asked.IsShopStep)
        {
            return asked.Kind; // potion rows in a shop are steps of the visit like any other
        }

        if (real < 2 || tookPotion)
        {
            return PotionKind;
        }

        return asked.IsShopCardSelect ? ShopCardSelectKind : asked.Kind;
    }

    /// <summary>A new decision is on screen: settle the waiting choices against it.</summary>
    public void OnAsked(Asked asked)
    {
        int reopened = _waiting.FindIndex(t => t.KeepsRewardOpen && t.Asked.SameCardOffer(asked));
        if (reopened >= 0)
        {
            // The card reward skipped earlier is open again: the skip was not the final answer.
            _trace?.Invoke($"step {asked.Step} skipped card reward reopened: skip dropped");
            _waiting.RemoveAt(reopened);
        }

        DropUnpickedCards(asked);

        int again = _waiting.FindLastIndex(t => !t.KeepsRewardOpen && t.Asked.SameDecision(asked));
        if (again >= 0)
        {
            _trace?.Invoke($"step {asked.Step} {asked.Kind} shown again: dropped {_waiting.Count - again} cancelled choice(s)");
            _waiting.RemoveRange(again, _waiting.Count - again);
            return;
        }

        bool roomChanged = _waiting.Count > 0 && !ReferenceEquals(_waiting[0].Asked.Room, asked.Room);
        if (roomChanged || asked.Kind != "CardSelect")
        {
            // A skipped card reward can still be reopened while the reward screen is up.
            bool rewardScreen = !roomChanged && asked.Kind is "Reward" or "CardReward";
            Confirm(rewardScreen ? t => t.KeepsRewardOpen : null);
        }

        if (Visit != null && (!(asked.IsShopStep || asked.IsShopCardSelect) || !ReferenceEquals(Visit.Room, asked.Room)))
        {
            CloseVisit();
        }
    }

    /// <summary>
    /// The player acted on <paramref name="asked"/>. <paramref name="policy"/> is null when the move cannot be
    /// scored; it still waits with the others, because a later cancel has to find it, and because a shop
    /// purchase counts for the steps before it even when it has no score of its own.
    /// </summary>
    public void Record(Asked asked, int action, Policy? policy)
    {
        _waiting.Add(new Tentative(asked, action, policy));
        if (asked.SavedWith is long saveTime && Tally.Committed?.SaveTime == saveTime)
        {
            // The game saved the run after this choice and before SpireAdvisor resolved it: the save holds its
            // outcome, so it cannot be cancelled any more and it belongs to the tally remembered with that save.
            Confirm(t => t.Asked.SavedWith != saveTime);
        }
    }

    /// <summary>
    /// The game saved the run: everything chosen so far went through, and the tally is remembered with the
    /// save's time. <paramref name="currentRoom"/> is the room the player is in now. <paramref name="open"/>
    /// is the decision the player has acted on but SpireAdvisor has not resolved yet, if any: the save holds
    /// its outcome too, so it will join this save's tally when it is resolved.
    /// </summary>
    public void Commit(long saveTime, object? currentRoom, Asked? open = null)
    {
        // Earlier picks of the card select that is still open are scored together with its last pick.
        object? prompt = open?.Prompt;
        Confirm(prompt == null ? null : t => ReferenceEquals(t.Asked.Prompt, prompt));
        foreach (Tentative t in _waiting)
        {
            t.Asked.SavedWith = saveTime;
        }

        if (Visit != null && !ReferenceEquals(Visit.Room, currentRoom))
        {
            CloseVisit();
        }

        Tally.Commit(saveTime);
        if (open != null)
        {
            open.SavedWith = saveTime;
        }

        NeedsStoring = true;
    }

    /// <summary>The run is over (victory or death): nothing can be cancelled any more.</summary>
    public void ConfirmAll() => Confirm();

    /// <summary>
    /// The run is being loaded from the save made at <paramref name="saveTime"/>: forget what was in progress
    /// and go back to the tally remembered with that save. False if no tally was remembered with it (the tally
    /// is then left as it is).
    /// </summary>
    public bool RevertTo(long saveTime)
    {
        DropUnconfirmed();
        if (Tally.Committed is not { } committed || committed.SaveTime != saveTime)
        {
            return false;
        }

        Tally.Revert();
        Version++;
        NeedsStoring = true;
        return true;
    }

    /// <summary>The run was left: forget the choices still waiting and the shop visit in progress.</summary>
    public void DropUnconfirmed()
    {
        if (_waiting.Count == 0 && Visit == null)
        {
            return;
        }

        _waiting.Clear();
        Visit = null;
        Version++;
    }

    /// <summary>
    /// A card select shows how many copies of each option are picked. If fewer are picked than the waiting
    /// choices of that prompt picked, the player has unpicked some: drop the latest pick of each such option.
    /// </summary>
    private void DropUnpickedCards(Asked asked)
    {
        if (asked.Prompt == null)
        {
            return;
        }

        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            Tentative t = _waiting[i];
            int option = ReferenceEquals(t.Asked.Prompt, asked.Prompt) ? t.Asked.OptionOf(t.Action) : -1;
            if (option < 0)
            {
                continue;
            }

            int picked = option < asked.Picked.Length ? asked.Picked[option] : 0;
            int waiting = 0;
            for (int j = 0; j <= i; j++)
            {
                if (ReferenceEquals(_waiting[j].Asked.Prompt, asked.Prompt) && _waiting[j].Asked.OptionOf(_waiting[j].Action) == option)
                {
                    waiting++;
                }
            }

            if (waiting > picked)
            {
                _trace?.Invoke($"step {asked.Step} card unpicked: step {t.Asked.Step} dropped");
                _waiting.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Counts the waiting choices in the order they were made, except those <paramref name="keep"/> holds back.
    /// </summary>
    private void Confirm(Func<Tentative, bool>? keep = null)
    {
        if (_waiting.Count == 0)
        {
            return;
        }

        List<Tentative>? kept = null;
        for (int i = 0; i < _waiting.Count; i++)
        {
            Tentative t = _waiting[i];
            if (keep != null && keep(t))
            {
                (kept ??= new List<Tentative>()).Add(t);
            }
            else
            {
                Count(t, i);
            }
        }

        _waiting.Clear();
        if (kept != null)
        {
            _waiting.AddRange(kept);
        }
    }

    /// <summary>Counts the waiting choice at <paramref name="index"/>.</summary>
    private void Count(Tentative t, int index)
    {
        Asked asked = t.Asked;
        if (Visit != null && !ReferenceEquals(Visit.Room, asked.Room))
        {
            CloseVisit();
        }

        if (asked.IsShopStep)
        {
            Visit ??= new ShopVisit(asked.Room);
            Visit.Steps.Add(new ShopStep(
                t.Policy,
                asked.Items,
                t.Action,
                t.Action >= 0 && t.Action < asked.Items.Length ? asked.Items[t.Action] : null));
            Version++;
            return;
        }

        if (t.Policy == null)
        {
            return;
        }

        string kind = KindOfChoice(asked, t.Action, t.Policy) ?? asked.Kind;
        double score = ScoreWithLaterPicks(t, index);
        Tally.Add(kind, score);
        bool saved = asked.SavedWith is long saveTime && Tally.Committed is { } committed && committed.SaveTime == saveTime;
        if (saved)
        {
            Tally.Committed!.Add(kind, score);
        }

        Version++;
        NeedsStoring = true;
        _trace?.Invoke($"step {asked.Step} {kind} confirmed{(saved ? $" with save {asked.SavedWith}" : "")} score={score:0.000}");
    }

    /// <summary>
    /// A pick in a card select that takes several cards is scored by the best of the card picked there and the
    /// cards that were on offer there and picked later in the same prompt: picking SpireAdvisor's two cards in
    /// the other order costs nothing.
    /// </summary>
    private double ScoreWithLaterPicks(Tentative t, int index)
    {
        double score = t.Policy!.Score(t.Action);
        if (t.Asked.Prompt == null)
        {
            return score;
        }

        for (int i = index + 1; i < _waiting.Count; i++)
        {
            Tentative later = _waiting[i];
            if (!ReferenceEquals(later.Asked.Prompt, t.Asked.Prompt))
            {
                continue;
            }

            int row = t.Asked.RowOfOption(later.Asked.OptionOf(later.Action));
            if (row >= 0)
            {
                score = Math.Max(score, t.Policy.Score(row));
            }
        }

        return score;
    }

    private void CloseVisit()
    {
        ShopVisit? visit = Visit;
        Visit = null;
        if (visit == null)
        {
            return;
        }

        Version++;
        double? score = visit.Score();
        _trace?.Invoke($"shop visit closed: {visit.Steps.Count} steps, score={score}");
        if (score.HasValue)
        {
            Tally.Shops.Add(score.Value);
            NeedsStoring = true;
        }
    }
}

/// <summary>A choice that is made but may still be cancelled.</summary>
internal sealed record Tentative(Asked Asked, int Action, Policy? Policy)
{
    /// <summary>A card reward skip: the reward stays on the reward screen and may be reopened.</summary>
    public bool KeepsRewardOpen => Asked.KeepsRewardOpen(Action);
}

/// <summary>One step of a shop visit: what was on sale, what was taken, and how the advisor rated the options.</summary>
internal sealed record ShopStep(Policy? Policy, object?[] Items, int Chosen, object? ChosenItem);

/// <summary>
/// A shop visit, scored as one move: the mean of its steps (each purchase, and leaving). A step is scored by
/// the best of what was taken there and what was on sale there and bought later in the same visit, so buying
/// the advisor's two items in the other order costs nothing unless the order changed what could be bought.
/// Items are compared as objects, so a Courier restock (a new item in an old slot) never counts as "on sale
/// earlier".
/// </summary>
internal sealed class ShopVisit
{
    public ShopVisit(object? room) => Room = room;

    public object? Room { get; }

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

/// <summary>A tally as it was when the run was saved at <see cref="SaveTime"/>.</summary>
internal sealed class TallyState
{
    public TallyState(long saveTime) => SaveTime = saveTime;

    public long SaveTime { get; }

    public Dictionary<string, Bucket> Kinds { get; } = new();

    public List<double> Shops { get; } = new();

    public void Add(string kind, double score)
    {
        Kinds.TryGetValue(kind, out Bucket b);
        Kinds[kind] = new Bucket(b.Sum + score, b.Count + 1);
    }
}

/// <summary>The scores of one run: a sum and count per decision kind, and one score per finished shop visit.</summary>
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
        if (Committed is not { } committed)
        {
            return;
        }

        Kinds.Clear();
        Shops.Clear();
        foreach ((string kind, Bucket b) in committed.Kinds)
        {
            Kinds[kind] = b;
        }

        Shops.AddRange(committed.Shops);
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
            if (kind is "Shop" or RunLedger.ShopCardSelectKind)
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
        foreach ((string _, Bucket b) in Kinds)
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
        double sum = 0;
        int n = 0;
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
}
