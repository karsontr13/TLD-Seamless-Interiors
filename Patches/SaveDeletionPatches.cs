using HarmonyLib;
using Il2Cpp;
using MelonLoader;

namespace SeamlessInteriors
{
    // "The player deleted a save": the three places the game says it; all are postfixes so the mod's files go only after the game's own deletion has run, and the removal is idempotent.

    // THE FILES THEMSELVES. Whatever route the player took through the menus, this is
    // where the game erases a slot, and it names the slot it is erasing.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.DeleteSaveFiles))]
    public class DeleteModDataWithSaveFilesPatch
    {
        public static void Postfix(string __0)
        {
            try { SeamlessInteriorsMod.OnGameDeletedSave(__0, "the game deleted the save files"); }
            catch (System.Exception exception) { ModLogger.Warning($"[SAVE-DELETE] Error: {exception.Message}"); }
        }
    }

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
            catch (System.Exception exception) { ModLogger.Warning($"[SAVE-DELETE] Error: {exception.Message}"); }
        }
    }

    // The backstop: when the save list is rebuilt, the game is asked which of the saves the data directory still speaks for actually exist.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSlotHelper), nameof(Il2Cpp.SaveGameSlotHelper.RefreshSaveSlots))]
    public class SweepDeletedSaveDataPatch
    {
        public static void Postfix()
        {
            try { SeamlessInteriorsMod.SweepDeletedSaveData("save list refreshed", false); }
            catch (System.Exception exception) { ModLogger.Warning($"[SAVE-DELETE] Error: {exception.Message}"); }
        }
    }
}
