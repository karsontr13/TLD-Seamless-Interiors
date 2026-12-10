using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // StartCustomizing asks CanClearJunk for the "R" prompt inside the same call, so the
    // clone's state has to be in the flag before it runs.
    [HarmonyLib.HarmonyPatch(typeof(SafehouseManager), nameof(SafehouseManager.StartCustomizing))]
    public class JunkFlagOnStartCustomizingPatch
    {
        public static void Prefix()
        {
            try { Junk.OnStartCustomizing(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] StartCustomizing prefix error", exception); }
        }
    }
}
