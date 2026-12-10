using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace SeamlessInteriors
{
    // The menu entry: the slot name is read in the prefix, since the info object belongs to the list the game is about to rebuild.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSlotHelper), nameof(Il2Cpp.SaveGameSlotHelper.DeleteSaveSlotInfo))]
    public class DeleteModDataWithSaveSlotPatch
    {
        private static string s_DeletedSaveName;

        public static void Prefix(Il2Cpp.SaveSlotInfo __0)
        {
            s_DeletedSaveName = null;
            try { if (__0 != null) s_DeletedSaveName = __0.m_SaveSlotName; }
            catch (System.Exception exception)
            {
                if (SeamlessInteriorsMod.s_DebugBounds)
                    ModLogger.Info($"[SAVE-DELETE] The name of the deleted slot could not be read: {exception.Message}");
            }
        }

        public static void Postfix()
        {
            string name = s_DeletedSaveName;
            s_DeletedSaveName = null;

            try { SeamlessInteriorsMod.OnGameDeletedSave(name, "the player deleted the save slot"); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] Error", exception); }
        }
    }

    // The backstop: when the save list is rebuilt, the game is asked which of the saves the data directory still speaks for actually exist.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSlotHelper), nameof(Il2Cpp.SaveGameSlotHelper.RefreshSaveSlots))]
    public class SweepDeletedSaveDataPatch
    {
        public static void Postfix()
        {
            try { SeamlessInteriorsMod.SweepDeletedSaveData("save list refreshed", false); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] Error", exception); }
        }
    }
}
