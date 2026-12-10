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
            if (SaveStore.Exists(markerPath))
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
            string gearPath = SaveData.GetInactiveSceneGearEntryName(instance);
            if (gearPath != null && SaveStore.Exists(gearPath))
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
            if (result == "ambiguous" && !SaveStore.Exists(SaveData.GetInactiveSceneGearEntryName(instance)))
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
            try { return SaveData.ExtractString(SaveStore.Read(markerPath), "\"result\":\"", "\""); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] ReadLegacyMarkerResult failed", exception); return null; }
        }

        // For the F6 dump: the marker's verdict.
        private static string DescribeLegacyMarker(SeamlessInteriorInstance instance)
        {
            string entryName = GetLegacyMarkerEntryName(instance);
            if (!SaveStore.Exists(entryName)) return "(none)";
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
                foreach (var other in InteriorRegistry.ActiveInteriors.Values)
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
            foreach (var config in SeamlessInteriorsMod.SupportedInteriors)
            {
                if (config.ExteriorSceneName != instance.Config.ExteriorSceneName) continue;
                if (config.InteriorSceneBaseName != baseName) continue;
                if (config.ResolvedInstanceId == instance.Config.ResolvedInstanceId) continue;

                SeamlessInteriorInstance other;
                if (!InteriorRegistry.ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out other) || other == null)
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

            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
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
            foreach (var other in InteriorRegistry.ActiveInteriors.Values)
                if (other != null && other != instance && other.LegacySourceId == key) return true;
            return false;
        }

        internal static int CountInstancesSharingScene(SeamlessInteriorInstance instance)
        {
            int count = 0;
            foreach (var config in SeamlessInteriorsMod.SupportedInteriors)
            {
                if (config.ExteriorSceneName != instance.Config.ExteriorSceneName) continue;
                if (config.InteriorSceneBaseName != instance.Config.InteriorSceneBaseName) continue;
                count++;
            }
            return count;
        }

        // Finds the exterior door that would have loaded this interior in the vanilla game and returns its LoadScene GUID; doors inside a clone are skipped.
        private static string FindLegacyDoorGuid(SeamlessInteriorInstance instance)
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
                if (InteriorRegistry.IsUnderAnyMasterInterior(loadScene.transform)) continue;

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
        internal static bool TryLoadSlotString(string saveName, string id, bool byGuid, out string raw)
        {
            raw = null;
            if (string.IsNullOrEmpty(saveName) || string.IsNullOrEmpty(id)) return false;

            try
            {
                string asString;
                bool succeeded = byGuid
                    ? SaveGameSlots.TryLoadDataFromSlotUsingGuid<string>(saveName, id, out asString)
                    : SaveGameSlots.TryLoadDataFromSlot<string>(saveName, id, out asString);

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
                    ModLogger.Info($"[LEGACY] Slot read (string) failed: id={id} byGuid={byGuid} - {exception.Message}");
            }

            // Fallback: the entry is stored as the object, not as text.
            try
            {
                SceneSaveGameFormat asObject;
                bool succeeded = byGuid
                    ? SaveGameSlots.TryLoadDataFromSlotUsingGuid<SceneSaveGameFormat>(saveName, id, out asObject)
                    : SaveGameSlots.TryLoadDataFromSlot<SceneSaveGameFormat>(saveName, id, out asObject);

                if (succeeded && asObject != null)
                {
                    raw = Utils.SerializeObject(asObject);
                    return !string.IsNullOrEmpty(raw);
                }
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LEGACY] Slot read (object) failed: id={id} byGuid={byGuid} - {exception.Message}");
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

            string id = instance.Config.ResolvedInstanceId;

            string raw = null;
            bool read = false;
            try { read = TryReadLegacyBlob(instance, out raw); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: the save could not be read", exception); }

            if (!read || string.IsNullOrEmpty(raw))
            {
                FailLegacyImport(instance, "read-failed", "data was found but could not be read");
                yield break;
            }

            // Keep the untouched original beside the mod's own data, in case the transcode goes wrong.
            SaveStore.Write(GetLegacyBackupEntryName(instance), raw);

            yield return null;

            SceneSaveGameFormat saveFormat = null;
            try { saveFormat = Utils.DeserializeObject<SceneSaveGameFormat>(raw); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: SceneSaveGameFormat could not be parsed", exception); }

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
            IEnumerator placeRoutine = ApplyLegacyPlaceablesRoutine(instance, saveFormat, count => placeableCount = count);
            while (placeRoutine.MoveNext()) yield return placeRoutine.Current;

            if (instance.MasterInterior == null)
            {
                instance.LegacyImport = LegacyImportState.Failed;
                yield break;
            }

            // Create the player's own furniture right now, for the same reason: a crafted
            // container has to EXIST before the container pass can find it.
            try { SaveData.RestoreSpawnedPlaceables(instance); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: placed-object creation error", exception); }

            // Curing box contents and framed photos sit in their own lists of the old save.
            try { DecorationState.TranscodeDecorationStates(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: curing box/photo transfer error", exception); }
            yield return null;

            // ─── 2. Container contents ───
            try { containerCount = TranscodeContainers(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: container import error", exception); }
            yield return null;

            // ─── 3. Loose gear ───
            try { gearCount = TranscodeGear(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: gear import error", exception); }
            yield return null;

            // ─── 4. Broken / harvested / opened objects ───
            try { stateCount = TranscodeInteractiveStates(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: interaction state import error", exception); }
            yield return null;

            // ─── 5. Safehouse "clear junk" flag ───
            try { TranscodeJunk(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: junk state import error", exception); }

            // ─── 6. Fires still burning in the old save ───
            try { TranscodeFires(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[LEGACY] {id}: fire import error", exception); }

            WriteLegacyMarker(instance, "imported", instance.LegacySourceId,
                              gearCount, containerCount, stateCount, placeableCount);
            instance.LegacyImport = LegacyImportState.Done;

            ModLogger.Info($"[LEGACY] {id}: old save imported - {gearCount} items, {containerCount} containers, {stateCount} interaction states, {placeableCount} placed objects.");
        }

        // The import was promised but could not be delivered: the "loot already generated" flag is cleared again so the next region load rolls the building's loot normally.
        private static void FailLegacyImport(SeamlessInteriorInstance instance, string result, string why)
        {
            string id = instance.Config.ResolvedInstanceId;

            ModLogger.Warning($"[LEGACY] {id}: {why}. Import canceled.");
            ModLogger.Warning($"[LEGACY] {id}: this building may show too much loot this session; it will return to the normal loot flow on the next region load. It is tried again on a new save of this game.");

            Spawning.SetLootGenerated(instance.Config, false);

            WriteLegacyMarker(instance, result, instance.LegacySourceId, 0, 0, 0, 0);
            instance.LegacyImport = LegacyImportState.Failed;
            instance.LegacyRawBlob = null;
        }

        // Random spawn candidates: a RandomSpawnObject is a filter, so the vanilla save's recorded choice is replayed before Run() destroys the filter components; without a usable record nothing is touched.
        public static int ApplyLegacyRandomSpawns(SeamlessInteriorInstance instance)
        {
            if (!IsLegacyImportPending(instance)) return 0;
            if (instance.MasterInterior == null) return 0;

            string raw = instance.LegacyRawBlob;
            if (string.IsNullOrEmpty(raw)) return 0;

            // Only this one field is extracted from the blob, so the whole SceneSaveGameFormat is not parsed during the loading screen.
            string blob = ExtractNestedJsonField(raw, "m_RandomSpawnObjectManagerSerialized");
            if (string.IsNullOrEmpty(blob)) return 0;

            RandomSpawnObjectSaveList list = null;
            try { list = Utils.DeserializeObject<RandomSpawnObjectSaveList>(blob); }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[LEGACY-RSO] {instance.Config.ResolvedInstanceId}: the list could not be parsed - {exception.Message}");
                return 0;
            }

            if (list == null || list.m_SaveDataList == null || list.m_SaveDataList.Count == 0) return 0;

            // What the player's save says is standing in this building.
            var chosenNames = new List<string>(list.m_SaveDataList.Count);
            var chosenPositions = new List<Vector3>(list.m_SaveDataList.Count);

            for (int index = 0; index < list.m_SaveDataList.Count; index++)
            {
                var saveData = list.m_SaveDataList[index];
                if (saveData == null || string.IsNullOrEmpty(saveData.m_ObjectName)) continue;
                chosenNames.Add(Spawning.CleanGearName(saveData.m_ObjectName));
                chosenPositions.Add(saveData.m_Position);
            }

            if (chosenNames.Count == 0) return 0;

            Transform interiorTransform = instance.MasterInterior.transform;
            float squaredTolerance = RANDOM_SPAWN_OBJECT_MATCH_RADIUS * RANDOM_SPAWN_OBJECT_MATCH_RADIUS;

            int spawners = 0, candidates = 0, kept = 0, disabled = 0;

            foreach (var randomSpawnObject in instance.MasterInterior.GetComponentsInChildren<RandomSpawnObject>(true))
            {
                if (randomSpawnObject == null) continue;

                var objects = randomSpawnObject.m_ObjectList;
                if (objects == null || objects.Length == 0) continue;
                spawners++;

                for (int innerIndex = 0; innerIndex < objects.Length; innerIndex++)
                {
                    GameObject gameObject = objects[innerIndex];
                    if (gameObject == null) continue;
                    candidates++;

                    Vector3 localPosition = interiorTransform.InverseTransformPoint(gameObject.transform.position);
                    string name = Spawning.CleanGearName(gameObject.name);

                    bool wasChosen = false;
                    for (int chosenIndex = 0; chosenIndex < chosenNames.Count; chosenIndex++)
                    {
                        if (!string.Equals(chosenNames[chosenIndex], name, System.StringComparison.Ordinal)) continue;
                        if ((chosenPositions[chosenIndex] - localPosition).sqrMagnitude > squaredTolerance) continue;
                        wasChosen = true;
                        break;
                    }

                    if (wasChosen)
                    {
                        if (!gameObject.activeSelf) gameObject.SetActive(true);
                        kept++;
                    }
                    else
                    {
                        if (gameObject.activeSelf) gameObject.SetActive(false);
                        disabled++;
                    }
                }
            }

            ModLogger.Info($"[LEGACY-RSO] {instance.Config.ResolvedInstanceId}: {spawners} filters, {candidates} candidates - {kept} left enabled, {disabled} disabled ({chosenNames.Count} chosen objects in the save).");

            return kept;
        }

        // How far a candidate may sit from its recorded position and still be the same object; it only absorbs float round-tripping.
        private const float RANDOM_SPAWN_OBJECT_MATCH_RADIUS = 0.35f;

        // Pulls one nested "...Serialized" string out of a SceneSaveGameFormat blob without deserializing the whole thing, unescaping it on the way out.
        internal static string ExtractNestedJsonField(string blob, string fieldName)
        {
            string marker = "\"" + fieldName + "\"";
            int index = blob.IndexOf(marker, System.StringComparison.Ordinal);
            if (index < 0) return null;

            index = blob.IndexOf(':', index + marker.Length);
            if (index < 0) return null;

            int openingQuote = blob.IndexOf('"', index);
            if (openingQuote < 0) return null;

            int closingQuote = InteractiveState.FindClosingQuote(blob, openingQuote + 1);
            if (closingQuote < 0) return null;

            return InteractiveState.UnescapeJson(blob.Substring(openingQuote + 1, closingQuote - openingQuote - 1));
        }

        // 1. Gear: the vanilla list's position and rotation are already in clone-local space, and the serialized payload is kept verbatim in "s".
        private static int TranscodeGear(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            string blob = saveFormat.m_GearManagerSerialized;
            if (string.IsNullOrEmpty(blob)) return 0;

            GearSaveList list = null;
            try { list = Utils.DeserializeObject<GearSaveList>(blob); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[LEGACY-GEAR] GearSaveList could not be parsed", exception);
                return 0;
            }

            if (list == null || list.m_SerializedItems == null) return 0;

            var entries = new List<string>();

            for (int index = 0; index < list.m_SerializedItems.Count; index++)
            {
                GearSaveData gsd = list.m_SerializedItems[index];
                if (gsd == null) continue;

                string prefabName = gsd.m_PrefabName;
                string serialized = gsd.m_SearializedGear;
                if (string.IsNullOrEmpty(prefabName) || string.IsNullOrEmpty(serialized)) continue;

                GearItemSaveDataProxy proxy = null;
                try { proxy = Utils.DeserializeObject<GearItemSaveDataProxy>(serialized); }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] Reading a gear item's saved data failed", exception); }
                if (proxy == null) continue;

                Vector3 position = proxy.m_Position;
                Quaternion rotation = proxy.m_Rotation;

                // A degenerate quaternion would make the item vanish; identity is safer.
                if (rotation.x == 0f && rotation.y == 0f && rotation.z == 0f && rotation.w == 0f) rotation = Quaternion.identity;

                // The guid keeps the item's identity stable across later save/loads,
                // exactly as the mod's own save path expects.
                string guid = InteractiveState.ExtractGuidFromSerialized(proxy.m_ObjectGuidSerialized);
                if (string.IsNullOrEmpty(guid) && !string.IsNullOrEmpty(proxy.m_ObjectGuidSerialized))
                {
                    // Some versions store the bare guid rather than a wrapper object.
                    string bare = proxy.m_ObjectGuidSerialized.Trim();
                    if (bare.Length > 0 && bare[0] != '{' && bare[0] != '[') guid = bare.Trim('"');
                }

                // Scale is written as zero, meaning "do not touch it": the vanilla record has no scale and forcing 1 would inflate items parented to scaled anchors.
                entries.Add(
                    $"{{\"name\":\"{InteractiveState.EscapeJson(prefabName)}\",\"guid\":\"{InteractiveState.EscapeJson(guid ?? "")}\"," +
                    $"\"px\":{position.x:R},\"py\":{position.y:R},\"pz\":{position.z:R}," +
                    $"\"rx\":{rotation.x:R},\"ry\":{rotation.y:R},\"rz\":{rotation.z:R},\"rw\":{rotation.w:R}," +
                    $"\"sx\":0,\"sy\":0,\"sz\":0,\"a\":true," +
                    $"\"s\":\"{InteractiveState.EscapeJson(serialized)}\"}}");
            }

            string path = SaveData.GetInactiveSceneGearEntryName(instance);
            if (path == null) return 0;

            // The file is written even when empty, since an empty gear file tells the restore to clear the template loot out of a building the player stripped bare.
            SaveStore.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
            return entries.Count;
        }

        // 2. Containers: vanilla entries are matched to the clone's containers by guid or local position and rewritten under the mod's "<name>###<index>" key.
        private static int TranscodeContainers(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            string blob = saveFormat.m_ContainerManagerSerialized;
            if (string.IsNullOrEmpty(blob)) return 0;

            ContainerSaveList list = null;
            try { list = Utils.DeserializeObject<ContainerSaveList>(blob); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[LEGACY-CONTAINER] ContainerSaveList could not be parsed", exception);
                return 0;
            }

            if (list == null || list.m_SerializedContainers == null) return 0;

            Transform interiorTransform = instance.MasterInterior.transform;

            // Build the clone's container table in exactly the order SaveContainerData
            // and RestoreContainerData use, so the keys line up.
            DescribeCloneContainers(instance, interiorTransform, out Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Container> containers, out string[] keys, out Vector3[] localPositions, out string[] guids, out bool[] claimed, out string[] names);

            var entries = new List<string>();
            int byGuid = 0, byPosition = 0, byName = 0, missed = 0;

            for (int savedContainerIndex = 0; savedContainerIndex < list.m_SerializedContainers.Count; savedContainerIndex++)
            {
                ContainerSaveData savedContainer = list.m_SerializedContainers[savedContainerIndex];
                if (savedContainer == null) continue;
                if (string.IsNullOrEmpty(savedContainer.m_SearializedContainer)) continue;

                if (!TryMatchLegacyContainer(savedContainer, containers, claimed, keys, guids, ref byGuid, localPositions, ref byPosition, names, ref byName, ref missed, out int target)) continue;

                claimed[target] = true;

                // Same shape SaveContainerData writes: the position is the identity the
                // restore matches on, the key is only kept for older files.
                Vector3 localPosition = localPositions[target];
                entries.Add($"{{\"key\":\"{InteractiveState.EscapeJson(keys[target])}\",\"n\":\"{InteractiveState.EscapeJson(names[target] ?? "")}\"," +
                            $"\"px\":{localPosition.x:R},\"py\":{localPosition.y:R},\"pz\":{localPosition.z:R}," +
                            $"\"data\":\"{InteractiveState.EscapeJson(savedContainer.m_SearializedContainer)}\"}}");
            }

            int matched = byGuid + byPosition + byName;
            ModLogger.Info($"[LEGACY-CONTAINER] {instance.Config.ResolvedInstanceId}: {matched}/{list.m_SerializedContainers.Count} containers matched (guid={byGuid}, position={byPosition}, name={byName}), {missed} did not match. The clone has {containers.Length} containers.");

            // When most containers missed, show what the clone holds next to what the save expected.
            if (missed > matched && containers.Length > 0)
            {
                int shown = 0;
                for (int index = 0; index < containers.Length && shown < CONTAINER_MISS_SAMPLES; index++)
                {
                    if (keys[index] == null) continue;
                    ModLogger.Info($"[LEGACY-CONTAINER] IN CLONE: '{names[index]}' local={localPositions[index]} guid='{guids[index] ?? "-"}'");
                    shown++;
                }
            }

            string path = SaveData.GetContainerEntryName(instance);
            if (path == null) return 0;

            SaveStore.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
            return matched;
        }

        // The key, position, guid and prefab name of every container in the copy.
        private static void DescribeCloneContainers(SeamlessInteriorInstance instance, Transform interiorTransform, out Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Container> containers, out string[] keys, out Vector3[] localPositions, out string[] guids, out bool[] claimed, out string[] names)
        {
            containers = instance.MasterInterior.GetComponentsInChildren<Container>(true);
            var nameCounter = new Dictionary<string, int>();
            keys = new string[containers.Length];
            localPositions = new Vector3[containers.Length];
            guids = new string[containers.Length];
            claimed = new bool[containers.Length];

            for (int index = 0; index < containers.Length; index++)
            {
                var container = containers[index];
                if (container == null) { keys[index] = null; continue; }

                string containerName = container.gameObject.name;
                int otherIndex;
                if (!nameCounter.TryGetValue(containerName, out otherIndex)) otherIndex = 0;
                nameCounter[containerName] = otherIndex + 1;

                keys[index] = $"{containerName}###{otherIndex}";
                localPositions[index] = interiorTransform.InverseTransformPoint(container.transform.position);

                var guidComponent = container.GetComponent<ObjectGuid>();
                string guid = (guidComponent != null) ? SeamlessInteriorsMod.ModGuid(guidComponent) : null;
                // CloneContainerGuidFixPatch appends "_CLONE" so the clone's containers
                // do not mirror the originals; strip it back off for matching.
                if (!string.IsNullOrEmpty(guid) && guid.EndsWith("_CLONE"))
                    guid = guid.Substring(0, guid.Length - "_CLONE".Length);
                guids[index] = guid;
            }

            // Clean object names, for the prefab-name fallback below.
            names = new string[containers.Length];
            for (int index = 0; index < containers.Length; index++)
                names[index] = (containers[index] != null) ? Spawning.CleanGearName(containers[index].gameObject.name) : null;
        }

        // Finds the copy's container for a vanilla record: by guid, position, then name.
        private static bool TryMatchLegacyContainer(ContainerSaveData savedContainer, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Container> containers, bool[] claimed, string[] keys, string[] guids, ref int byGuid, Vector3[] localPositions, ref int byPosition, string[] names, ref int byName, ref int missed, out int target)
        {
            target = default;
            target = -1;

            // 1) Guid: exact and position independent.
            if (!string.IsNullOrEmpty(savedContainer.m_Guid))
            {
                for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                {
                    if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                    if (guids[innerIndex] == savedContainer.m_Guid) { target = innerIndex; break; }
                }
                if (target >= 0) byGuid++;
            }

            // 2) Position: the furniture has already been moved into the saved layout, so this is an almost exact comparison.
            if (target < 0)
            {
                float bestSquaredDistance = CONTAINER_MATCH_RADIUS * CONTAINER_MATCH_RADIUS;
                for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                {
                    if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                    float squaredDistance = (localPositions[innerIndex] - savedContainer.m_Position).sqrMagnitude;
                    if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; target = innerIndex; }
                }
                if (target >= 0) byPosition++;
            }

            // 3) Same prefab, nearest one: a last resort so contents are not lost.
            if (target < 0 && !string.IsNullOrEmpty(savedContainer.m_PrefabName))
            {
                string wanted = Spawning.CleanGearName(savedContainer.m_PrefabName);
                float bestSquaredDistance = CONTAINER_NAME_MATCH_RADIUS * CONTAINER_NAME_MATCH_RADIUS;
                for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                {
                    if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                    if (!string.Equals(names[innerIndex], wanted, System.StringComparison.Ordinal)) continue;

                    float squaredDistance = (localPositions[innerIndex] - savedContainer.m_Position).sqrMagnitude;
                    if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; target = innerIndex; }
                }
                if (target >= 0) byName++;
            }

            if (target < 0)
            {
                // The first few misses are logged with the closest thing the clone has, so a mismatch can be diagnosed from the log.
                if (missed < CONTAINER_MISS_SAMPLES)
                {
                    int nearest = -1;
                    float nearestSquaredDistance = float.MaxValue;
                    for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                    {
                        if (keys[innerIndex] == null) continue;
                        float squaredDistance = (localPositions[innerIndex] - savedContainer.m_Position).sqrMagnitude;
                        if (squaredDistance < nearestSquaredDistance) { nearestSquaredDistance = squaredDistance; nearest = innerIndex; }
                    }

                    string near = (nearest >= 0)
                        ? $"nearest clone container='{names[nearest]}' distance={Mathf.Sqrt(nearestSquaredDistance):F2}m guid='{guids[nearest] ?? "-"}'"
                        : "the clone has no containers";

                    ModLogger.Info($"[LEGACY-CONTAINER] NO MATCH prefab='{savedContainer.m_PrefabName}' guid='{savedContainer.m_Guid}' pos={savedContainer.m_Position} | {near}");
                }

                missed++;
                return false;
            }
            return true;
        }

        // How close a vanilla container position must be to a clone container's local position to count as the same object.
        private const float CONTAINER_MATCH_RADIUS = 0.25f;

        // Radius for the "same prefab, nearest one" fallback. Generous on purpose: it is
        // only ever reached when neither the guid nor the exact position matched.
        private const float CONTAINER_NAME_MATCH_RADIUS = 3.0f;

        // How many unmatched containers to describe in the log before going quiet.
        private const int CONTAINER_MISS_SAMPLES = 6;

        // 3. Interaction state: harvestables, open/closers and broken-down objects are written under the mod's "<TAG>|g:<guid>" keys straight from the vanilla proxies' guids.
        private static int TranscodeInteractiveStates(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            var entries = new List<string>();
            var usedKeys = new HashSet<string>();

            int stateCount = 0;
            stateCount += CollectLegacyStates(saveFormat.m_BreakDownObjectsSerialized, InteractiveState.TAG_BREAKDOWN, instance, entries, usedKeys);
            stateCount += CollectLegacyStates(saveFormat.m_HarvestablesSerialized, InteractiveState.TAG_HARVESTABLE, instance, entries, usedKeys);
            stateCount += CollectLegacyStates(saveFormat.m_OpenClosersSerialized, InteractiveState.TAG_OPENCLOSE, instance, entries, usedKeys);
            stateCount += CollectLegacyBrokenDecorations(saveFormat, entries, usedKeys);

            string path = InteractiveState.GetInteractiveStateEntryName(instance);
            if (path == null) return 0;

            SaveStore.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
            return stateCount;
        }

        // Repaired cabinet doors: the old scene's list, by guid, in the shape SaveInteractiveState writes.
        private static int CollectLegacyBrokenDecorations(SceneSaveGameFormat saveFormat, List<string> entries, HashSet<string> usedKeys)
        {
            var list = saveFormat.m_BrokenDecorationSaveData?.m_DataList;
            if (list == null) return 0;

            int count = 0;
            foreach (var brokenDecorationItemData in list)
            {
                if (string.IsNullOrEmpty(brokenDecorationItemData.m_ItemId)) continue;

                string key = $"{InteractiveState.TAG_BROKENDECO}|g:{brokenDecorationItemData.m_ItemId}";
                if (!usedKeys.Add(key)) continue;

                string data = $"{{\"m_Guid\":\"{brokenDecorationItemData.m_ItemId}\",\"m_State\":\"{brokenDecorationItemData.m_State}\"}}";
                entries.Add($"{{\"k\":\"{InteractiveState.EscapeJson(key)}\",\"d\":\"{InteractiveState.EscapeJson(data)}\"}}");
                count++;
            }
            return count;
        }

        private static int CollectLegacyStates(string blob, string typeTag, SeamlessInteriorInstance instance,
                                               List<string> entries, HashSet<string> usedKeys)
        {
            if (string.IsNullOrEmpty(blob)) return 0;

            var elements = SplitJsonArray(blob);
            int count = 0;

            foreach (var rawElement in elements)
            {
                string element = UnwrapJsonStringElement(rawElement);
                if (string.IsNullOrEmpty(element)) continue;

                string guid = InteractiveState.ExtractGuidFromSerialized(element);
                if (string.IsNullOrEmpty(guid))
                {
                    // Without a guid the fallback key needs the object's name, which the vanilla proxy lacks; skipping is safer than applying to the wrong object.
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[LEGACY-STATE] {typeTag}: record without a guid skipped.");
                    continue;
                }

                string key = $"{typeTag}|g:{guid}";
                if (!usedKeys.Add(key)) continue;

                entries.Add($"{{\"k\":\"{InteractiveState.EscapeJson(key)}\",\"d\":\"{InteractiveState.EscapeJson(element)}\"}}");
                count++;
            }

            return count;
        }

        // 6. Fires: the old scene's FireManager records are put on the clone's fires by guid, with the fires registered first so the region's next save writes them.
        private static void TranscodeFires(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            if (string.IsNullOrEmpty(saveFormat.m_FireManagerSerialized) || instance.MasterInterior == null) return;

            var registered = VanillaView.RealFires();
            foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
                if (fire != null && (registered == null || !registered.Contains(fire))) Il2Cpp.FireManager.AddFire(fire);

            int lit = SaveData.RestoreCloneFireStates(saveFormat.m_FireManagerSerialized, instance);
            if (lit > 0)
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: {lit} fires still burning in the old save were carried over.");
        }

        // ─── 4. Junk ───────────────────────────────────────────────────────────
        private static void TranscodeJunk(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            bool cleared = false;
            try { cleared = saveFormat.m_JunkManagedSerialized.m_ClearedJunk; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] Reading the cleared junk flag failed", exception); }

            string path = Junk.GetJunkStateEntryName(instance);
            if (path == null) return;

            SaveStore.Write(path, $"{{\"cleared\":{(cleared ? "true" : "false")}}}");
        }

        // 5. Placed furniture and decorations: (a) scene furniture the player moved is corrected in place, (b) furniture the player put down is re-created through the mod's own spawn file.
        private static IEnumerator ApplyLegacyPlaceablesRoutine(SeamlessInteriorInstance instance,
                                                                SceneSaveGameFormat saveFormat,
                                                                System.Action<int> onDone)
        {
            int applied = 0;

            var list = saveFormat.m_PlacementListSerialized;
            if (list == null || list.Count == 0 || instance.MasterInterior == null)
            {
                if (onDone != null) onDone(applied);
                yield break;
            }

            Transform interiorTransform = instance.MasterInterior.transform;

            // Guid -> the clone's own copy of a template placeable.
            var existing = new Dictionary<string, Il2CppTLD.Placement.Placeable>();
            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (!existing.ContainsKey(placeable.m_Guid)) existing[placeable.m_Guid] = placeable;
            }

            var spawnEntries = new List<string>();
            int movedCount = 0, spawnCount = 0, removedCount = 0, missingRemovals = 0;

            // Census of what the vanilla list contains, for the breakdown logged below.
            int activeStateCount = 0, removedStateCount = 0, onPlayerStateCount = 0, inactiveStateCount = 0, unregisteredStateCount = 0;
            int withPayload = 0, guidHits = 0;

            for (int index = 0; index < list.Count; index++)
            {
                Il2CppTLD.Placement.PlaceableInfoSaveData info = null;
                try { info = list[index]; }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] Reading a placed object's save record failed", exception); }

                // Only the guid is required: a "removed" record is a tombstone that carries nothing else.
                if (info == null || string.IsNullOrEmpty(info.m_Guid)) continue;

                try
                {
                    var state = info.m_State;

                    Il2CppTLD.Placement.Placeable target;
                    bool inClone = existing.TryGetValue(info.m_Guid, out target) && target != null;

                    // Census only - no behaviour depends on these.
                    switch (state)
                    {
                        case Il2CppTLD.Placement.PlacementState.Active: activeStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.Removed: removedStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.OnPlayer: onPlayerStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.Inactive: inactiveStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.Unregistered: unregisteredStateCount++; break;
                    }
                    if (info.m_Serialized != null) withPayload++;
                    if (inClone) guidHits++;

                    // Never touch something the player is holding or carrying.
                    if (inClone && SeamlessInteriorsMod.IsPlayerOrInventory(target.transform)) continue;

                    if (!TryApplyLegacyPlaceable(state, inClone, target, instance, info, ref removedCount, ref missingRemovals, interiorTransform, ref movedCount, ref applied, spawnEntries, ref spawnCount)) continue;
                }
                catch (System.Exception exception)
                {
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[LEGACY-PLACEABLE] '{info.m_Guid}' could not be applied: {exception.Message}");
                }

                if (FrameBudget.Exceeded())
                {
                    yield return null;
                    if (instance.MasterInterior == null) break;
                }
            }

            // Written even when empty: an empty file means "the player placed nothing
            // here", and SaveData.RestoreSpawnedPlaceables must not resurrect a stale list.
            string spawnPath = SaveData.GetSpawnedPlaceableEntryName(instance);
            if (spawnPath != null)
                SaveStore.Write(spawnPath, "[\n" + string.Join(",\n", spawnEntries) + "\n]");

            ModLogger.Info($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: {movedCount} moved, {spawnCount} placed by the player, {removedCount} removed (disabled in the clone), {missingRemovals} removed but not present in the clone (total records {list.Count}).");

            // Record dump: tells whether the records were there but matched nothing in the clone, or the save carried no transforms at all.
            ModLogger.Info($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: record dump - Active={activeStateCount} Removed={removedStateCount} OnPlayer={onPlayerStateCount} Inactive={inactiveStateCount} Unregistered={unregisteredStateCount} | records carrying a position={withPayload}, guid found in the clone={guidHits}.");

            // A save with records but no transforms means the game's PlaceableManager.Add was refused while the player was inside the original interior.
            if (withPayload == 0 && list.Count > 0)
                ModLogger.Warning($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: the placement list in the old save holds {list.Count} records but none of them carries a position (all 'removed'). The placements in the original scene were never written to the game's save - furniture positions cannot be imported.");

            if (onDone != null) onDone(applied);
        }

        // Removes, moves or records one piece of furniture from the vanilla placement list.
        private static bool TryApplyLegacyPlaceable(Il2CppTLD.Placement.PlacementState state, bool inClone, Il2CppTLD.Placement.Placeable target, SeamlessInteriorInstance instance, Il2CppTLD.Placement.PlaceableInfoSaveData info, ref int removedCount, ref int missingRemovals, Transform interiorTransform, ref int movedCount, ref int applied, List<string> spawnEntries, ref int spawnCount)
        {
            // (c) Things no longer in the building: the template copy of a chair the player picked up or broke down is switched off.
            if (state == Il2CppTLD.Placement.PlacementState.Removed ||
                state == Il2CppTLD.Placement.PlacementState.OnPlayer)
            {
                if (!SeamlessInteriorsMod.IsLegacyRemovedHandlingEnabled) return false;

                if (inClone)
                {
                    target.gameObject.SetActive(false);
                    target.m_Invalidated = true;
                    instance.LegacyRemovedGuids.Add(info.m_Guid);
                    removedCount++;

                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[LEGACY-PLACEABLE] REMOVED: '{target.gameObject.name}' guid={info.m_Guid}");
                }
                else
                {
                    missingRemovals++;
                }
                return false;
            }

            var data = info.m_Serialized;
            if (data == null) return false;

            if (inClone)
            {
                // (a) Template furniture the player moved.
                target.transform.position = interiorTransform.TransformPoint(data.m_Position);
                target.transform.rotation = interiorTransform.rotation * data.m_Rotation;
                if (data.m_Scale != Vector3.zero) target.transform.localScale = data.m_Scale;
                target.gameObject.SetActive(data.m_ActiveSelf);

                // Stays invalidated: the clone's own furniture is the mod's
                // business, never the vanilla placement save's.
                target.m_Invalidated = true;
                movedCount++;
                applied++;
            }
            else
            {
                // (b) Furniture the player put down. Persist it verbatim - the
                // position is already clone-local, so nothing is converted here.
                string serialized = Utils.SerializeObject(data);
                if (!string.IsNullOrEmpty(serialized))
                {
                    spawnEntries.Add($"{{\"g\":\"{InteractiveState.EscapeJson(info.m_Guid)}\",\"d\":\"{InteractiveState.EscapeJson(serialized)}\"}}");

                    // Mark it as the player's own from the moment it is imported, so later passes never mistake it for scene furniture.
                    instance.SpawnedPlaceableGuids.Add(info.m_Guid);

                    spawnCount++;
                    applied++;
                }
            }
            return true;
        }

        // ─── Marker ────────────────────────────────────────────────────────────
        private static void WriteLegacyMarker(SeamlessInteriorInstance instance, string result, string sourceId,
                                              int gear, int containers, int states, int placeables)
        {
            string json =
                $"{{\"v\":1,\"result\":\"{InteractiveState.EscapeJson(result)}\",\"source\":\"{InteractiveState.EscapeJson(sourceId ?? "")}\"," +
                $"\"gear\":{gear},\"containers\":{containers},\"states\":{states},\"placeables\":{placeables}}}";

            SaveStore.Write(GetLegacyMarkerEntryName(instance), json);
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
            SaveStore.Delete(entryName);
        }

        // ─── JSON helpers ──────────────────────────────────────────────────────

        // Splits a top-level JSON array into element strings without deserializing, aware of quotes and escapes.
        internal static List<string> SplitJsonArray(string json)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(json)) return result;

            int index = json.IndexOf('[');
            if (index < 0) return result;
            index++;

            int depth = 0;
            bool inString = false;
            int elemStart = -1;

            for (; index < json.Length; index++)
            {
                char character = json[index];

                if (inString)
                {
                    if (character == '\\') { index++; continue; }
                    if (character == '"') inString = false;
                    continue;
                }

                if (character == '"')
                {
                    inString = true;
                    if (depth == 0 && elemStart < 0) elemStart = index;
                    continue;
                }

                if (character == '{' || character == '[')
                {
                    if (depth == 0 && elemStart < 0) elemStart = index;
                    depth++;
                    continue;
                }

                if (character == '}' || character == ']')
                {
                    if (depth == 0)
                    {
                        // The closing bracket of the outer array.
                        if (elemStart >= 0) AddTrimmed(result, json, elemStart, index - elemStart);
                        return result;
                    }

                    depth--;
                    if (depth == 0 && elemStart >= 0)
                    {
                        AddTrimmed(result, json, elemStart, index - elemStart + 1);
                        elemStart = -1;
                    }
                    continue;
                }

                if (character == ',')
                {
                    if (depth == 0 && elemStart >= 0)
                    {
                        AddTrimmed(result, json, elemStart, index - elemStart);
                        elemStart = -1;
                    }
                    continue;
                }

                if (depth == 0 && elemStart < 0 && !char.IsWhiteSpace(character)) elemStart = index;
            }

            if (elemStart >= 0) AddTrimmed(result, json, elemStart, json.Length - elemStart);
            return result;
        }

        private static void AddTrimmed(List<string> target, string source, int start, int length)
        {
            if (length <= 0) return;
            string trimmed = source.Substring(start, length).Trim();
            if (trimmed.Length > 0) target.Add(trimmed);
        }

        // Aggregate lists are either arrays of objects or arrays of serialized strings; a string element is unwrapped so the caller sees the object text.
        internal static string UnwrapJsonStringElement(string element)
        {
            if (string.IsNullOrEmpty(element) || element[0] != '"') return element;

            int end = InteractiveState.FindClosingQuote(element, 1);
            if (end < 0) return element;

            return InteractiveState.UnescapeJson(element.Substring(1, end - 1));
        }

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

            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null) continue;

                string doorGuid = null;
                try { doorGuid = FindLegacyDoorGuid(instance); } catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] FindLegacyDoorGuid failed", exception); }

                // The marker file holds the reason for the state, so it is printed with it.
                ModLogger.Info($"[LEGACY-DIAG] {instance.Config.ResolvedInstanceId}: scene='{instance.Config.InteriorSceneBaseName}' state={instance.LegacyImport} source={instance.LegacySource} id='{instance.LegacySourceId ?? "-"}' doorGUID='{doorGuid ?? "-"}' hydrated={instance.ContentHydrated} marker={DescribeLegacyMarker(instance)}");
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

            foreach (var gear in InteriorScan.Gear(instance.MasterInterior))
            {
                if (gear == null || gear.gameObject == null) continue;

                // Items inside a container are scaled by the game to fit and are not reported.
                if (SaveData.IsInsideContainer(gear.transform, interiorTransform)) continue;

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

            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null) continue;

                bool isOff = !placeable.gameObject.activeSelf;

                int renderers = 0, enabledRenderers = 0;
                foreach (var renderer in InteriorScan.Renderers(placeable.gameObject))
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
