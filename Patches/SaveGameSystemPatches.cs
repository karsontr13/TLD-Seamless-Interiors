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
            try { SeamlessInteriorsMod.BeforeSceneSave(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] SaveSceneData prefix error", exception); }
        }

        public static void Postfix()
        {
            try { SeamlessInteriorsMod.AfterSceneSave(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[JUNK] SaveSceneData postfix error", exception); }
        }
    }

    // The game's save reached the disk: note the slot's timestamp for VanillaReturn.cs.
    [HarmonyLib.HarmonyPatch(typeof(SaveGameSystem), nameof(SaveGameSystem.OnSaveCompleted))]
    public class RecordDiskSavePatch
    {
        public static void Postfix(string name)
        {
            try
            {
                if (!string.IsNullOrEmpty(name) && name == SaveGameSystem.m_CurrentSaveName)
                    SeamlessInteriorsMod.RecordSiDiskSave(name);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-COMMIT] Recording the disk save failed", exception); }
        }
    }

    // A save restored: was it played without the mod since its uninstall export?
    [HarmonyLib.HarmonyPatch(typeof(SaveGameSystem), nameof(SaveGameSystem.RestoreGame))]
    public class CheckPlayedWithoutModPatch
    {
        public static void Prefix(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name)) return;
                ModLogger.Info($"[SAVE-COMMIT] RestoreGame '{name}' (ModData ready: {SaveStore.Prepare()}).");
                SeamlessInteriorsMod.CheckPlayedWithoutSi(name);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-COMMIT] The played-without-mod check failed", exception); }
        }
    }

    // THE FILES THEMSELVES. Whatever route the player took through the menus, this is
    // where the game erases a slot, and it names the slot it is erasing.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.DeleteSaveFiles))]
    public class DeleteModDataWithSaveFilesPatch
    {
        public static void Postfix(string __0)
        {
            try { SeamlessInteriorsMod.OnGameDeletedSave(__0, "the game deleted the save files"); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DELETE] Error", exception); }
        }
    }

    // Writes the mod's own save data alongside the game's scene data.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.SaveSceneData))]
    public class SavePlaceablePositionsPatch
    {
        // __0 is the SlotData the game is about to write to disk; the identity tag goes into it before the mod's own files are written.
        public static void Postfix(Il2Cpp.SlotData __0)
        {
            // The whole write is one synchronous block in the middle of a frame, so the
            // step timings say which part of it the player feels.
            long savePerf = SeamlessInteriorsMod.PerfProbe.Begin();
            SceneScan.Begin();
            try
            {
                // Which playthrough this save belongs to (see SaveIdentity.cs).
                SeamlessInteriorsMod.StampSaveIdentity(__0);

                // Which interior the player is currently in.
                SeamlessInteriorsMod.SavePlayerInsideState();

                long perf = SeamlessInteriorsMod.PerfProbe.Begin();
                // Placed-object positions for every building.
                SeamlessInteriorsMod.SaveAllPlaceablePositions();
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.SavePlaceables, perf);

                perf = SeamlessInteriorsMod.PerfProbe.Begin();
                // Loose GearItems sitting in deactivated clone scenes.
                SeamlessInteriorsMod.SaveAllInactiveSceneGearItems();
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.SaveGear, perf);

                perf = SeamlessInteriorsMod.PerfProbe.Begin();
                // Container contents inside clone scenes.
                SeamlessInteriorsMod.SaveAllContainerData();
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.SaveContainers, perf);

                perf = SeamlessInteriorsMod.PerfProbe.Begin();
                // State of broken / harvested / opened objects
                // (BreakDown, Harvestable, Smashable, OpenClose, Lock).
                SeamlessInteriorsMod.SaveAllInteractiveStates();
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.SaveState, perf);

                perf = SeamlessInteriorsMod.PerfProbe.Begin();
                // Safehouse "clear junk" (R) state.
                SeamlessInteriorsMod.SaveAllJunkStates();
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.SaveJunk, perf);

                // Which windows are frosted and which have been cleaned.
                SeamlessInteriorsMod.SaveAllWindowStates();

                // Each building's fires, so a building not built in a session keeps them.
                SeamlessInteriorsMod.SaveAllFireStates();
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[PLACEABLE-SAVE] Error", exception);
            }
            finally
            {
                SceneScan.End();
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.Save, savePerf);
            }
        }
    }

    // "Prepare this region for uninstall" (VanillaExport.cs). Last, so the mod's own files and
    // Safehouse Customization+'s records for this save are already written.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.SaveSceneData))]
    public class VanillaExportSavePatch
    {
        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.Last)]
        public static void Postfix(Il2Cpp.SlotData __0)
        {
            try { SeamlessInteriorsMod.WriteVanillaExportIfArmed(__0); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] Error", exception); }
        }
    }
}
