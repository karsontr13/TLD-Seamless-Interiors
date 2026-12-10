using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Writes the mod's own save data alongside the game's scene data.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.SaveGameSystem), nameof(Il2Cpp.SaveGameSystem.SaveSceneData))]
    public class SavePlaceablePositionsPatch
    {
        // __0 is the SlotData the game is about to write to disk; the identity tag goes into it before the mod's own files are written.
        public static void Postfix(Il2Cpp.SlotData __0)
        {
            // The whole write is one synchronous block in the middle of a frame, so the
            // step timings say which part of it the player feels.
            long savePerf = PerfProbe.Begin();
            ModServices.SceneScan.Begin();
            try
            {
                // Which playthrough this save belongs to (see SaveIdentity.cs).
                SaveIdentity.StampSaveIdentity(__0);

                // Which interior the player is currently in.
                SaveData.SavePlayerInsideState();

                long perf = PerfProbe.Begin();
                // Placed-object positions for every building.
                RoomPlaceableSave.SaveAllPlaceablePositions();
                PerfProbe.End(PerfSection.SavePlaceables, perf);

                perf = PerfProbe.Begin();
                // Loose GearItems sitting in deactivated clone scenes.
                RoomGearSave.SaveAllInactiveSceneGearItems();
                PerfProbe.End(PerfSection.SaveGear, perf);

                perf = PerfProbe.Begin();
                // Container contents inside clone scenes.
                RoomContainerSave.SaveAllContainerData();
                PerfProbe.End(PerfSection.SaveContainers, perf);

                perf = PerfProbe.Begin();
                // State of broken / harvested / opened objects
                // (BreakDown, Harvestable, Smashable, OpenClose, Lock).
                InteractiveState.SaveAllInteractiveStates();
                PerfProbe.End(PerfSection.SaveState, perf);

                perf = PerfProbe.Begin();
                // Safehouse "clear junk" (R) state.
                Junk.SaveAllJunkStates();
                PerfProbe.End(PerfSection.SaveJunk, perf);

                // Which windows are frosted and which have been cleaned.
                WindowFrostState.SaveAllWindowStates();

                // Each building's fires, so a building not built in a session keeps them.
                FireFiles.SaveAllFireStates();
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[PLACEABLE-SAVE] Error", exception);
            }
            finally
            {
                ModServices.SceneScan.End();
                PerfProbe.End(PerfSection.Save, savePerf);
            }
        }
    }
}
