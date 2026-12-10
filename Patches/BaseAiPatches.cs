using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // ProcessFlee ends a flight as soon as the player is indoors, so while the player is in a room a fleeing animal is told the player is outdoors.
    [HarmonyPatch(typeof(BaseAi), nameof(BaseAi.ProcessFlee))]
    public class BaseAiFleePatch
    {
        public static void Prefix() { SeamlessInteriorsMod.s_FleeSeesOutdoors = SeamlessInteriorsMod.s_IsPlayerInsideClone; }
        public static void Postfix() { SeamlessInteriorsMod.s_FleeSeesOutdoors = false; }
    }
}
