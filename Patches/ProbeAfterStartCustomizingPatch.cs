using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.StartCustomizing))]
    public class ProbeAfterStartCustomizingPatch
    {
        public static void Postfix()
        {
            try { InteriorProbes.ReapplyAllInteriorProbes(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[INTERIOR-PROBES] StartCustomizing postfix", exception); }
        }
    }
}
