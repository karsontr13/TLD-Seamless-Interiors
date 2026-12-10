using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The scene placement path needs the same cleanup.
    [HarmonyLib.HarmonyPatch(typeof(Il2CppTLD.Placement.PlaceableManager), nameof(Il2CppTLD.Placement.PlaceableManager.SerializeScenePlacements))]
    public class FixPlaceableManagerSerializeScenePatch
    {
        public static void Prefix()
        {
            FixPlaceableManagerSerializeInventoryPatch.Prefix();
        }
    }
}
