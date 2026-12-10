using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.SetAmbientLight))]
    public class BlockExteriorAmbientWhileInsidePatch
    {
        // The outdoor ambient is sampled here, since in a region the outdoors asks through this method every frame and nothing calls TodAmbientLight.
        public static bool Prefix(out bool __state)
        {
            __state = false;
            if (ClonedInteriorLightingGuard.IsOwnerWriting || ClonedInteriorLightingGuard.IsExteriorSampling) return true;
            if (!ClonedInteriorLightingGuard.OwnerAmbientEstablished) return true;
            __state = ClonedInteriorLightingGuard.BeginExteriorSample();
            return __state;
        }

        public static void Postfix(bool __state)
        {
            if (__state) ClonedInteriorLightingGuard.EndExteriorSample();
        }
    }
}
