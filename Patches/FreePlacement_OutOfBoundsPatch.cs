using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Interactions;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // No out-of-bounds test.
    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.IsHitPointOutOfBounds))]
    public class FreePlacement_OutOfBoundsPatch
    {
        public static bool Prefix(ref bool __result)
        {
            PerfProbe.Count(PerfHit.PlacementChecks);

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform != null && Safehouse.IsPositionInsideAnyInstance(playerTransform.position))
            {
                __result = false;
                return false;
            }
            return true;
        }
    }
}
