using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // THE FILES THEMSELVES. Whatever route the player took through the menus, this is
    // where the game erases a slot, and it names the slot it is erasing.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.DeleteSaveFiles))]
    public class DeleteModDataWithSaveFilesPatch
    {
        public static void Postfix(string __0)
        {
            try { SaveDeletion.OnGameDeletedSave(__0, "the game deleted the save files"); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] Error", exception); }
        }
    }
}
