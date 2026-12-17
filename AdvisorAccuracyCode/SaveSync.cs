using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace AdvisorAccuracyCode;

/// <summary>
/// Keeps the tally in step with the run save. Every time the game writes a run save, the tally is remembered
/// with that save's time; when a run is loaded from a save (Continue, or Undo And Restart's floor restart, which
/// loads the same save again), the tally goes back to what was remembered with it. Choices made after the save
/// and then replayed are therefore counted once, as the replayed choice.
/// <para>Hooked where the save is written, not where it is built: <c>RunManager.ToSave</c> is also called
/// without writing a file (during a floor restart, for one), and remembering the tally then would tie it to a
/// save that never exists.</para>
/// </summary>
internal static class SaveSync
{
    private static bool _warnedNoAdvisor;

    /// <summary>
    /// Patches the game's save and load. If this game version has neither where expected, the mod still scores;
    /// only going back with a reloaded save is lost (logged).
    /// </summary>
    public static void Install(Harmony harmony)
    {
        bool saved = Patch(
            harmony,
            AccessTools.Method(typeof(RunSaveManager), nameof(RunSaveManager.SaveRun), new[] { typeof(SerializableRun), typeof(bool) }),
            nameof(BeforeSaveWritten));
        bool loaded = Patch(
            harmony,
            AccessTools.Method(typeof(RunManager), nameof(RunManager.SetUpSavedSingleplayer)),
            nameof(BeforeSaveLoaded));
        if (!saved || !loaded)
        {
            MainFile.Logger.Warn("This game version saves or loads runs differently; the match rate will not follow a reloaded save (Continue, floor restart).");
        }
    }

    private static bool Patch(Harmony harmony, MethodInfo? target, string prefix)
    {
        try
        {
            if (target == null)
            {
                return false;
            }

            harmony.Patch(target, prefix: new HarmonyMethod(typeof(SaveSync), prefix));
            return true;
        }
        catch (Exception e)
        {
            Errors.Report("Could not hook the game's run save", e);
            return false;
        }
    }

    private static void BeforeSaveWritten(SerializableRun? save, bool isMultiplayer)
    {
        try
        {
            if (save == null || isMultiplayer)
            {
                return;
            }

            if (!AccuracyTracker.AnyHooked)
            {
                if (!_warnedNoAdvisor)
                {
                    _warnedNoAdvisor = true;
                    MainFile.Logger.Warn("Neither SpireAdvisor nor AIow is loaded (or could be read), so there is nothing to compare your choices with. Install one of them to see the match rate.");
                }

                return;
            }

            AccuracyTracker.Commit(RunIdentity.KeyOf(save), save.SaveTime);
        }
        catch (Exception e)
        {
            Errors.Report("Could not remember the match rate with the run save", e);
        }
    }

    private static void BeforeSaveLoaded(SerializableRun? save)
    {
        try
        {
            if (save == null || !AccuracyTracker.AnyHooked)
            {
                return;
            }

            AdvisorHook.ForgetPending();
            AiowHook.ForgetPending();
            AccuracyTracker.RevertToSave(RunIdentity.KeyOf(save), save.SaveTime);
        }
        catch (Exception e)
        {
            Errors.Report("Could not restore the match rate for the loaded save", e);
        }
    }
}
