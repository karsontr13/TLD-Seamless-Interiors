using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Cloned interiors sit in the region scene, which the game calls "outdoors",
    // so safehouse customization would be refused. Allow it inside any instance.
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.InCustomizableSafehouse))]
    public class AllowCustomizationOutdoorsPatch
    {
        public static void Postfix(ref bool __result)
        {
            if (__result) return;
            PerfProbe.Count(PerfHit.CustomizableSafehouse);

            // The HUD asks every frame: the door state answers without raycasts.
            if (PlayerLocation.IsPlayerInside) __result = true;
        }
    }
}
