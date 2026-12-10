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
            if (RoomPlaceableSave.IsCreatingClonePlaceable) return false;

            // 0b) A template being copied for another building of the same scene.
            if (InteriorTemplates.IsCopyingCloneTemplate) return false;

            // 1) Already part of a clone: the mod's own save files own these.
            if (ModServices.InteriorRegistry.IsUnderAnyMasterInterior(placeable.transform)) return false;

            // 2) Still sitting in a freshly loaded interior scene before the clone has adopted its roots: asks "is it a template" (IsInteriorLoadedAsCloneTemplate), not "is it named like one".
            if (InteriorQueries.IsInteriorLoadedAsCloneTemplate(VanillaView.RealSceneName(placeable.gameObject.scene)))
                return false;

            return true;
        }
    }
}
