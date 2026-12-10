using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(GearItem), nameof(GearItem.Awake))]
    public class WindowGlassItemAwakePatch
    {
        public static void Postfix(GearItem __instance) { ModServices.WindowGlassItem.DressWindowGlassItem(__instance); }
    }
}
