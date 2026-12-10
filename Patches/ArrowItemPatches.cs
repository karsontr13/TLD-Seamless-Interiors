using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.FixedUpdate))]
    public class ArrowThroughWindowPatch
    {
        public static void Prefix(ArrowItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }

    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.Fire))]
    public class ArrowFiredThroughWindowPatch
    {
        public static void Postfix(ArrowItem __instance)
        {
            SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance);
        }
    }

    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.LateUpdate))]
    public class ArrowThroughWindowLatePatch
    {
        public static void Prefix(ArrowItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }
}
