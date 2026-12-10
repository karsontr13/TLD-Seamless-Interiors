using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The region's loose gear holds the game's copies of room items; one with live physics
    // (the ballistic vest) must stay where it was saved (see FreezeGearPhysics).
    [HarmonyLib.HarmonyPatch]
    public class FreezeRestoredGearPhysicsPatch
    {
        public static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            return PreventGearManagerDuplicationPatch.TargetMethods();
        }

        public static void Postfix()
        {
            GearLeak.FreezeRestoredGearPhysics();
        }
    }
}
