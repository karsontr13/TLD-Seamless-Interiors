using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Decoration items dropped inside a clone must count as "inside the safehouse".
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.IsDecorationItemInsideSafehouse))]
    public class AllowDecorationPlacementPatch
    {
        public static void Postfix(Il2Cpp.DecorationItem item, ref bool __result)
        {
            if (__result) return;
            PerfProbe.Count(PerfHit.DecorationInside);

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform != null && Safehouse.IsPositionInsideAnyInstance(playerTransform.position))
            {
                __result = true;
            }
        }
    }
}
