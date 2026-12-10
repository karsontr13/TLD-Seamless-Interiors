using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Log dumps that explain what an import found.
    internal static class LegacyImportDiagnostics
    {
        // F6 diagnostic: dumps the scene keys a save really contains and what the mod resolved for every building, so a mismatch can be fixed with LegacySceneKeyOverride.
        public static void DumpLegacySaveDiagnostics()
        {
            string saveName = SaveGameSystem.m_CurrentSaveName;
            ModLogger.Info($"[LEGACY-DIAG] ───── Active save: '{saveName}' ─────");

            try
            {
                var keys = SaveGameSlots.GetSceneKeysForCurrentSaveSlot();
                if (keys == null)
                {
                    ModLogger.Info("[LEGACY-DIAG] The scene key list could not be obtained (null).");
                }
                else
                {
                    ModLogger.Info($"[LEGACY-DIAG] The save holds {keys.Count} scene keys:");
                    for (int index = 0; index < keys.Count; index++)
                        ModLogger.Info($"[LEGACY-DIAG]   [{index}] {keys[index]}");
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[LEGACY-DIAG] Scene keys could not be read", exception);
            }

            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null) continue;

                string doorGuid = null;
                try { doorGuid = LegacyImport.FindLegacyDoorGuid(instance); } catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] FindLegacyDoorGuid failed", exception); }

                // The marker file holds the reason for the state, so it is printed with it.
                ModLogger.Info($"[LEGACY-DIAG] {instance.Config.ResolvedInstanceId}: scene='{instance.Config.InteriorSceneBaseName}' state={instance.LegacyImport} source={instance.LegacySource} id='{instance.LegacySourceId ?? "-"}' doorGUID='{doorGuid ?? "-"}' hydrated={instance.ContentHydrated} marker={LegacyImport.DescribeLegacyMarker(instance)}");
            }

            DumpCarriedWeightDiagnostics();
            DumpOversizedItemDiagnostics();
        }

        // Carried weight: compares the backpack listing with the carried-weight readout, showing the override flag and the decoration total.
        private static void DumpCarriedWeightDiagnostics()
        {
            try
            {
                var inv = GameManager.GetInventoryComponent();
                if (inv == null)
                {
                    ModLogger.Info("[WEIGHT-DIAG] Inventory not found.");
                    return;
                }

                float total = inv.GetTotalWeightKG().m_Units / 1e9f;
                float decoration = inv.GetTotalDecorationWeight().m_Units / 1e9f;
                float extra = inv.GetExtraWeightKG().m_Units / 1e9f;
                float overrided = inv.m_OverridedWeight.m_Units / 1e9f;

                ModLogger.Info($"[WEIGHT-DIAG] total={total:F2}kg decoration={decoration:F2}kg extra={extra:F2}kg | forceOverride={inv.m_ForceOverrideWeight} overrideValue={overrided:F2}kg");

                if (inv.m_ForceOverrideWeight)
                {
                    ModLogger.Warning("[WEIGHT-DIAG] The weight override is ON - the HUD is showing a fixed value, not the real load.");
                }

                // How many of the player's carried decorations the placement registry still knows about.
                int onPlayer = 0;
                var dictionary = Il2CppTLD.Placement.PlaceableManager.s_Placeables;
                if (dictionary != null)
                {
                    foreach (var pair in dictionary)
                    {
                        if (pair.Value != null && pair.Value.m_State == Il2CppTLD.Placement.PlacementState.OnPlayer)
                            onPlayer++;
                    }
                }
                ModLogger.Info($"[WEIGHT-DIAG] Recorded placeable items carried by the player: {onPlayer}");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[WEIGHT-DIAG] Could not be read", exception);
            }
        }

        // Oversized items: reports anything in the player's building whose world scale is far from its prefab's.
        private static void DumpOversizedItemDiagnostics()
        {
            var instance = Interactivity.GetInstancePlayerIsIn();
            if (instance == null || instance.MasterInterior == null)
            {
                ModLogger.Info("[SCALE-DIAG] The player is not inside a clone scene, scan skipped.");
                return;
            }

            Transform interiorTransform = instance.MasterInterior.transform;
            int checked_ = 0, odd = 0;

            foreach (var gear in ModServices.InteriorScan.Gear(instance.MasterInterior))
            {
                if (gear == null || gear.gameObject == null) continue;

                // Items inside a container are scaled by the game to fit and are not reported.
                if (RoomGearSave.IsInsideContainer(gear.transform, interiorTransform)) continue;

                checked_++;

                Vector3 scale = gear.transform.lossyScale;
                float maximum = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                float minimum = Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));

                // 1.35 catches a real problem while ignoring the clone's own
                // ScaleAdjustment, which is a few percent.
                if (maximum <= 1.35f && minimum >= 0.65f) continue;

                odd++;
                if (odd <= 15)
                {
                    string parent = gear.transform.parent != null ? gear.transform.parent.name : "ROOT";
                    ModLogger.Info($"[SCALE-DIAG] '{gear.gameObject.name}' local={gear.transform.localScale} world={scale} parent='{parent}'");
                }
            }

            ModLogger.Info($"[SCALE-DIAG] {instance.Config.ResolvedInstanceId}: {checked_} items scanned, {odd} of them have a broken scale.");

            DumpMissingObjectDiagnostics(instance);
        }

        // Why is something not on screen? Separates a switched-off GameObject (and who switched it off), a switched-on object with every renderer off, and neither.
        private static void DumpMissingObjectDiagnostics(SeamlessInteriorInstance instance)
        {
            int inactive = 0, invisible = 0, fine = 0;

            // Counted separately: dark scene furniture is usually correct (broken down or cleared as junk), but a dark object the player put there is a bug and is listed.
            int offTemplate = 0, offSpawned = 0, offBrokenDown = 0;
            int shown = 0;

            foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null) continue;

                bool isOff = !placeable.gameObject.activeSelf;

                int renderers = 0, enabledRenderers = 0;
                foreach (var renderer in ModServices.InteriorScan.Renderers(placeable.gameObject))
                {
                    if (renderer == null) continue;
                    renderers++;
                    if (renderer.enabled) enabledRenderers++;
                }

                bool isDark = !isOff && renderers > 0 && enabledRenderers == 0;

                if (!isOff && !isDark) { fine++; continue; }
                if (isOff) inactive++; else invisible++;

                string guid = placeable.m_Guid ?? "";
                bool spawned = instance.SpawnedPlaceableGuids.Contains(guid);

                // Did the game itself hide this because the player broke it down?
                bool brokenDown = false;
                try
                {
                    var breakDown = placeable.gameObject.GetComponent<Il2Cpp.BreakDown>();
                    if (breakDown != null)
                    {
                        string serialized = breakDown.Serialize();
                        brokenDown = !string.IsNullOrEmpty(serialized)
                                     && serialized.IndexOf("\"m_HasBeenBrokenDown\":true", System.StringComparison.Ordinal) >= 0;
                    }
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] Reading whether the object was broken down failed", exception); }

                if (isOff)
                {
                    if (spawned) offSpawned++;
                    else if (brokenDown) offBrokenDown++;
                    else offTemplate++;
                }

                // Only the player's own objects are worth printing one by one.
                if (!spawned && !isDark) continue;
                if (shown >= 20) continue;
                shown++;

                string why;
                if (instance.LegacyRemovedGuids.Contains(guid))
                    why = "switched off by the import because the old save says 'removed'";
                else if (spawned)
                    why = "OBJECT PLACED BY THE PLAYER - should not be off";
                else if (brokenDown)
                    why = "broken down by the player (BreakDown), correct";
                else
                    why = "template object, what switched it off is unknown";

                ModLogger.Info($"[MISSING-DIAG] {(isOff ? "KAPALI  " : "GORUNMEZ")} '{placeable.gameObject.name}' renderer={enabledRenderers}/{renderers} guid={guid} | {why}");
            }

            ModLogger.Info($"[MISSING-DIAG] {instance.Config.ResolvedInstanceId}: {inactive} disabled ({offSpawned} placed by the player, {offBrokenDown} broken down, {offTemplate} template objects with an unknown reason), {invisible} enabled but with the renderer off, {fine} fine. (disabled by the import: {instance.LegacyRemovedGuids.Count}, recorded as placed: {instance.SpawnedPlaceableGuids.Count})");

            // The outside world's objects that poke into this building.
            int hideList = instance.ResolvedExternalHiddenObjects != null ? instance.ResolvedExternalHiddenObjects.Count : 0;
            int stillVisible = 0;
            if (instance.ResolvedExternalHiddenObjects != null)
            {
                foreach (var gameObject in instance.ResolvedExternalHiddenObjects)
                    if (gameObject != null && gameObject.activeSelf) stillVisible++;
            }

            ModLogger.Info($"[MISSING-DIAG] Outside-world hide list: {hideList} objects, {stillVisible} of them are still enabled (clone open={instance.MasterInterior.activeSelf}).");
        }
    }
}
