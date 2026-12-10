using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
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
