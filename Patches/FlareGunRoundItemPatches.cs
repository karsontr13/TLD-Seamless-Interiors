using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(FlareGunRoundItem), nameof(FlareGunRoundItem.FixedUpdate))]
    public class FlareThroughWindowPatch
    {
        public static void Prefix(FlareGunRoundItem __instance) { SeamlessInteriorsMod.MaybeCarryProjectileThroughWindow(__instance); }
    }
}
