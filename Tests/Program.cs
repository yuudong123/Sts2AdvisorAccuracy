using System.Text.Json.Nodes;
using AdvisorAccuracyCode;

// Checks of the scoring rules (Policy, ShopVisit, RunLedger) and of the tally file format. No game needed.
int failed = 0;
void Check(string name, double? got, double? want)
{
    bool ok = got.HasValue == want.HasValue && (!got.HasValue || Math.Abs(got.Value - want!.Value) < 1e-9);
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: got {got}, want {want}");
    if (!ok) failed++;
}

void True(string name, bool got) => Check(name, got ? 1 : 0, 1);
void False(string name, bool got) => Check(name, got ? 1 : 0, 0);

JsonObject Reply(params (int row, double prob, bool banned)[] acts)
{
    JsonArray a = new();
    foreach (var (row, prob, banned) in acts) a.Add(new JsonObject { ["row"] = row, ["prob"] = prob, ["banned"] = banned });
    return new JsonObject { ["ok"] = true, ["actions"] = a };
}

// probs: row -> prob, listed best first like SpireAdvisor's reply
Policy P(params (int row, double prob, bool banned)[] acts) => Policy.From(Reply(acts), acts.Max(x => x.row) + 1)!;

object A = new(), B = new(), C = new(), R = new();

// ---- Policy: one move
Policy p = P((0, 0.6, false), (1, 0.3, false), (2, 0.1, false));
Check("top move", p.Score(0), 1.0);
Check("other move", p.Score(1), 0.3 / 0.6);
Check("near tie", P((0, 0.501, false), (1, 0.499, false)).Score(1), 0.499 / 0.501);
Check("banned move", P((0, 1.0, false), (1, 0, true)).Score(1), 0.0);
Check("row out of range", p.Score(7), 0.0);
Check("unknown action", p.Score(-1), 0.0);
False("one allowed option is not a choice", P((0, 1.0, false), (1, 0, true)).CanScore);
True("two allowed options are a choice", p.CanScore);
False("all probabilities zero cannot be scored", P((0, 0, false), (1, 0, false)).CanScore);
Check("best row", P((1, 0.7, false), (0, 0.3, false)).BestRow, 1);

// ---- Policy: replies that cannot be used
True("no reply", Policy.From(null, 3) == null);
True("error reply", Policy.From(new JsonObject { ["ok"] = false, ["error"] = "x" }, 2) == null);
True("reply without actions", Policy.From(new JsonObject { ["ok"] = true }, 2) == null);
True("reply for another action list (fewer rows)", Policy.From(Reply((0, 0.6, false), (1, 0.4, false)), 3) == null);
True("reply for another action list (row out of range)", Policy.From(Reply((0, 0.6, false), (5, 0.4, false)), 2) == null);
True("reply listing a row twice", Policy.From(Reply((0, 0.6, false), (0, 0.4, false)), 2) == null);
True("reply with a malformed action", Policy.From(new JsonObject { ["ok"] = true, ["actions"] = new JsonArray { "x", "y" } }, 2) == null);
True("reply with ok of the wrong type", Policy.From(new JsonObject { ["ok"] = "true", ["actions"] = new JsonArray() }, 0) == null);
Policy? odd = Policy.From(new JsonObject
{
    ["ok"] = true,
    ["actions"] = new JsonArray
    {
        new JsonObject { ["row"] = 0, ["prob"] = "high", ["banned"] = false },
        new JsonObject { ["row"] = 1, ["prob"] = 0.5 },
    },
}, 2);
Check("unreadable probability counts as zero, missing banned as allowed", odd?.Score(1), 1.0);
Policy? parsed = Policy.From((JsonObject)JsonNode.Parse("""{"ok":true,"actions":[{"row":1,"prob":0.75,"banned":false},{"row":0,"prob":0.25,"banned":false}]}""")!, 2);
Check("reply parsed from text", parsed?.Score(0), 0.25 / 0.75);

// ---- Policy: identical options (two copies of one potion) pool their probability
Policy pooled = Policy.From(Reply((2, 0.4, false), (0, 0.3, false), (1, 0.3, false)), 3, new[] { "potion:X", "potion:X", null })!;
Check("identical copy is the best option", pooled.Score(1), 1.0);
Check("listed top is behind the pooled copies", pooled.Score(2), 0.4 / 0.6);

