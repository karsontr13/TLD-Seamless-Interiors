using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(ArrowItem), nameof(ArrowItem.Fire))]
    public class ArrowFiredThroughWindowPatch
    {
        public static void Postfix(ArrowItem __instance)
        {
            ShootThroughWindow.MaybeCarryProjectileThroughWindow(__instance);
        }
    }
}
