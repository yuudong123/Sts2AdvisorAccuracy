using System.Text.Json.Nodes;

namespace AdvisorAccuracyCode;

/// <summary>SpireAdvisor's probabilities for one decision, by action row.</summary>
internal sealed class Policy
{
    private readonly bool[] _banned;

    /// <summary>Per row: its probability plus that of every identical row.</summary>
    private readonly double[] _optionProb;

    private readonly double _best;

    private Policy(double[] prob, bool[] banned, string?[]? sameAs, bool maskedCopies = false)
    {
        _banned = banned;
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

        // AIow rates only one of the actions it sees as identical and masks the other copies (their logit is
        // minus infinity). A masked copy is that same choice, so it scores like the rated one; it stays out of
        // Unbanned, so copies never count as further options.
        if (maskedCopies && sameAs != null)
        {
            int n = Math.Min(prob.Length, sameAs.Length);
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n && banned[i] && sameAs[i] != null; j++)
                {
                    if (!banned[j] && sameAs[j] == sameAs[i])
                    {
                        _optionProb[i] = _optionProb[j];
                        break;
                    }
                }
            }
        }

        BestRow = -1;
        for (int i = 0; i < _optionProb.Length; i++)
        {
            if (!banned[i] && _optionProb[i] > _best)
            {
                _best = _optionProb[i];
                BestRow = i;
            }
        }
    }

    public int Rows => _banned.Length;

    /// <summary>Rows SpireAdvisor allows.</summary>
    public int Unbanned { get; }

    /// <summary>Whether SpireAdvisor allows <paramref name="row"/>.</summary>
    public bool IsAllowed(int row) => row >= 0 && row < _banned.Length && !_banned[row];

    /// <summary>A row of the best option, or -1 if every probability is zero.</summary>
    public int BestRow { get; }

    /// <summary>A decision is a real choice only with at least two allowed options and a best one to compare to.</summary>
    public bool CanScore => Unbanned > 1 && _best > 0;

    /// <summary>
    /// The move's score: the probability of the chosen option relative to the best option, so the best option
    /// scores 100% and a near tie (49.9% against 50.1%) scores nearly 100%. Banned and unknown rows score 0,
    /// except AIow's masked copies of a rated row.
    /// </summary>
    public double Score(int row)
    {
        if (row < 0 || row >= _banned.Length || _best <= 0)
        {
            return 0.0;
        }

        return Math.Min(1.0, _optionProb[row] / _best);
    }

    /// <summary>
    /// A policy from probabilities per row (AIow's softmax). Null unless there is one value per row; rows that
    /// are <paramref name="banned"/>, or whose probability is not a positive number, count as not allowed; one
    /// that is identical to an allowed row by <paramref name="sameAs"/> still scores like that row.
    /// </summary>
    public static Policy? FromProbabilities(double[] prob, bool[] banned, string?[]? sameAs = null)
    {
        if (prob.Length == 0 || prob.Length != banned.Length)
        {
            return null;
        }

        double[] p = new double[prob.Length];
        bool[] b = new bool[prob.Length];
        for (int i = 0; i < prob.Length; i++)
        {
            b[i] = banned[i] || double.IsNaN(prob[i]) || prob[i] <= 0;
            p[i] = b[i] ? 0 : prob[i];
        }

        return new Policy(p, b, sameAs, maskedCopies: true);
    }

    /// <summary>Softmax of policy logits; a logit of minus infinity or NaN is a row the model rules out.</summary>
    public static (double[] Prob, bool[] Banned) Softmax(IReadOnlyList<float> logits)
    {
        double max = double.NegativeInfinity;
        foreach (float l in logits)
        {
            if (!float.IsNaN(l) && !float.IsNegativeInfinity(l) && l > max)
            {
                max = l;
            }
        }

        double[] prob = new double[logits.Count];
        bool[] banned = new bool[logits.Count];
        double sum = 0;
        for (int i = 0; i < logits.Count; i++)
        {
            float l = logits[i];
            banned[i] = float.IsNaN(l) || float.IsNegativeInfinity(l) || double.IsNegativeInfinity(max);
            if (!banned[i])
            {
                prob[i] = Math.Exp(l - max);
                sum += prob[i];
            }
        }

        for (int i = 0; i < prob.Length; i++)
        {
            prob[i] = sum > 0 ? prob[i] / sum : 0;
        }

        return (prob, banned);
    }

    /// <summary>
    /// Reads SpireAdvisor's reply for a decision with <paramref name="rows"/> actions. Null when there is no
    /// usable reply: none yet, an error reply, or one that does not list exactly those rows (it was made for
    /// another action list).
    /// </summary>
    public static Policy? From(JsonObject? reply, int rows, string?[]? sameAs = null)
    {
        if (reply == null || rows <= 0)
        {
            return null;
        }

        try
        {
            if (!JsonRead.IsTrue(reply["ok"]) || reply["actions"] is not JsonArray actions || actions.Count != rows)
            {
                return null;
            }

            double[] prob = new double[rows];
            bool[] banned = new bool[rows];
            bool[] seen = new bool[rows];
            foreach (JsonNode? node in actions)
            {
                if (node is not JsonObject a || !JsonRead.TryInt(a["row"], out int row) || row < 0 || row >= rows || seen[row])
                {
                    return null;
                }

                seen[row] = true;
                banned[row] = JsonRead.IsTrue(a["banned"]);
                prob[row] = JsonRead.TryNumber(a["prob"], out double p) && p > 0 ? p : 0;
            }

            return new Policy(prob, banned, sameAs);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or InvalidCastException)
        {
            return null; // a reply in a shape this mod does not know
        }
    }
}
