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

                if (SeamlessInteriorsMod.s_DebugBounds)
                    ModLogger.Info($"[FIRE-STEAL] Fire data copied successfully ({text.Length} characters).");
            }
        }
    }

    // Diagnostic (verbose only): what the game actually wrote for this save, read from the string the game just produced (see FireDiagnostics.cs).
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.FireManager), nameof(Il2Cpp.FireManager.Serialize))]
    public class FireSerializeDiagPatch
    {
        // Not diagnostic: keeps one unprepared clone fire from failing the whole save (see PrepareFiresForSave).
        public static void Prefix()
        {
            try { SeamlessInteriorsMod.PrepareFiresForSave(); }
            catch (System.Exception exception) { ModLogger.Warning($"[FIRE-SAVE] Error: {exception.Message}"); }
        }

        public static void Postfix(string __result)
        {
            if (!SeamlessInteriorsMod.s_DebugBounds) return;

            SeamlessInteriorsMod.DumpFireState("at-save");
            SeamlessInteriorsMod.DumpFireBlob(__result, "save");
        }
    }

    // Removed: PreventFireDestructionPatch, a prefix on every Object.Destroy that protected the clone fires during the removed FireManager.Deserialize replay; fires are now restored one by one by guid.
}
