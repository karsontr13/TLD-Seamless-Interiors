using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Stops cloned interiors from rolling their random loot a second time.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.RandomSpawnObject), "Start")]
    public class RandomSpawnBlockerPatch
    {
        public static bool Prefix(Il2Cpp.RandomSpawnObject __instance)
        {
            // Only RandomSpawnObjects belonging to a MasterInterior are our business.
            var instance = SeamlessInteriorsMod.FindInstanceOwning(__instance.transform);
            if (instance == null) return true;

            // Loot was already generated for this save: drop the spawner (a safety net, since PerformInitialLootRoll already destroys the RandomSpawnObject components).
            if (SeamlessInteriorsMod.IsLootGenerated(instance.Config))
            {
                UnityEngine.Object.Destroy(__instance.gameObject);
                return false;
            }

            return true;
        }
    }
}
