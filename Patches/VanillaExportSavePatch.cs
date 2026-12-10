using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // "Prepare this region for uninstall" (VanillaExport.cs). Last, so the mod's own files and
    // Safehouse Customization+'s records for this save are already written.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.SaveSceneData))]
    public class VanillaExportSavePatch
    {
        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.Last)]
        public static void Postfix(Il2Cpp.SlotData __0)
        {
            try { VanillaExport.WriteVanillaExportIfArmed(__0); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] Error", exception); }
        }
    }
}
