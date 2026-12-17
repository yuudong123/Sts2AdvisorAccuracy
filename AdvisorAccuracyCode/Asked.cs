namespace AdvisorAccuracyCode;

/// <summary>One decision SpireAdvisor asked its model about, as it looked when it was shown.</summary>
internal sealed class Asked
{
    /// <summary>
    /// SpireAdvisor's number for the decision, for logs only: it starts from 1 again in every new or reloaded
    /// run, so it does not tell two decisions apart.
    /// </summary>
    public int Step;

    /// <summary>SpireAdvisor's decision kind (Map, Event, Shop, ...).</summary>
    public string Kind = "";

    /// <summary>Whether a combat was in progress when it was shown.</summary>
    public bool InCombat;

    /// <summary>The room it was shown in; rooms are compared by reference.</summary>
    public object? Room;

    public bool InShopRoom;

    /// <summary>The run it belongs to (see <see cref="RunIdentity"/>).</summary>
    public string? RunKey;

    /// <summary>Number of legal actions offered.</summary>
    public int Rows;

    /// <summary>Per action row: the shop item it buys, or null.</summary>
    public object?[] Items = Array.Empty<object?>();

    /// <summary>Whether any action selects a card (a card select that only offers confirm/cancel does not).</summary>
    public bool PicksCard;

    /// <summary>Set when SpireAdvisor's single-step assist played this decision for the player.</summary>
    public bool Assisted;

    /// <summary>
    /// Set when the game saved the run after the player acted on this decision but before SpireAdvisor worked out
    /// what was chosen: the time of that save, which already holds the choice's outcome.
    /// </summary>
    public long? SavedWith;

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

    /// <summary>
    /// Per action row: whether it uses or discards a potion. SpireAdvisor adds these to every map, event, rest,
    /// shop, reward and treasure decision while the player holds potions.
    /// </summary>
    public bool[] PotionRow = Array.Empty<bool>();

    /// <summary>
    /// For a card select: the prompt it is a step of (the same object for every step of one prompt), or null
    /// when that is not known.
    /// </summary>
    public object? Prompt;

    /// <summary>
    /// For a card select, per action row: the option it picks (SpireAdvisor's option number; identical cards
    /// share one), or -1 for rows that pick no card.
    /// </summary>
    public int[] Option = Array.Empty<int>();

    /// <summary>For a card select, per option: how many copies were already picked when it was shown.</summary>
    public int[] Picked = Array.Empty<int>();

    public bool IsShopStep => Kind == "Shop";

    /// <summary>A card select opened from a shop (choosing the card to remove).</summary>
    public bool IsShopCardSelect => Kind == "CardSelect" && InShopRoom;

    public bool IsPotionRow(int row) => row >= 0 && row < PotionRow.Length && PotionRow[row];

    /// <summary>The card option <paramref name="row"/> picks, or -1.</summary>
    public int OptionOf(int row) => row >= 0 && row < Option.Length ? Option[row] : -1;

    /// <summary>The row that picks card option <paramref name="option"/>, or -1 if it is not on offer.</summary>
    public int RowOfOption(int option) => option < 0 ? -1 : Array.IndexOf(Option, option);

    /// <summary>Whether taking <paramref name="action"/> leaves a card reward that can be reopened.</summary>
    public bool KeepsRewardOpen(int action) =>
        Kind == "CardReward" && action >= 0 && action < KeepsReward.Length && KeepsReward[action];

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

    /// <summary>Whether this is the same decision in the same state: same kind, room and signature.</summary>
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
