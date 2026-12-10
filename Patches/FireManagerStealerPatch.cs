using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // FireManager.Deserialize wipes and rebuilds every fire from the save string.
    // We keep a copy of that string so fires can be restored after cloning.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.FireManager), nameof(Il2Cpp.FireManager.Deserialize))]
    public class FireManagerStealerPatch
    {
        public static string s_StolenFireData = "";

        public static void Prefix(string text)
        {
            // A call made while an interior scene is pulled in for cloning is not the region's save, so it is skipped.
            bool isLoadingInteriorScene = SeamlessInteriorsMod.IsLoadingInteriorScene;

            if (!string.IsNullOrEmpty(text) && !isLoadingInteriorScene)
            {
                s_StolenFireData = text;

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[FIRE-STEAL] Fire data copied successfully ({text.Length} characters).");
            }
        }
    }
}
