using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using System.Collections.Generic;

namespace SeamlessInteriors
{
    // Stops cloned interiors from rolling their random loot a second time.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.RandomSpawnObject), "Start")]
    public class RandomSpawnBlockerPatch
    {
        public static bool Prefix(Il2Cpp.RandomSpawnObject __instance)
        {
            // Only RandomSpawnObjects belonging to a MasterInterior are our business.
            var instance = SeamlessInteriorsMod.FindInstanceOwning(__instance.transform);
            if (instance == null) return true;

            // Loot was already generated for this save: drop the spawner (a safety net, since PerformInitialLootRoll already destroys the RandomSpawnObject components).
            if (SeamlessInteriorsMod.IsLootGenerated(instance.Config))
            {
                UnityEngine.Object.Destroy(__instance.gameObject);
                return false;
            }

            return true;
        }
    }

    // GUIDs of placeables that belong to cloned interiors.
    public class PlaceableFindOrCreatePatch
    {
        public static HashSet<string> s_InteriorPlaceableGuids = new HashSet<string>();
    }

    // Clone placeables are tracked by the mod's own save data, so they must never
    // enter the vanilla PlaceableManager registry (it would duplicate them).
    [HarmonyLib.HarmonyPatch(typeof(Il2CppTLD.Placement.PlaceableManager), nameof(Il2CppTLD.Placement.PlaceableManager.Add))]
    public class PreventPlaceableAutoRegisterPatch
    {
        public static bool Prefix(Il2CppTLD.Placement.Placeable placeable)
        {
            if (placeable == null) return true;

            // The test is "where is it", not "is the mod busy": only objects that live in a clone or a still-loading template scene are blocked from the placement registry.

            // 0) The mod is building one of its own objects right now: the flag is set around that single synchronous call so the game does not adopt it into the region's save.
            if (SeamlessInteriorsMod.IsCreatingClonePlaceable) return false;

            // 0b) A template being copied for another building of the same scene.
            if (SeamlessInteriorsMod.IsCopyingCloneTemplate) return false;

            // 1) Already part of a clone: the mod's own save files own these.
            if (SeamlessInteriorsMod.IsUnderAnyMasterInteriorPublic(placeable.transform)) return false;

            // 2) Still sitting in a freshly loaded interior scene before the clone has adopted its roots: asks "is it a template" (IsInteriorLoadedAsCloneTemplate), not "is it named like one".
            if (SeamlessInteriorsMod.IsInteriorLoadedAsCloneTemplate(SeamlessInteriorsMod.RealSceneName(placeable.gameObject.scene)))
                return false;

            return true;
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
                ModLogger.Warning($"[PLACEABLE-SAVE] Error: {exception.Message}");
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
            catch (System.Exception exception) { ModLogger.Warning($"[UNINSTALL] Error: {exception.Message}"); }
        }
    }

