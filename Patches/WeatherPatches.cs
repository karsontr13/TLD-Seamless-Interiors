using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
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
}
