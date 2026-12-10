using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Interactions;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.ReleaseThrownObject))]
    public class ThrownThroughWindowPatch
    {
        public static void Prefix(PlayerManager __instance, out GearItem __state) { __state = __instance.m_ThrownItem; }
        public static void Postfix(PlayerManager __instance, GearItem __state)
        {
            ShootThroughWindow.FollowThrownThroughWindow(__state);
            if (__instance.m_ThrownItem != __state) ShootThroughWindow.FollowThrownThroughWindow(__instance.m_ThrownItem);
        }
    }
}
