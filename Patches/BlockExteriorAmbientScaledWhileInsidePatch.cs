using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.SetAmbientLightScaled))]
    public class BlockExteriorAmbientScaledWhileInsidePatch
    {
        public static bool Prefix()
        {
            if (ClonedInteriorLightingGuard.IsOwnerWriting || ClonedInteriorLightingGuard.IsExteriorSampling) return true;
            return !ClonedInteriorLightingGuard.OwnerAmbientEstablished;
        }
    }
}
