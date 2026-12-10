using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Prune dangling entries from GearManager.m_Gear before it serializes, as FixPlaceableManagerSerializeInventoryPatch does for placeables (see GearLeak.cs).
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GearManager), nameof(Il2Cpp.GearManager.Serialize))]
    public class PruneDeadGearBeforeSerializePatch
    {
        public static void Prefix()
        {
            GearLeak.PruneDeadGearManagerEntries();
            GearLeak.KeepCloneGearOutOfGameSave();
        }

        // Always, even when the write throws: the room's items go back on the game's list.
        public static System.Exception Finalizer(System.Exception __exception)
        {
            GearLeak.PutCloneGearBack();
            return __exception;
        }
    }
}
