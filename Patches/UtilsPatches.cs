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

    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.SetAmbientLightScaled))]
    public class BlockExteriorAmbientScaledWhileInsidePatch
    {
        public static bool Prefix()
        {
            if (ClonedInteriorLightingGuard.IsOwnerWriting || ClonedInteriorLightingGuard.IsExteriorSampling) return true;
            return !ClonedInteriorLightingGuard.OwnerAmbientEstablished;
        }
    }

    // The customization outline and hover blocks replace the interior probe block (InteriorProbes.cs).
    // SafehouseManager's ApplyOutline/OnHover helpers have no callers (inlined); this is where they land.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.ApplyPropertyBlockToRenderers))]
    public class ProbeAfterPropertyBlockPatch
    {
        public static void Postfix(Il2CppSystem.Collections.Generic.List<Renderer> renderers)
        {
            try { SeamlessInteriorsMod.ReapplyInteriorProbes(renderers); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERIOR-PROBES] ApplyPropertyBlockToRenderers postfix", exception); }
        }
    }

    // Wildlife and anything else asking whether a position is on screen: Utils.PositionIsOnscreen is asked about (pos + ParkOffset) with the real camera, which is the same as asking the stand-in eye about pos.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.PositionIsOnscreen), new System.Type[] { typeof(Vector3), typeof(float) })]
    public class ParkedCullEyePositionOnScreenPatch
    {
        public static void Prefix(ref Vector3 pos)
        {
            if (!SeamlessInteriorsMod.ParkedCullEyeInForce) return;
            pos += SeamlessInteriorsMod.ParkedCullEyeOffset;
        }
    }
}
