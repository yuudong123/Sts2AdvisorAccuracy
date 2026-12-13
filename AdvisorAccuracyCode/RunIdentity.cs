using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace AdvisorAccuracyCode;

/// <summary>
/// Which run is being played. A run is named by its seed and its start time (Unix seconds), so a continued run
/// keeps its name and a new run on the same seed gets another. A run save carries both, so the same name can be
/// worked out from a save before the run is loaded.
/// </summary>
internal static class RunIdentity
{
    private static bool _lookedUp;
    private static FieldInfo? _startTime;

    private static RunState? _keyRun;
    private static string? _key;

    /// <summary>
    /// The run in progress, if it is a single-player run that is fully set up. While a run is being loaded the
    /// run state exists before its services do; that half-built moment counts as no run.
    /// </summary>
    public static RunState? ActiveRun()
    {
        RunManager? manager = RunManager.Instance;
        RunState? run = manager?.DebugOnlyGetState();
        if (run == null || manager!.NetService is not { Type: NetGameType.Singleplayer })
        {
            return null;
        }

        return run;
    }

    /// <summary>The name of <see cref="ActiveRun"/>, or null when there is none.</summary>
    public static string? ActiveKey()
    {
        RunState? run = ActiveRun();
        if (run == null)
        {
            _keyRun = null;
            _key = null;
            return null;
        }

        if (!ReferenceEquals(run, _keyRun) || _key == null)
        {
            _keyRun = run;
            _key = Key(run.Rng?.StringSeed, StartTime());
        }

        return _key;
    }

    public static string? KeyOf(SerializableRun? save) =>
        save == null ? null : Key(save.SerializableRng?.Seed, HasStartTime ? save.StartTime : 0);

    private static string Key(string? seed, long startTime) => $"{seed}_{startTime}";

    private static bool HasStartTime
    {
        get
        {
            if (!_lookedUp)
            {
                _lookedUp = true;
                _startTime = AccessTools.Field(typeof(RunManager), "_startTime");
                if (_startTime == null || _startTime.FieldType != typeof(long))
                {
                    _startTime = null;
                    MainFile.Logger.Warn("This game version keeps the run start time somewhere else; runs are told apart by seed only.");
                }
            }

            return _startTime != null;
        }
    }

    private static long StartTime() => HasStartTime && _startTime!.GetValue(RunManager.Instance) is long t ? t : 0;
}
