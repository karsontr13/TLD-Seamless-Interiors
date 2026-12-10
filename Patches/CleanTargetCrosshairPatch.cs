using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Interactions;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.GetInteractiveObjectUnderCrosshairs))]
    public class CleanTargetCrosshairPatch
    {
        public static void Postfix(float __0, ref GameObject __result)
        {
            __result = WindowClearing.CleanTargetBeforeCrosshairHit(__0, __result);
        }
    }
}
