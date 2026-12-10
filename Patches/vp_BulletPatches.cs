using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(vp_Bullet), nameof(vp_Bullet.Start))]
    public class ShotThroughWindowPatch
    {
        // First, so that other mods judge the bullet's line from where it leaves the window, not from inside the parked room.
        [HarmonyPriority(Priority.First)]
        public static void Prefix(vp_Bullet __instance) { SeamlessInteriorsMod.MaybeSendShotThroughWindow(__instance); }
        public static void Postfix() { SeamlessInteriorsMod.AfterShotThroughWindow(); }
    }
}