// ---- Shop visits
// Advisor wants A then B; player buys B then A, then leaves (row 2 = Proceed)
ShopVisit swap = new(null);
swap.Steps.Add(new ShopStep(P((0, 0.6, false), (1, 0.3, false), (2, 0.1, false)), new[] { A, B, null }, 1, B));
swap.Steps.Add(new ShopStep(P((0, 0.9, false), (1, 0.1, false)), new[] { A, null }, 0, A));
swap.Steps.Add(new ShopStep(P((0, 0.95, false)), new object?[] { null }, 0, null));
Check("order swap is free", swap.Score(), 1.0);

// Player buys B (30%), A is then not affordable, leaves while advisor wanted C (leave 40%)
ShopVisit cost = new(null);
cost.Steps.Add(new ShopStep(P((0, 0.6, false), (1, 0.3, false), (2, 0.1, false)), new[] { A, B, null }, 1, B));
cost.Steps.Add(new ShopStep(P((0, 0.6, false), (1, 0.4, false)), new[] { C, null }, 1, null));
Check("order that changed purchases", cost.Score(), (0.3 / 0.6 + 0.4 / 0.6) / 2);

// Courier: buying B restocks its slot with R; R was not on sale at step 1, so it gives no credit there
ShopVisit courier = new(null);
courier.Steps.Add(new ShopStep(P((0, 0.7, false), (1, 0.2, false), (2, 0.1, false)), new[] { A, B, null }, 1, B));
courier.Steps.Add(new ShopStep(P((0, 0.8, false), (1, 0.1, false), (2, 0.1, false)), new[] { R, A, null }, 0, R));
courier.Steps.Add(new ShopStep(P((0, 0.5, false), (1, 0.5, false)), new[] { A, null }, 1, null));
Check("courier restock", courier.Score(), (0.2 / 0.7 + 1.0 + 1.0) / 3);

// Unscored step (auto-play) still counts as a purchase for earlier steps
ShopVisit mixed = new(null);
mixed.Steps.Add(new ShopStep(P((0, 0.6, false), (1, 0.4, false)), new[] { A, B }, 1, B));
mixed.Steps.Add(new ShopStep(null, new[] { A }, 0, A));
Check("unscored later purchase", mixed.Score(), 1.0);
Check("empty visit", new ShopVisit(null).Score(), null);

// ---- Decisions: the same one shown again, and a card reward reopened
object cardA = new(), cardB = new();
Asked Ask(params object?[] sig) => new() { Kind = "CardSelect", Signature = sig };
True("same decision again", Ask(99, 50, "SelectCard", "Card", cardA).SameDecision(Ask(99, 50, "SelectCard", "Card", cardA)));
False("other card object", Ask(99, 50, "SelectCard", "Card", cardA).SameDecision(Ask(99, 50, "SelectCard", "Card", cardB)));
False("gold changed", Ask(99, 50, "Proceed", "None", null).SameDecision(Ask(80, 50, "Proceed", "None", null)));
False("other kind", Ask(1).SameDecision(new Asked { Kind = "Rest", Signature = new object?[] { 1 } }));

Asked Offer(params object[] cards) => new() { Kind = "CardReward", OfferedCards = cards };
True("card reward reopened", Offer(cardA, cardB).SameCardOffer(Offer(cardA, cardB)));
False("other card reward", Offer(cardA, cardB).SameCardOffer(Offer(cardA, new object())));
True("skip keeps reward", new Tentative(new Asked { Kind = "CardReward", KeepsReward = new[] { false, true } }, 1, null).KeepsRewardOpen);
False("pick is final", new Tentative(new Asked { Kind = "CardReward", KeepsReward = new[] { false, true } }, 0, null).KeepsRewardOpen);

// ---- RunLedger: when a choice counts
object room1 = new(), room2 = new(), shop = new();
Policy half = P((0, 0.8, false), (1, 0.4, false)); // row 1 scores 0.5
int stepNo = 0;
Asked D(string kind, object? room, params object?[] sig) => new() { Step = ++stepNo, Kind = kind, Room = room, Rows = 2, Signature = sig };
int Moves(RunLedger l) => l.Tally.WithShops(l.Visit).Count;

{
    // A choice counts when the next decision shows up
    RunLedger l = new(new RunTally("run"));
    Asked ev = D("Event", room1, "a");
    l.OnAsked(ev);
    l.Record(ev, 1, half);
    Check("not counted while waiting", Moves(l), 0);
    Check("one choice waiting", l.WaitingCount, 1);
    l.OnAsked(D("Map", room1, "b"));
    Check("counted at the next decision", Moves(l), 1);
    Check("its score", l.Tally.WithShops(null).Mean, 0.5);
    True("change is to be stored", l.NeedsStoring);
}

