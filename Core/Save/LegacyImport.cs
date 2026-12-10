using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class LegacyImport
    {
        // Backwards compatibility with pre-mod saves: a transcoder from the vanilla SceneSaveGameFormat into the mod's own data (same coordinate system), done once per building per save and recorded by a marker.

        // Marker: written once the import has been decided, whatever the outcome.
        // Its existence alone stops the import from ever being attempted again.
        private static string GetLegacyMarkerEntryName(SeamlessInteriorInstance instance)
        {
            return SaveData.GetInstanceEntryName(instance, "_legacy.json");
        }

        // The untouched vanilla blob, kept next to the marker so nothing is ever lost
        // and the import can be re-checked by hand.
        private static string GetLegacyBackupEntryName(SeamlessInteriorInstance instance)
        {
            return SaveData.GetInstanceEntryName(instance, "_legacy_backup.json");
        }

        // Probe: only decides whether there is anything to import (cheap, during Run()); finalAttempt settles an unresolved building at hydration time.
        public static void ProbeLegacySave(SeamlessInteriorInstance instance, bool finalAttempt = false)
        {
            if (instance == null || instance.MasterInterior == null) return;

            instance.LegacyImport = LegacyImportState.NotNeeded;

            // Left Unknown rather than NotNeeded when the feature is off, so switching it
            // on later still gives this building a chance to be probed.
            if (!SeamlessInteriorsMod.IsLegacySaveImportEnabled)
            {
                instance.LegacyImport = LegacyImportState.Unknown;
                return;
            }

            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName)) return;

            // 1) Already decided for this building in this save, with one exception (see ShouldHonourMarker).
            string markerPath = GetLegacyMarkerEntryName(instance);
            if (markerPath == null) return;
            if (ModServices.Saves.Exists(markerPath))
            {
                if (ShouldHonourMarker(instance, markerPath)) return;
                TryDelete(markerPath);
            }

            // Played without the mod after "Prepare the save for uninstall": the game's record is the truth
            // now, under the key the export wrote (VanillaReturn.cs).
            string reimportKey, reimportRaw;
            if (VanillaReturn.TryTakeReimportKey(instance, out reimportKey) && TryLoadSlotString(saveName, reimportKey, false, out reimportRaw))
            {
                instance.LegacySource = LegacySourceKind.Name;
                instance.LegacySourceId = reimportKey;
                instance.LegacyRawBlob = reimportRaw;
                instance.LegacyImport = LegacyImportState.Pending;
                ModLogger.Info($"[UNINSTALL] {instance.Config.ResolvedInstanceId}: reading back the game's record '{reimportKey}' from the time without the mod.");
                return;
            }

            // 2) The mod already owns this save's data for this building - it has been
            //    played with the mod at least once, so there is nothing legacy about it.
            string gearPath = RoomGearSave.GetInactiveSceneGearEntryName(instance);
            if (gearPath != null && ModServices.Saves.Exists(gearPath))
            {
                WriteLegacyMarker(instance, "mod-data-exists", null, 0, 0, 0, 0);
                return;
            }

            // 3) Brand new game: no history to inherit yet; deliberately not written to disk because it is true only for this moment.
            if (IsBrandNewGame())
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: the game is still new (<0.05h), there is no history to inherit - the decision is NOT written to disk and will be asked again on the next region load.");
                return;
            }

            // 4) Does the save contain this interior? A building never entered has no entry, and the normal first-time loot roll applies.
            bool ambiguous;
            if (!ResolveLegacySource(instance, out ambiguous))
            {
                if (ambiguous && !finalAttempt)
                {
                    // Buildings are probed in config order, so a sibling sharing this scene may not have claimed its key yet; no marker is written and the question is asked again at hydration.
                    instance.LegacyImport = LegacyImportState.Unknown;
                    return;
                }

                if (ambiguous)
                {
                    ModLogger.Warning($"[LEGACY] {instance.Config.ResolvedInstanceId}: more than one building shares the '{instance.Config.InteriorSceneBaseName}' scene and this building could not be bound to any save key. SKIPPING so data is not imported into the wrong building. (Press F6 to list the keys in the save, then set LegacySceneKeyOverride in the config.)");
                    WriteLegacyMarker(instance, "ambiguous", null, 0, 0, 0, 0);
                    return;
                }

                WriteLegacyMarker(instance, "never-visited", null, 0, 0, 0, 0);
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: this building is not in the old save (never entered), the normal first loot flow will run.");
                return;
            }

            instance.LegacyImport = LegacyImportState.Pending;

            ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: old (pre-mod) save data found (source={instance.LegacySource}, id={instance.LegacySourceId}). It will be imported when the player comes near.");
        }

        public static bool IsLegacyImportPending(SeamlessInteriorInstance instance)
        {
            return instance != null && instance.LegacyImport == LegacyImportState.Pending;
        }

        // Under about three minutes of played time means a brand new game; the same threshold CheckNewGameLootLock uses.
        private static bool IsBrandNewGame()
        {
            try
            {
                var timeOfDay = GameManager.GetTimeOfDayComponent();
                return timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] IsBrandNewGame failed", exception); return false; }
        }

        // Is an existing marker still an answer? Yes, except a "new-game" marker, which is honoured only while the game really is still new.
        private static bool ShouldHonourMarker(SeamlessInteriorInstance instance, string markerPath)
        {
            string result = ReadLegacyMarkerResult(markerPath);

            if (result == "new-game" && !IsBrandNewGame())
            {
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: a 'new game' marker was found but the game is no longer new - deleting the marker, the old save will be checked again.");
                return false;
            }

            // Older builds gave up on shared scenes too early; asked again while the mod owns no data here.
            if (result == "ambiguous" && !ModServices.Saves.Exists(RoomGearSave.GetInactiveSceneGearEntryName(instance)))
            {
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: an old 'ambiguous' verdict is checked again.");
                return false;
            }

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: the decision has already been made (marker='{result ?? "?"}'), skipping the import.");
            return true;
        }

        // The marker is the mod's own one-line JSON, so the value is pulled out by hand
        // rather than deserialized - a malformed file must not throw inside Run().
        private static string ReadLegacyMarkerResult(string markerPath)
        {
            try { return SaveText.ExtractString(ModServices.Saves.Read(markerPath), "\"result\":\"", "\""); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] ReadLegacyMarkerResult failed", exception); return null; }
        }

        // For the F6 dump: the marker's verdict.
        internal static string DescribeLegacyMarker(SeamlessInteriorInstance instance)
        {
            string entryName = GetLegacyMarkerEntryName(instance);
            if (!ModServices.Saves.Exists(entryName)) return "(none)";
            return $"'{ReadLegacyMarkerResult(entryName) ?? "?"}'";
        }

        // Source resolution: several buildings can share one interior scene, so the instanced scene key (door GUID) is tried first and the plain scene name only when exactly one building uses it.
        private static bool ResolveLegacySource(SeamlessInteriorInstance instance, out bool ambiguous)
        {
            ambiguous = false;
            string saveName = SaveGameSystem.m_CurrentSaveName;
            string raw;

            // 0) Manual override from the config always wins.
            string over = instance.Config.LegacySceneKeyOverride;
            if (!string.IsNullOrEmpty(over) && TryLoadSlotString(saveName, over, false, out raw))
            {
                instance.LegacySource = LegacySourceKind.Name;
                instance.LegacySourceId = over;
                instance.LegacyRawBlob = raw;
                return true;
            }

            string baseName = instance.Config.InteriorSceneBaseName;

            // 1) The entrance door's GUID: the game stores an instanced scene under "<SceneName>_<door GUID>"; the plain key is tried first, the guid lookup second.
            string doorGuid = FindLegacyDoorGuid(instance);
            if (!string.IsNullOrEmpty(doorGuid))
            {
                string instancedKey = baseName + "_" + doorGuid;

                if (TryLoadSlotString(saveName, instancedKey, false, out raw))
                {
                    instance.LegacySource = LegacySourceKind.Name;
                    instance.LegacySourceId = instancedKey;
                    instance.LegacyRawBlob = raw;
                    return true;
                }

                if (TryLoadSlotString(saveName, doorGuid, true, out raw))
                {
                    instance.LegacySource = LegacySourceKind.Guid;
                    instance.LegacySourceId = doorGuid;
                    instance.LegacyRawBlob = raw;
                    return true;
                }
            }

            // 2) Last unclaimed instanced key: when exactly one key and one building are left over, the pairing is forced.
            string leftover = FindLastUnclaimedInstancedKey(instance, baseName);
            if (leftover != null && TryLoadSlotString(saveName, leftover, false, out raw))
            {
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: door GUID not found, matched the one remaining key '{leftover}'.");
                instance.LegacySource = LegacySourceKind.Name;
                instance.LegacySourceId = leftover;
                instance.LegacyRawBlob = raw;
                return true;
            }

            // 3) Shared scene: the index and the region save name this building's key (Milton layouts).
            if (CountInstancesSharingScene(instance) > 1)
            {
                bool absent;
                string key = IndexedLegacyKey(instance, saveName, out absent);
                if (absent) return false;
                if (key != null && !LegacyKeyClaimedByOther(instance, key))
                {
                    // A known key missing from the save: the building was never entered.
                    if (!TryLoadSlotString(saveName, key, false, out raw)) return false;
                    instance.LegacySource = LegacySourceKind.Name;
                    instance.LegacySourceId = key;
                    instance.LegacyRawBlob = raw;
                    return true;
                }
                ambiguous = true;
                return false;
            }

            if (TryLoadSlotString(saveName, baseName, false, out raw))
            {
                instance.LegacySource = LegacySourceKind.Name;
                instance.LegacySourceId = baseName;
                instance.LegacyRawBlob = raw;
                return true;
            }

            return false;
        }

        // When exactly one instanced key and one building are left unpaired that pairing is the only one possible; null in every other case.
        private static string FindLastUnclaimedInstancedKey(SeamlessInteriorInstance instance, string baseName)
        {
            if (string.IsNullOrEmpty(baseName)) return null;

            Il2CppSystem.Collections.Generic.List<string> keys;
            try { keys = SaveGameSlots.GetSceneKeysForCurrentSaveSlot(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] FindLastUnclaimedInstancedKey failed", exception); return null; }
            if (keys == null) return null;

            string prefix = baseName + "_";

            // Keys this scene owns, minus the ones other buildings already took.
            var unclaimed = new List<string>();
            for (int index = 0; index < keys.Count; index++)
            {
                string key = keys[index];
                if (string.IsNullOrEmpty(key) || !key.StartsWith(prefix, System.StringComparison.Ordinal)) continue;

                bool taken = false;
                foreach (var other in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    if (other == instance) continue;
                    if (other.LegacySourceId == key) { taken = true; break; }

                    // A sibling resolved by the dedicated guid lookup stores the bare
                    // guid, so compare against the key's guid part too.
                    if (other.LegacySource == LegacySourceKind.Guid
                        && !string.IsNullOrEmpty(other.LegacySourceId)
                        && key.EndsWith("_" + other.LegacySourceId, System.StringComparison.Ordinal))
                    {
                        taken = true;
                        break;
                    }
                }

                if (!taken) unclaimed.Add(key);
            }

            if (unclaimed.Count != 1) return null;

            // And exactly one building still has to be paired: this one.
            int unresolvedSiblings = 0;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (config.ExteriorSceneName != instance.Config.ExteriorSceneName) continue;
                if (config.InteriorSceneBaseName != baseName) continue;
                if (config.ResolvedInstanceId == instance.Config.ResolvedInstanceId) continue;

                SeamlessInteriorInstance other;
                if (!ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out other) || other == null)
                {
                    unresolvedSiblings++;
                    continue;
                }

                // Still Unknown means it has not been probed yet - its claim is unknown,
                // so nothing can be concluded from what is left over.
                if (other.LegacyImport == LegacyImportState.Unknown) unresolvedSiblings++;
                else if (other.LegacySource == LegacySourceKind.None
                         && other.LegacyImport == LegacyImportState.NotNeeded) { /* settled: never visited */ }
                else if (string.IsNullOrEmpty(other.LegacySourceId)) unresolvedSiblings++;
            }

            return unresolvedSiblings == 0 ? unclaimed[0] : null;
        }

        // The vanilla key of this building's door in this save's town layout; absent when the layout lacks it.
        // Null when the index or the region save cannot tell for sure.
        private static string IndexedLegacyKey(SeamlessInteriorInstance instance, string saveName, out bool absent)
        {
            absent = false;
            try
            {
                var facts = VanillaIndex.FindVanillaFacts(instance.Config.ResolvedInstanceId);
                if (facts == null || facts.Doors.Count == 0) return null;
                var region = LegacyRegionSaveOf(saveName, facts.Region ?? instance.Config.ExteriorSceneName);
                bool guessed;
                string key = facts.KeyFor(region.Choices, region.Doors, out absent, out guessed);
                if (absent) return null;
                return guessed ? null : key;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] IndexedLegacyKey failed", exception); absent = false; return null; }
        }

        // Region records already read, so buildings sharing a scene do not each parse the whole record again.
        private static readonly Dictionary<string, RegionSave> s_LegacyRegionSaves = new Dictionary<string, RegionSave>();

        // Only a record that was found is kept; a missing one is cheap to ask for again.
        private static RegionSave LegacyRegionSaveOf(string saveName, string region)
        {
            string cacheKey = saveName + "|" + region;
            RegionSave regionSave;
            if (s_LegacyRegionSaves.TryGetValue(cacheKey, out regionSave)) return regionSave;

            long readStart = PerfProbe.Begin();
            regionSave = VanillaExport.RegionSaveOf(saveName, region, new Dictionary<string, RegionSave>());
            PerfProbe.Step("legacy-region-record", readStart);
            if (regionSave.Doors != null) s_LegacyRegionSaves[cacheKey] = regionSave;
            return regionSave;
        }

        // Reads the record behind the loading screen when a building left for later will need it.
        internal static void PrimeLegacyRegionSave(string regionSceneName)
        {
            if (!SeamlessInteriorsMod.IsLegacySaveImportEnabled) return;
            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName)) return;

            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.RunCompleted) continue;
                if (instance.Config.ExteriorSceneName != regionSceneName || CountInstancesSharingScene(instance) <= 1) continue;
                LegacyRegionSaveOf(saveName, regionSceneName);
                return;
            }
        }

        internal static void ForgetLegacyRegionSaves()
        {
            s_LegacyRegionSaves.Clear();
        }

        private static bool LegacyKeyClaimedByOther(SeamlessInteriorInstance instance, string key)
        {
            foreach (var other in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (other != null && other != instance && other.LegacySourceId == key) return true;
            return false;
        }

        internal static int CountInstancesSharingScene(SeamlessInteriorInstance instance)
        {
            int count = 0;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (config.ExteriorSceneName != instance.Config.ExteriorSceneName) continue;
                if (config.InteriorSceneBaseName != instance.Config.InteriorSceneBaseName) continue;
                count++;
            }
            return count;
        }

        // Finds the exterior door that would have loaded this interior in the vanilla game and returns its LoadScene GUID; doors inside a clone are skipped.
        internal static string FindLegacyDoorGuid(SeamlessInteriorInstance instance)
        {
            string wanted = instance.Config.InteriorSceneBaseName;
            if (string.IsNullOrEmpty(wanted)) return null;

            Il2CppSystem.Collections.Generic.List<LoadScene> doors = null;
            try { doors = LoadScene.m_LoadScenesList; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] Reading the game's door list failed", exception); }
            if (doors == null) return null;

            string best = null;
            float bestDistance = float.MaxValue;

            for (int index = 0; index < doors.Count; index++)
            {
                LoadScene loadScene = doors[index];
                if (loadScene == null || loadScene.gameObject == null) continue;
                if (loadScene.m_SceneToLoad != wanted) continue;
                if (string.IsNullOrEmpty(loadScene.m_GUID)) continue;

                // A door that already lives inside a clone is the mod's own copy of the
                // interior-side door; it never addressed a vanilla scene save.
                if (ModServices.InteriorRegistry.IsUnderAnyMasterInterior(loadScene.transform)) continue;

                float distance = Vector3.Distance(loadScene.transform.position, instance.Config.FallbackPosition);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = loadScene.m_GUID;
                }
            }

            // A door more than 60m from the building's own position is somebody else's.
            if (best != null && bestDistance > 60f) return null;
            return best;
        }

        // Reads one entry out of the current save slot as a raw string; scene data is stored as a JSON string or as the object itself depending on version, so both are tried.
        internal static bool TryLoadSlotString(string saveName, string slotKey, bool byGuid, out string raw)
        {
            raw = null;
            if (string.IsNullOrEmpty(saveName) || string.IsNullOrEmpty(slotKey)) return false;

            try
            {
                string asString;
                bool succeeded = byGuid
                    ? SaveGameSlots.TryLoadDataFromSlotUsingGuid<string>(saveName, slotKey, out asString)
                    : SaveGameSlots.TryLoadDataFromSlot<string>(saveName, slotKey, out asString);

                // The result is only trusted when it looks like scene save data.
                if (succeeded && LooksLikeSceneSave(asString))
                {
                    raw = asString;
                    return true;
                }
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LEGACY] Slot read (string) failed: id={slotKey} byGuid={byGuid} - {exception.Message}");
            }

            // Fallback: the entry is stored as the object, not as text.
            try
            {
                SceneSaveGameFormat asObject;
                bool succeeded = byGuid
                    ? SaveGameSlots.TryLoadDataFromSlotUsingGuid<SceneSaveGameFormat>(saveName, slotKey, out asObject)
                    : SaveGameSlots.TryLoadDataFromSlot<SceneSaveGameFormat>(saveName, slotKey, out asObject);

                if (succeeded && asObject != null)
                {
                    raw = Utils.SerializeObject(asObject);
                    return !string.IsNullOrEmpty(raw);
                }
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LEGACY] Slot read (object) failed: id={slotKey} byGuid={byGuid} - {exception.Message}");
            }

            return false;
        }

        // A scene save is a JSON object carrying the SceneSaveGameFormat fields; deliberately loose across game versions but strict enough to reject other values.
        private static bool LooksLikeSceneSave(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;

            int index = 0;
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            if (index >= text.Length || text[index] != '{') return false;

            return text.IndexOf("\"m_", System.StringComparison.Ordinal) >= 0;
        }

        private static bool TryReadLegacyBlob(SeamlessInteriorInstance instance, out string raw)
        {
            // The probe already read it; re-reading would parse the same data twice.
            raw = instance.LegacyRawBlob;
            if (!string.IsNullOrEmpty(raw)) return true;

            if (instance.LegacySource == LegacySourceKind.None || string.IsNullOrEmpty(instance.LegacySourceId))
                return false;

            return TryLoadSlotString(
                SaveGameSystem.m_CurrentSaveName,
                instance.LegacySourceId,
                instance.LegacySource == LegacySourceKind.Guid,
                out raw);
        }

        // Transcode: vanilla scene save to the mod's own data, spread over frames inside the hydration coroutine.
        public static IEnumerator TranscodeLegacySaveRoutine(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null)
            {
                if (instance != null) instance.LegacyImport = LegacyImportState.Failed;
                yield break;
            }

            string instanceId = instance.Config.ResolvedInstanceId;

            string raw = null;
            bool read = false;
            try { read = TryReadLegacyBlob(instance, out raw); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: the save could not be read", exception); }

            if (!read || string.IsNullOrEmpty(raw))
            {
                FailLegacyImport(instance, "read-failed", "data was found but could not be read");
                yield break;
            }

            // Keep the untouched original beside the mod's own data, in case the transcode goes wrong.
            ModServices.Saves.Write(GetLegacyBackupEntryName(instance), raw);

            yield return null;

            SceneSaveGameFormat saveFormat = null;
            try { saveFormat = Utils.DeserializeObject<SceneSaveGameFormat>(raw); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: SceneSaveGameFormat could not be parsed", exception); }

            if (saveFormat == null)
            {
                FailLegacyImport(instance, "parse-failed", "SceneSaveGameFormat could not be parsed");
                yield break;
            }

            // The blob can be hundreds of KB and it has been backed up to disk and parsed
            // into fmt; both the local and the cached reference go now.
            raw = null;
            instance.LegacyRawBlob = null;

            int gearCount = 0, containerCount = 0, stateCount = 0, placeableCount = 0;

            // 1. Placed furniture and decorations come first, since containers are addressed by their moved position and crafted containers do not exist in the template.
            IEnumerator placeRoutine = LegacyTranscoder.ApplyLegacyPlaceablesRoutine(instance, saveFormat, count => placeableCount = count);
            while (placeRoutine.MoveNext()) yield return placeRoutine.Current;

            if (instance.MasterInterior == null)
            {
                instance.LegacyImport = LegacyImportState.Failed;
                yield break;
            }

            // Create the player's own furniture right now, for the same reason: a crafted
            // container has to EXIST before the container pass can find it.
            try { RoomPlaceableSave.RestoreSpawnedPlaceables(instance); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: placed-object creation error", exception); }

            // Curing box contents and framed photos sit in their own lists of the old save.
            try { DecorationState.TranscodeDecorationStates(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: curing box/photo transfer error", exception); }
            yield return null;

            // ─── 2. Container contents ───
            try { containerCount = LegacyTranscoder.TranscodeContainers(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: container import error", exception); }
            yield return null;

            // ─── 3. Loose gear ───
            try { gearCount = LegacyTranscoder.TranscodeGear(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: gear import error", exception); }
            yield return null;

            // ─── 4. Broken / harvested / opened objects ───
            try { stateCount = LegacyTranscoder.TranscodeInteractiveStates(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: interaction state import error", exception); }
            yield return null;

            // ─── 5. Safehouse "clear junk" flag ───
            try { LegacyTranscoder.TranscodeJunk(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: junk state import error", exception); }

            // ─── 6. Fires still burning in the old save ───
            try { LegacyTranscoder.TranscodeFires(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {instanceId}: fire import error", exception); }

            WriteLegacyMarker(instance, "imported", instance.LegacySourceId,
                              gearCount, containerCount, stateCount, placeableCount);
            instance.LegacyImport = LegacyImportState.Done;

            ModLogger.Info($"[LEGACY] {instanceId}: old save imported - {gearCount} items, {containerCount} containers, {stateCount} interaction states, {placeableCount} placed objects.");
        }

        // The import was promised but could not be delivered: the "loot already generated" flag is cleared again so the next region load rolls the building's loot normally.
        private static void FailLegacyImport(SeamlessInteriorInstance instance, string result, string why)
        {
            string instanceId = instance.Config.ResolvedInstanceId;

            ModLogger.Warning($"[LEGACY] {instanceId}: {why}. Import canceled.");
            ModLogger.Warning($"[LEGACY] {instanceId}: this building may show too much loot this session; it will return to the normal loot flow on the next region load. It is tried again on a new save of this game.");

            Spawning.SetLootGenerated(instance.Config, false);

            WriteLegacyMarker(instance, result, instance.LegacySourceId, 0, 0, 0, 0);
            instance.LegacyImport = LegacyImportState.Failed;
            instance.LegacyRawBlob = null;
        }

        // ─── Marker ────────────────────────────────────────────────────────────
        private static void WriteLegacyMarker(SeamlessInteriorInstance instance, string result, string sourceId,
                                              int gear, int containers, int states, int placeables)
        {
            string json =
                $"{{\"v\":1,\"result\":\"{SaveText.EscapeJson(result)}\",\"source\":\"{SaveText.EscapeJson(sourceId ?? "")}\"," +
                $"\"gear\":{gear},\"containers\":{containers},\"states\":{states},\"placeables\":{placeables}}}";

            ModServices.Saves.Write(GetLegacyMarkerEntryName(instance), json);
        }

        // Called by CheckNewGameLootLock: a brand new game must not inherit the previous
        // run's import markers.
        public static void ClearLegacyImportFiles(SeamlessInteriorInstance instance)
        {
            TryDelete(GetLegacyMarkerEntryName(instance));
            TryDelete(GetLegacyBackupEntryName(instance));
            instance.LegacyImport = LegacyImportState.Unknown;
            instance.LegacySource = LegacySourceKind.None;
            instance.LegacySourceId = null;
            instance.LegacyRawBlob = null;
        }

        private static void TryDelete(string entryName)
        {
            ModServices.Saves.Delete(entryName);
        }

        // Aggregate lists are either arrays of objects or arrays of serialized strings; a string element is unwrapped so the caller sees the object text.
        internal static string UnwrapJsonStringElement(string element)
        {
            if (string.IsNullOrEmpty(element) || element[0] != '"') return element;

            int end = SaveText.FindClosingQuote(element, 1);
            if (end < 0) return element;

            return SaveText.UnescapeJson(element.Substring(1, end - 1));
        }
    }
}
