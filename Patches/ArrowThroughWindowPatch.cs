using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.FixedUpdate))]
    public class ArrowThroughWindowPatch
    {
        public static void Prefix(ArrowItem __instance) { ShootThroughWindow.MaybeCarryProjectileThroughWindow(__instance); }
    }
}
