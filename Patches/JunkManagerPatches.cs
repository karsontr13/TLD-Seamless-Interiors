using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // ClearJunk switches off every JunkTag in every loaded scene, inactive ones included; junk it had no business touching is switched back on afterwards.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.JunkManager), nameof(Il2Cpp.JunkManager.ClearJunk))]
    public class KeepClearJunkInsideOneClonePatch
    {
        public static void Prefix()
        {
            try { SeamlessInteriorsMod.BeforeGameClearJunk(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] ClearJunk prefix error", exception); }
        }

        public static void Postfix()
        {
            try { SeamlessInteriorsMod.AfterGameClearJunk(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] ClearJunk postfix error", exception); }
        }
    }
}
