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

        _harmony = new Harmony(ModId);
        _harmony.PatchAll(Assembly.GetExecutingAssembly());

        // SpireAdvisor may load before or after this mod, so hook it as soon as its assembly is there.
        AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            TryHook(assembly);
        }

        Logger.Info("Advisor Accuracy initialized.");
    }

    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args) => TryHook(args.LoadedAssembly);

    private static void TryHook(Assembly assembly)
    {
        if (_harmony == null || AdvisorHook.Hooked || assembly.GetName().Name != AdvisorHook.AssemblyName)
        {
            return;
        }

        if (AdvisorHook.Install(_harmony, assembly))
        {
            AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
        }
    }
}