    // GearManager.Deserialize deletes every active gear item first, so it is deferred while an interior scene is being pulled in and replayed straight after; TargetMethods is used because the method is overloaded.
    [HarmonyLib.HarmonyPatch]
    public class PreventGearManagerDuplicationPatch
    {
        public static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var method in typeof(Il2Cpp.GearManager).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (method.Name == "Deserialize")
                {
                    yield return method;
                }
            }
        }

        // What was blocked, kept with its method so it can be replayed through the original MethodBase; a list, not a single slot, so a second blocked call does not overwrite the first.
        private class DeferredCall
        {
            public System.Reflection.MethodBase Method;
            public object[] Args;
        }

        private static readonly System.Collections.Generic.List<DeferredCall> s_Deferred =
            new System.Collections.Generic.List<DeferredCall>();

        public static bool HasDeferred { get { return s_Deferred.Count > 0; } }

        public static bool Prefix(System.Reflection.MethodBase __originalMethod, object[] __args)
        {
            // Blocked only while an interior scene is actually loading, since the game uses this call to restore the region's loose gear.
            if (!SeamlessInteriorsMod.IsLoadingInteriorScene) return true;

            // What is blocked is not thrown away: the payload is kept and replayed when the scene load is done.
            s_Deferred.Add(new DeferredCall { Method = __originalMethod, Args = __args });

            ModLogger.Warning($"[GEAR-DEFER] GearManager.Deserialize was blocked while an interior scene was loading; it will run again once the scene has loaded. ({__originalMethod?.Name})");
            return false;
        }

        // Called once the interior scene load window has closed, and from OnUpdate every half second whenever something is queued and no interior scene is loading.
        public static void ReplayIfDeferred()
        {
            if (s_Deferred.Count == 0) return;

            // Taken and cleared BEFORE the calls: a replay goes back through this same
            // prefix, and nothing must be able to queue itself in a loop.
            var pending = s_Deferred.ToArray();
            s_Deferred.Clear();

            foreach (var call in pending)
            {
                if (call == null || call.Method == null) continue;

                try
                {
                    call.Method.Invoke(null, call.Args);
                    ModLogger.Info($"[GEAR-DEFER] The deferred GearManager.Deserialize was executed. ({call.Method.Name})");
                }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[GEAR-DEFER] The deferred call failed: {exception.Message}");
                }
            }
        }

        // The region those payloads belong to is being torn down, so replaying them
        // would spawn the OLD region's gear into the new one.
        public static void DiscardDeferred()
        {
            if (s_Deferred.Count == 0) return;

            ModLogger.Warning($"[GEAR-DEFER] The region is changing, {s_Deferred.Count} deferred GearManager.Deserialize calls that never ran were dropped.");
            s_Deferred.Clear();
        }
    }

    // The region's loose gear holds the game's copies of room items; one with live physics
    // (the ballistic vest) must stay where it was saved (see FreezeGearPhysics).
    [HarmonyLib.HarmonyPatch]
    public class FreezeRestoredGearPhysicsPatch
    {
        public static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            return PreventGearManagerDuplicationPatch.TargetMethods();
        }

        public static void Postfix()
        {
            SeamlessInteriorsMod.FreezeRestoredGearPhysics();
        }
    }

    // Prune dangling entries from GearManager.m_Gear before it serializes, as FixPlaceableManagerSerializeInventoryPatch does for placeables (see GearLeak.cs).
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.GearManager), nameof(Il2Cpp.GearManager.Serialize))]
    public class PruneDeadGearBeforeSerializePatch
    {
        public static void Prefix()
        {
            SeamlessInteriorsMod.PruneDeadGearManagerEntries();
            SeamlessInteriorsMod.KeepCloneGearOutOfGameSave();
        }

        // Always, even when the write throws: the room's items go back on the game's list.
        public static System.Exception Finalizer(System.Exception __exception)
        {
            SeamlessInteriorsMod.PutCloneGearBack();
            return __exception;
        }
    }

    // Diagnostics: surfaces the reason the game gives for a failed save.
    [HarmonyLib.HarmonyPatch(typeof(Il2Cpp.Panel_Confirmation), nameof(Il2Cpp.Panel_Confirmation.ShowSaveGameFailedSaveNotification))]
    public class SaveFailedDiagPatch
    {
        public static void Prefix(string debugInfo)
        {
            ModLogger.Error($"[SAVE-FAILED] The game reported a save error! debugInfo: {debugInfo}");
        }
    }

    // Destroyed clone objects leave dangling entries in PlaceableManager, and
    // serializing one of those aborts the whole save. Prune them first.
    [HarmonyLib.HarmonyPatch(typeof(Il2CppTLD.Placement.PlaceableManager), nameof(Il2CppTLD.Placement.PlaceableManager.SerializeInventory))]
    public class FixPlaceableManagerSerializeInventoryPatch
    {
        public static void Prefix()
        {
            try
            {
                var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                if (dictionary == null) return;

                var toRemove = new System.Collections.Generic.List<string>();

                // Collect first, remove after: the dictionary cannot be modified
                // while it is being enumerated.
                foreach (var entry in dictionary)
                {
                    var info = entry.Value;
                    if (info == null)
                    {
                        toRemove.Add(entry.Key);
                        continue;
                    }

                    // A missing object is not always a broken entry: OnPlayer (carried furniture) and Removed (tombstones) have no scene object by design, so only entries that ought to have a live object are pruned.
                    if (info.m_State == Il2CppTLD.Placement.PlacementState.OnPlayer) continue;
                    if (info.m_State == Il2CppTLD.Placement.PlacementState.Removed) continue;

                    // No handle at all is the game's own pending record for an object that has not
                    // woken up yet (inactive region variants); only a destroyed object is dead.
                    if (ReferenceEquals(info.m_Handle, null)) continue;

                    if (info.m_Handle == null || info.m_Handle.gameObject == null)
                    {
                        toRemove.Add(entry.Key);
                    }
                }

                foreach (var key in toRemove)
                {
                    dictionary.Remove(key);
                    ModLogger.Warning($"[PLACEABLE-FIX] A dead/deleted reference was cleaned up before SerializeInventory: {key}");
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[PLACEABLE-FIX] Error: {exception.Message}");
            }

            PruneCloneEntries("before save");
        }

        // Active/Inactive entries whose object lives in a clone can only have leaked in (template copies
        // before IsCopyingCloneTemplate); saved, they switch clone furniture off. OnPlayer/Removed stay.
        public static void PruneCloneEntries(string where)
        {
            try
            {
                var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                if (dictionary == null) return;

                var toRemove = new System.Collections.Generic.List<string>();
                foreach (var entry in dictionary)
                {
                    var info = entry.Value;
                    if (info == null) continue;
                    if (info.m_State != Il2CppTLD.Placement.PlacementState.Active &&
                        info.m_State != Il2CppTLD.Placement.PlacementState.Inactive) continue;

                    var handle = info.m_Handle;
                    if (handle == null || handle.gameObject == null) continue;
                    if (SeamlessInteriorsMod.IsUnderAnyMasterInteriorPublic(handle.transform)) toRemove.Add(entry.Key);
                }

                foreach (var key in toRemove) dictionary.Remove(key);

                if (toRemove.Count > 0)
                    ModLogger.Info($"[PLACEABLE-FIX] {toRemove.Count} room placeable entries were taken off the game's placement list ({where}).");
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[PLACEABLE-FIX] Cleaning up the room entries failed: {exception.Message}");
            }
        }
    }

    // The scene placement path needs the same cleanup.
    [HarmonyLib.HarmonyPatch(typeof(Il2CppTLD.Placement.PlaceableManager), nameof(Il2CppTLD.Placement.PlaceableManager.SerializeScenePlacements))]
    public class FixPlaceableManagerSerializeScenePatch
    {
        public static void Prefix()
        {
            FixPlaceableManagerSerializeInventoryPatch.Prefix();
        }
    }
}
