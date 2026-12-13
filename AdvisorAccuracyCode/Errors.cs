namespace AdvisorAccuracyCode;

/// <summary>
/// One place for "this went wrong, carry on": every hook of this mod runs inside the game's or SpireAdvisor's own
/// code, so nothing may escape, and one bad frame must not switch the mod off. Each distinct error is logged once.
/// </summary>
internal static class Errors
{
    private const int MaxDistinct = 64;
    private static readonly HashSet<string> Seen = new();

    /// <summary>Logs <paramref name="e"/> unless the same error was already logged from the same place.</summary>
    public static void Report(string what, Exception e)
    {
        try
        {
            string frame = e.StackTrace?.Split('\n', 2)[0].Trim() ?? "";
            lock (Seen)
            {
                if (Seen.Count >= MaxDistinct || !Seen.Add($"{what}|{e.GetType().FullName}|{frame}"))
                {
                    return;
                }
            }

            MainFile.Logger.Warn($"{what}: {e}");
        }
        catch
        {
            // Logging is the last resort; there is nowhere left to report to.
        }
    }
}
