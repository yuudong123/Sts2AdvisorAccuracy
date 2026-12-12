using System.Text.Json.Nodes;
using AdvisorAccuracyCode;

// Scoring checks for Policy and ShopVisit (no game needed).
int failed = 0;
void Check(string name, double? got, double? want)
{
    bool ok = got.HasValue == want.HasValue && (!got.HasValue || Math.Abs(got.Value - want!.Value) < 1e-9);
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: got {got}, want {want}");
    if (!ok) failed++;
}

// probs: row -> prob, listed best first like SpireAdvisor's reply
Policy P(params (int row, double prob, bool banned)[] acts)
{
    JsonArray a = new();
    foreach (var (row, prob, banned) in acts) a.Add(new JsonObject { ["row"] = row, ["prob"] = prob, ["banned"] = banned });
    int rows = acts.Max(x => x.row) + 1;
    return Policy.From(new JsonObject { ["ok"] = true, ["actions"] = a }, rows)!;
}

object A = new(), B = new(), C = new(), R = new();

// Single move
Policy p = P((0, 0.6, false), (1, 0.3, false), (2, 0.1, false));
Check("top move", p.Score(0), 1.0);
Check("other move", p.Score(1), 0.3 / 0.6);
Check("near tie", P((0, 0.501, false), (1, 0.499, false)).Score(1), 0.499 / 0.501);
Check("banned move", P((0, 1.0, false), (1, 0, true)).Score(1), 0.0);
Check("unbanned count", P((0, 1.0, false), (1, 0, true)).Unbanned, 1);

// Shop: advisor wants A then B; player buys B then A, then leaves (row 2 = Proceed)
ShopVisit swap = new(null);
swap.Steps.Add(new ShopStep(P((0, 0.6, false), (1, 0.3, false), (2, 0.1, false)), new[] { A, B, null }, 1, B));
swap.Steps.Add(new ShopStep(P((0, 0.9, false), (1, 0.1, false)), new[] { A, null }, 0, A));
swap.Steps.Add(new ShopStep(P((0, 0.95, false)), new object?[] { null }, 0, null));
Check("order swap is free", swap.Score(), 1.0);

// Shop: player buys B (30%), A is then not affordable, leaves while advisor wanted C (leave 40%)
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

// Identical options (two copies of one potion) pool their probability
JsonArray twin = new()
{
    new JsonObject { ["row"] = 2, ["prob"] = 0.4, ["banned"] = false },
    new JsonObject { ["row"] = 0, ["prob"] = 0.3, ["banned"] = false },
    new JsonObject { ["row"] = 1, ["prob"] = 0.3, ["banned"] = false },
};
Policy pooled = Policy.From(new JsonObject { ["ok"] = true, ["actions"] = twin }, 3, new[] { "potion:X", "potion:X", null })!;
Check("identical copy is the best option", pooled.Score(1), 1.0);
Check("listed top is behind the pooled copies", pooled.Score(2), 0.4 / 0.6);

// Cancelled choices: the same decision shown again unchanged is recognised; any change is a new decision
object cardA = new(), cardB = new();
Asked Ask(params object?[] sig) => new() { Kind = "CardSelect", Signature = sig };
Check("same decision again", Ask(99, 50, "SelectCard", "Card", cardA).SameDecision(Ask(99, 50, "SelectCard", "Card", cardA)) ? 1 : 0, 1);
Check("other card object", Ask(99, 50, "SelectCard", "Card", cardA).SameDecision(Ask(99, 50, "SelectCard", "Card", cardB)) ? 1 : 0, 0);
Check("gold changed", Ask(99, 50, "Proceed", "None", null).SameDecision(Ask(80, 50, "Proceed", "None", null)) ? 1 : 0, 0);
Check("other kind", Ask(1).SameDecision(new Asked { Kind = "Rest", Signature = new object?[] { 1 } }) ? 1 : 0, 0);

// A skipped card reward reopened: same card objects, even if gold changed on the reward screen meanwhile
Asked Offer(params object[] cards) => new() { Kind = "CardReward", OfferedCards = cards };
Check("card reward reopened", Offer(cardA, cardB).SameCardOffer(Offer(cardA, cardB)) ? 1 : 0, 1);
Check("other card reward", Offer(cardA, cardB).SameCardOffer(Offer(cardA, new object())) ? 1 : 0, 0);
Check("skip keeps reward", new Tentative(new Asked { Kind = "CardReward", KeepsReward = new[] { false, true } }, 1, null).KeptReward ? 1 : 0, 1);
Check("pick is final", new Tentative(new Asked { Kind = "CardReward", KeepsReward = new[] { false, true } }, 0, null).KeptReward ? 1 : 0, 0);

Console.WriteLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED");
return failed;
