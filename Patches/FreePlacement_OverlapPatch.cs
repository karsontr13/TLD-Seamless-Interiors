using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Interactions;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // No blocking-collider test.
    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.ObjectToPlaceOverlapsWithObjectsThatBlockPlacement))]
    public class FreePlacement_OverlapPatch
    {
        public static bool Prefix(ref Collider __result)
        {
            PerfProbe.Count(PerfHit.PlacementChecks);

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform != null && Safehouse.IsPositionInsideAnyInstance(playerTransform.position))
            {
                __result = null;
                return false;
            }
            return true;
        }
    }
}
