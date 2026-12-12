using HarmonyLib;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace AdvisorAccuracyCode;

/// <summary>
/// Keeps the tally in step with the run save. Every time the game writes a run save, the tally is committed with
/// that save's time; when a run is loaded from a save (Continue, or Undo And Restart's floor restart, which reloads
/// the same save), the tally goes back to what was committed with it. Choices made after the save and then replayed
/// are therefore counted once, as the replayed choice.
/// </summary>
// Hooked where the save is written, not where it is built: RunManager.ToSave is also called without writing a
// file (during a floor restart, for one), and committing then would tie the tally to a save that never exists.
// This also covers the reload-count rewrite of a just-loaded save, which keeps that save's time.
[HarmonyPatch(typeof(RunSaveManager), nameof(RunSaveManager.SaveRun), typeof(SerializableRun), typeof(bool))]
internal static class RunSavePatch
{
    private static void Prefix(SerializableRun save, bool isMultiplayer)
    {
        if (isMultiplayer)
        {
            return;
        }

        try
        {
            AccuracyTracker.Commit(save.SaveTime);
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"Could not commit accuracy with the run save: {e.Message}");
        }
    }
}

[HarmonyPatch(typeof(RunManager), nameof(RunManager.SetUpSavedSingleplayer))]
internal static class RunLoadPatch
{
    private static void Prefix(SerializableRun save)
    {
        try
        {
            AdvisorHook.ForgetPending();
            AccuracyTracker.RevertToSave($"{save.SerializableRng?.Seed}_{save.StartTime}", save.SaveTime);
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn($"Could not restore accuracy for the loaded save: {e.Message}");
        }
    }
}
