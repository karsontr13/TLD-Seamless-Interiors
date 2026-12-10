using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(StoneItem), nameof(StoneItem.FixedUpdate))]
    public class StoneThroughWindowPatch
    {
        public static void Prefix(StoneItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }
}
