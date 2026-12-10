using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.DisableOutlinePropertyBlock))]
    public class ProbeAfterOutlineOffPatch
    {
        public static void Postfix(Il2CppSystem.Collections.Generic.List<Renderer> renderers)
        {
            try { InteriorProbes.ReapplyInteriorProbes(renderers); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERIOR-PROBES] DisableOutlinePropertyBlock postfix", exception); }
        }
    }
}
