using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.TestSupport;

namespace SpireJukebox.Patches;

internal static class GameLifecyclePatches
{
    internal static void InstallAll(Harmony harmony)
    {
        foreach (var patchType in new[] { typeof(GameReadyPatch), typeof(GameExitPatch) })
        {
            try
            {
                harmony.CreateClassProcessor(patchType).Patch();
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] Lifecycle patch failed for {patchType.Name}: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NGame), nameof(NGame._Ready))]
    private static class GameReadyPatch
    {
        private static void Postfix(NGame __instance)
        {
            if (TestMode.IsOn)
                return;

            try
            {
                SpireJukeboxRuntime.AttachOverlay(__instance);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] GameReadyPatch attach failed: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NGame), nameof(NGame._ExitTree))]
    private static class GameExitPatch
    {
        private static void Postfix()
        {
            try
            {
                SpireJukeboxRuntime.Shutdown();
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] GameExitPatch shutdown failed: {ex.Message}");
            }
        }
    }
}
