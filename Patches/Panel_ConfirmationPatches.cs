using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Diagnostics: surfaces the reason the game gives for a failed save.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Panel_Confirmation), nameof(Il2Cpp.Panel_Confirmation.ShowSaveGameFailedSaveNotification))]
    public class SaveFailedDiagPatch
    {
        public static void Prefix(string debugInfo)
        {
            ModLogger.Error($"[SAVE-FAILED] The game reported a save error! debugInfo: {debugInfo}");
        }
    }
}
