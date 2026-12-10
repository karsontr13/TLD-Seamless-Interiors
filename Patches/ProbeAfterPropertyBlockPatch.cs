using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The customization outline and hover blocks replace the interior probe block (InteriorProbes.cs).
    // SafehouseManager's ApplyOutline/OnHover helpers have no callers (inlined); this is where they land.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Utils), nameof(Il2Cpp.Utils.ApplyPropertyBlockToRenderers))]
    public class ProbeAfterPropertyBlockPatch
    {
        public static void Postfix(Il2CppSystem.Collections.Generic.List<Renderer> renderers)
        {
            try { InteriorProbes.ReapplyInteriorProbes(renderers); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERIOR-PROBES] ApplyPropertyBlockToRenderers postfix", exception); }
        }
    }
}
