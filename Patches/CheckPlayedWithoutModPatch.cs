using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // A save restored: was it played without the mod since its uninstall export?
    [HarmonyLib.HarmonyPatch(typeof(SaveGameSystem), nameof(SaveGameSystem.RestoreGame))]
    public class CheckPlayedWithoutModPatch
    {
        public static void Prefix(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name)) return;
                ModLogger.Info($"[SAVE-COMMIT] RestoreGame '{name}' (ModData ready: {ModServices.Saves.Prepare()}).");
                VanillaReturn.CheckPlayedWithoutSi(name);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-COMMIT] The played-without-mod check failed", exception); }
        }
    }
}
