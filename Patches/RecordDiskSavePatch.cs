using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The game's save reached the disk: note the slot's timestamp for VanillaReturn.cs.
    [HarmonyLib.HarmonyPatch(typeof(SaveGameSystem), nameof(SaveGameSystem.OnSaveCompleted))]
    public class RecordDiskSavePatch
    {
        public static void Postfix(string name)
        {
            try
            {
                if (!string.IsNullOrEmpty(name) && name == SaveGameSystem.m_CurrentSaveName)
                    VanillaReturn.RecordSiDiskSave(name);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-COMMIT] Recording the disk save failed", exception); }
        }
    }
}
