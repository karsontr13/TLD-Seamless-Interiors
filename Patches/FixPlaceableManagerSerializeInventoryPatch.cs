using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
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
                    var placeableInfo = entry.Value;
                    if (placeableInfo == null)
                    {
                        toRemove.Add(entry.Key);
                        continue;
                    }

                    // A missing object is not always a broken entry: OnPlayer (carried furniture) and Removed (tombstones) have no scene object by design, so only entries that ought to have a live object are pruned.
                    if (placeableInfo.m_State == Il2CppTLD.Placement.PlacementState.OnPlayer) continue;
                    if (placeableInfo.m_State == Il2CppTLD.Placement.PlacementState.Removed) continue;

                    // No handle at all is the game's own pending record for an object that has not
                    // woken up yet (inactive region variants); only a destroyed object is dead.
                    if (ReferenceEquals(placeableInfo.m_Handle, null)) continue;

                    if (placeableInfo.m_Handle == null || placeableInfo.m_Handle.gameObject == null)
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
                    var placeableInfo = entry.Value;
                    if (placeableInfo == null) continue;
                    if (placeableInfo.m_State != Il2CppTLD.Placement.PlacementState.Active &&
                        placeableInfo.m_State != Il2CppTLD.Placement.PlacementState.Inactive) continue;

                    var handle = placeableInfo.m_Handle;
                    if (handle == null || handle.gameObject == null) continue;
                    if (ModServices.InteriorRegistry.IsUnderAnyMasterInterior(handle.transform)) toRemove.Add(entry.Key);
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
}
