using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace SeamlessInteriors
{
    // The backstop: when the save list is rebuilt, the game is asked which of the saves the data directory still speaks for actually exist.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSlotHelper), nameof(Il2Cpp.SaveGameSlotHelper.RefreshSaveSlots))]
    public class SweepDeletedSaveDataPatch
    {
        public static void Postfix()
        {
            try { SaveDeletion.SweepDeletedSaveData("save list refreshed", false); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] Error", exception); }
        }
    }
}
