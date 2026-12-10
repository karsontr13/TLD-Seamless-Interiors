using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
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
                ModLogger.ErrorOnce("[PLACEABLE-FIX] Error", exception);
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
                ModLogger.ErrorOnce("[PLACEABLE-FIX] Cleaning up the room entries failed", exception);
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