{
    // Rest site: pick Smith, pick a card, back out twice -> nothing counts; then rest -> one move
    RunLedger l = new(new RunTally("run"));
    Asked rest = D("Rest", room1, 70, "rest", "smith");
    l.OnAsked(rest);
    l.Record(rest, 1, half);
    Asked select = D("CardSelect", room1, 70, cardA, cardB);
    l.OnAsked(select);
    Check("card select does not confirm the choice that opened it", Moves(l), 0);
    l.Record(select, 0, half);
    Asked restAgain = D("Rest", room1, 70, "rest", "smith");
    l.OnAsked(restAgain);
    Check("cancelled choices dropped", l.WaitingCount, 0);
    l.Record(restAgain, 0, half);
    l.OnAsked(D("Map", room1, "m"));
    Check("only the final choice counted", Moves(l), 1);
    Check("as the rest, not the smith", l.Tally.Kinds["Rest"].Sum, 1.0);
}

{
    // Card reward: skip, look at the reward screen, reopen, pick -> one move, the pick
    RunLedger l = new(new RunTally("run"));
    Asked reward = new() { Step = 1, Kind = "CardReward", Room = room1, Rows = 2, OfferedCards = new[] { cardA }, KeepsReward = new[] { false, true }, Signature = new object?[] { 1 } };
    l.OnAsked(reward);
    l.Record(reward, 1, half); // skip
    l.OnAsked(new Asked { Step = 2, Kind = "Reward", Room = room1, Rows = 2, Signature = new object?[] { 2 } });
    Check("skip still waiting on the reward screen", Moves(l), 0);
    Asked reopened = new() { Step = 3, Kind = "CardReward", Room = room1, Rows = 2, OfferedCards = new[] { cardA }, KeepsReward = new[] { false, true }, Signature = new object?[] { 3 } };
    l.OnAsked(reopened);
    Check("skip dropped when the reward is reopened", l.WaitingCount, 0);
    l.Record(reopened, 0, half);
    l.OnAsked(D("Map", room1, "m"));
    Check("card reward counted once", Moves(l), 1);
    Check("as the pick", l.Tally.Kinds["CardReward"].Sum, 1.0);
}

{
    // Card reward: skip and leave -> the skip counts once the room is left
    RunLedger l = new(new RunTally("run"));
    Asked reward = new() { Step = 1, Kind = "CardReward", Room = room1, Rows = 2, OfferedCards = new[] { cardA }, KeepsReward = new[] { false, true }, Signature = new object?[] { 1 } };
    l.OnAsked(reward);
    l.Record(reward, 1, half);
    l.OnAsked(new Asked { Step = 2, Kind = "Reward", Room = room1, Rows = 2, Signature = new object?[] { 2 } });
    l.OnAsked(D("Map", room1, "m"));
    Check("final skip counted", Moves(l), 1);
    Check("with the skip's score", l.Tally.Kinds["CardReward"].Sum, 0.5);
}

{
    // A shop visit is one move, closed by the first decision that is not part of it
    RunLedger l = new(new RunTally("run"));
    Asked s1 = new() { Step = 1, Kind = "Shop", Room = shop, InShopRoom = true, Rows = 2, Items = new[] { A, null }, Signature = new object?[] { 100 } };
    l.OnAsked(s1);
    l.Record(s1, 0, half);
    Asked s2 = new() { Step = 2, Kind = "Shop", Room = shop, InShopRoom = true, Rows = 2, Items = new[] { B, null }, Signature = new object?[] { 50 } };
    l.OnAsked(s2);
    True("shop visit open", l.Visit != null);
    Check("open visit shows as one move", Moves(l), 1);
    l.Record(s2, 1, half);
    l.OnAsked(D("Map", shop, "m"));
    True("shop visit closed by the map", l.Visit == null);
    Check("one visit in the tally", l.Tally.Shops.Count, 1);
    Check("visit score is the mean of its steps", l.Tally.Shops[0], (1.0 + 0.5) / 2);
    Check("shops do not count outside shops", l.Tally.WithoutShops().Count, 0);
}

