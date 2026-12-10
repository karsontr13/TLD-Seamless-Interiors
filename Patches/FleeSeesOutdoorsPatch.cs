using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // ProcessFlee asks the native method directly, past the managed hook in PlaceContext.
    [HarmonyPatch(typeof(Weather), nameof(Weather.IsIndoorEnvironment))]
    public class FleeSeesOutdoorsPatch
    {
        public static void Postfix(ref bool __result) { if (ShootThroughWindow.FleeSeesOutdoors) __result = false; }
    }
}
