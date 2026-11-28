using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // An interior scene loaded for cloning brings its own GameManager along.
    // That duplicate would fight the real one, so it is killed on Awake.
    [HarmonyLib.HarmonyPatch(typeof(GameManager), "Awake")]
    public class PreventFakeManagerPatch
    {
        public static bool Prefix(GameManager __instance)
        {
            string sceneName = SeamlessInteriorsMod.RealSceneName(__instance.gameObject.scene);
            // Base name of the _SANDBOX / _DLC01 variants too: LakeCabinC_SANDBOX's manager slipped through.
            string baseName = SeamlessInteriorsMod.GetInteriorBaseName(sceneName);

            // A GameManager waking inside a template we are cloning, or inside a clone, is fake:
            // destroy it and skip the original Awake.
            if (SeamlessInteriorsMod.IsUnderAnyMasterInteriorPublic(__instance.transform))
            {
                // Only the component: its object may carry room content.
                UnityEngine.Object.Destroy(__instance);
                return false;
            }
            if (SeamlessInteriorsMod.IsPrewarmingTemplate(baseName))
            {
                UnityEngine.Object.Destroy(__instance.gameObject);
                return false;
            }
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (instance.IsCloningRoutineActive && baseName != null && baseName == instance.Config.InteriorSceneBaseName)
                {
                    UnityEngine.Object.Destroy(__instance.gameObject);
                    return false;
                }
            }
            return true;
        }
    }

    // An interior scene loaded for cloning switches the game's weather to indoors, which darkened the whole world until the batch fix switched it back.
    // Clones never count as an indoor scene, so the switch is skipped while a building is being built.
    [HarmonyLib.HarmonyPatch(typeof(Weather), nameof(Weather.ForceIndoorEnvironment))]
    public class KeepOutdoorEnvironmentDuringCloneLoadPatch
    {
        private static int s_SkippedCount;

        public static bool Prefix()
        {
            if (!SeamlessInteriorsMod.IsLoadingInteriorScene && !SeamlessInteriorsMod.IsCopyingCloneTemplate
                && !SeamlessInteriorsMod.IsCloningInActiveRegion()) return true;
            s_SkippedCount++;
            if (SeamlessInteriorsMod.s_DebugBounds) ModLogger.Info($"[INDOOR-GUARD] An interior scene loaded for cloning asked the weather to go indoors; skipped ({s_SkippedCount} so far).");
            return false;
        }
    }

    // A room's GenericIndoors puts the indoor colour grading on the camera when it starts, which tinted the outdoors for a frame as a building was built.
    // Clones and rooms loaded for cloning never start it; a real interior scene still does.
    [HarmonyLib.HarmonyPatch(typeof(GenericIndoors), nameof(GenericIndoors.Start))]
    public class KeepOutdoorColourGradingDuringCloneBuildPatch
    {
        public static bool Prefix(GenericIndoors __instance)
        {
            if (__instance == null) return true;
            if (SeamlessInteriorsMod.IsUnderAnyMasterInteriorPublic(__instance.transform)) return false;
            if (SeamlessInteriorsMod.IsLoadingInteriorScene || SeamlessInteriorsMod.IsCopyingCloneTemplate) return false;
            string baseName = SeamlessInteriorsMod.GetInteriorBaseName(SeamlessInteriorsMod.RealSceneName(__instance.gameObject.scene));
            return !SeamlessInteriorsMod.IsPrewarmingTemplate(baseName);
        }
    }
}