{
    // Save and reload: back to the tally of the save, the replayed choice counted once
    RunLedger l = new(new RunTally("run"));
    Asked map = D("Map", room1, "m");
    l.OnAsked(map);
    l.Record(map, 0, half);
    l.Commit(1000, null);
    Check("a save confirms what was waiting", Moves(l), 1);
    Asked ev = D("Event", room2, "e");
    l.OnAsked(ev);
    l.Record(ev, 1, half);
    l.OnAsked(D("Map", room2, "m2"));
    Check("played on after the save", Moves(l), 2);
    True("reload of the known save", l.RevertTo(1000));
    Check("back to the save's tally", Moves(l), 1);
    False("reload of an unknown save", l.RevertTo(999));
    Check("unknown save leaves the tally alone", Moves(l), 1);
}

{
    // The choice that led to a save is resolved after the save: it still belongs to that save
    RunLedger l = new(new RunTally("run"));
    Asked map = D("Map", room1, "m");
    l.OnAsked(map);
    l.Commit(2000, null);         // the game saves while entering the room
    map.SavedWith = 2000;         // (the hook marks the open decision the player acted on)
    l.Record(map, 1, half);       // SpireAdvisor resolves it when the next decision shows
    Check("counted at once, it cannot be cancelled", Moves(l), 1);
    Asked ev = D("Event", room2, "e");
    l.OnAsked(ev);
    l.Record(ev, 0, half);
    l.OnAsked(D("Map", room2, "m2"));
    Check("then the room's own choice", Moves(l), 2);
    True("floor restart", l.RevertTo(2000));
    Check("the map move survives the restart", Moves(l), 1);
    Check("with its score", l.Tally.Kinds["Map"].Sum, 0.5);
}

{
    // Leaving the run drops what was waiting and the open shop visit
    RunLedger l = new(new RunTally("run"));
    Asked ev = D("Event", room1, "e");
    l.OnAsked(ev);
    l.Record(ev, 0, half);
    int version = l.Version;
    l.DropUnconfirmed();
    Check("nothing waiting after leaving", l.WaitingCount, 0);
    True("panel told to redraw", l.Version != version);
    l.OnAsked(D("Map", room1, "m"));
    Check("nothing counted", Moves(l), 0);
}

{
    // A move that cannot be scored still takes part in cancel detection, and is never counted
    RunLedger l = new(new RunTally("run"));
    Asked rest = D("Rest", room1, 70, "rest");
    l.OnAsked(rest);
    l.Record(rest, -1, null);
    l.OnAsked(D("Map", room1, "m"));
    Check("unscored move not counted", Moves(l), 0);
}

// ---- Tally file
{
    RunTally t = new("run");
    t.Add("Map", 1.0);
    t.Add("Map", 0.5);
    t.Shops.Add(0.75);
    t.Commit(123);
    t.Add("Event", 0.25);
    RunTally back = new("run");
    TallyStore.Read((JsonObject)JsonNode.Parse(TallyStore.Write(t).ToJsonString())!, back);
    Check("round trip: map sum", back.Kinds["Map"].Sum, 1.5);
    Check("round trip: map count", back.Kinds["Map"].Count, 2);
    Check("round trip: event", back.Kinds["Event"].Sum, 0.25);
    Check("round trip: shops", back.Shops[0], 0.75);
    Check("round trip: save time", back.Committed?.SaveTime, 123);
    False("round trip: saved tally is the older one", back.Committed!.Kinds.ContainsKey("Event"));

    RunTally bad = new("run");
    TallyStore.Read((JsonObject)JsonNode.Parse("""
        {"version":1,
         "kinds":{"Map":{"sum":"x","n":2},"Event":{"sum":9,"n":2},"Rest":{"sum":1,"n":0},"Shop":5,"Bundle":{"sum":0.5,"n":1}},
         "shops":[0.5,"y",null,7],
         "committed":{"save_time":"soon"}}
        """)!, bad);
    False("damaged file: unreadable sum left out", bad.Kinds.ContainsKey("Map"));
    Check("damaged file: sum above the count clamped", bad.Kinds["Event"].Sum, 2.0);
    False("damaged file: empty bucket left out", bad.Kinds.ContainsKey("Rest"));
    False("damaged file: bucket of the wrong type left out", bad.Kinds.ContainsKey("Shop"));
    Check("damaged file: good bucket kept", bad.Kinds["Bundle"].Sum, 0.5);
    Check("damaged file: readable shop scores kept", bad.Shops.Count, 2);
    Check("damaged file: shop score clamped", bad.Shops[1], 1.0);
    True("damaged file: unreadable save time ignored", bad.Committed == null);
    RunTally empty = new("run");
    TallyStore.Read(new JsonObject(), empty);
    Check("empty file: no moves", empty.WithShops(null).Count, 0);
}

Console.WriteLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
return failed;
