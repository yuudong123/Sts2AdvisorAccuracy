using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;

namespace AdvisorAccuracyCode;

[ModInitializer(nameof(Initialize))]
public static class MainFile
{
    public const string ModId = "AdvisorAccuracy";

    private static Harmony? _harmony;

    public static Logger Logger { get; } = new(ModId, LogType.Generic);

    public static void Initialize()
    {
        if (_harmony != null)
        {
            return;
        }

        try
        {
            _harmony = new Harmony(ModId);
            SaveSync.Install(_harmony);

            // The advisor mods (SpireAdvisor, AIow) may load before or after this one, so hook each as soon as its
            // assembly is there.
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                TryHook(assembly);
            }

            Logger.Info("Advisor Accuracy initialized.");
        }
        catch (Exception e)
        {
            // Never let this mod's start-up take the game's mod loading down with it.
            Logger.Warn($"Advisor Accuracy could not start: {e}");
        }
    }

    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args) => TryHook(args.LoadedAssembly);

    /// <summary>Runs inside the runtime's assembly loading, for every assembly: must be cheap and must not throw.</summary>
    private static void TryHook(Assembly assembly)
    {
        try
        {
            if (_harmony == null || assembly.IsDynamic)
            {
                return;
            }

            // Installed or not, each advisor's assembly comes once.
            string? name = assembly.GetName().Name;
            if (name == AdvisorHook.AssemblyName && !AdvisorHook.Hooked)
            {
                AdvisorHook.Install(_harmony, assembly);
            }
            else if (name == AiowHook.AssemblyName && !AiowHook.Hooked)
            {
                AiowHook.Install(_harmony, assembly);
            }
        }
        catch (Exception e)
        {
            Errors.Report("Could not look for an advisor mod", e);
        }
    }
}
