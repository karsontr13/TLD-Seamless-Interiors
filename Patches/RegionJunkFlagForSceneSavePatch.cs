using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // A scene save writes the flag into the REGION's save, so it must see the region's own
    // value while it runs. (StopCustomizing triggers a save of its own.)
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.SaveSceneData))]
    public class RegionJunkFlagForSceneSavePatch
    {
        public static void Prefix()
        {
            try { Junk.BeforeSceneSave(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] SaveSceneData prefix error", exception); }
        }

        public static void Postfix()
        {
            try { Junk.AfterSceneSave(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] SaveSceneData postfix error", exception); }
        }
    }
}
