using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Where this building's pre-mod data was found in the save slot.
    public enum LegacySourceKind
    {
        None = 0,
        Guid = 1,   // addressed by the entrance door's LoadScene GUID (instanced scenes)
        Name = 2,   // addressed by the plain interior scene name
    }

    public enum LegacyImportState
    {
        Unknown = 0,
        NotNeeded = 1,   // nothing to import (new game, already imported, never visited)
        Pending = 2,     // data found, waiting to be transcoded
        Done = 3,
        Failed = 4,
    }

    public partial class SeamlessInteriorsMod
    {
        // ─────────────────────────────────────────────────────────────────────
        // BACKWARDS COMPATIBILITY WITH PRE-MOD SAVES
        //
        // THE PROBLEM
        // A player with a 1000 day save has spent those 1000 days in the ORIGINAL
        // interior scenes: the loading-screen Camp Office, a separate scene the game
        // saves under its own key. Everything they did in there - items dropped on the
        // floor, container contents, harvested furniture, opened lockers, placed
        // decorations, cleared junk - lives in that scene's SceneSaveGameFormat.
        //
        // The mod never reads it. It builds a fresh clone from the scene template and
        // restores only its own JSON files, which for such a save do not exist. The
        // result: a pristine, never-visited Camp Office, and (worse) a FRESH LOOT ROLL,
        // so the building the player emptied 900 days ago is full again.
        //
        // THE KEY INSIGHT THAT MAKES THIS CHEAP
        // LoadInteriorScenes reparents the interior scene roots with
        // SetParent(MasterInterior, worldPositionStays: false) while MasterInterior is
        // still at identity. So every child's local position IS its original
        // interior-scene world position, and MasterInterior.InverseTransformPoint(w)
        // gives that coordinate back after the clone has been moved onto the shell.
        //
        // The mod's own JSON files already store positions in exactly that space - and
        // so does the game's own scene save data. The two formats are in the SAME
        // COORDINATE SYSTEM. No transform maths is needed, only a transcode.
        //
        // THE DESIGN
        // This file is a TRANSCODER, not a second restore path:
        //
        //   vanilla SceneSaveGameFormat  ->  the mod's own JSON files
        //
        // Once the files are written, the ordinary RestoreInactiveSceneGearItems /
        // RestoreContainerData / RestoreInteractiveState / RestoreJunkState do all the
        // actual work, completely unchanged. From the second load onwards this building
        // is indistinguishable from one that was always played with the mod.
        //
        // Placed furniture is the one exception: those objects do not exist in the
        // scene template at all, so a transform-only record has nothing to attach to.
        // They go into the mod's own _spawn_placeables.json and are re-created through
        // the game's Placeable.FindOrCreateAndDeserialize
        // (see ApplyLegacyPlaceablesRoutine and RestoreSpawnedPlaceables).
        //
        // Everything is gated on a per-instance marker file, so the import can only
        // ever happen once per building per save.
        //
        // The marker records a FACT ABOUT THE PLAYTHROUGH - "already imported", "the mod
        // owns this building", "never visited". A statement that is merely true right now
        // is not one of those and must not be written down; see the "brand new game" step
        // in ProbeLegacySave for what persisting one costs.
        // ─────────────────────────────────────────────────────────────────────

        // Marker: written once the import has been decided, whatever the outcome.
        // Its existence alone stops the import from ever being attempted again.
        private static string GetLegacyMarkerEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_legacy.json");
        }

        // The untouched vanilla blob, kept next to the marker so nothing is ever lost
        // and the import can be re-checked by hand.
        private static string GetLegacyBackupEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_legacy_backup.json");
        }

        // ─────────────────────────────────────────────────────────────────────
        // PROBE - runs during Run(), must stay cheap
        //
        // Only decides WHETHER there is anything to import. The expensive JSON parse
        // and the transcode happen later, during hydration.
        //
        // The result feeds one important decision at Run() time: a building the player
        // visited before must NOT roll fresh loot (see the LegacyImportPending check in
        // Run()).
        // ─────────────────────────────────────────────────────────────────────
        // finalAttempt: called from hydration, after every building has been probed once.
        // Nothing more will be learned by waiting, so an unresolved building is settled
        // here instead of being asked about again.
        public static void ProbeLegacySave(SeamlessInteriorInstance instance, bool finalAttempt = false)
        {
            if (instance == null || instance.MasterInterior == null) return;

            instance.LegacyImport = LegacyImportState.NotNeeded;

            // Left Unknown rather than NotNeeded when the feature is off, so switching it
            // on later still gives this building a chance to be probed.
            if (!IsLegacySaveImportEnabled)
            {
                instance.LegacyImport = LegacyImportState.Unknown;
                return;
            }

            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName)) return;

            // 1) Already decided for this building in this save.
            //
            //    ...with ONE exception, and it is the exception that used to eat a whole
            //    playthrough's worth of interior history. See ShouldHonourMarker.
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
            if (TryTakeReimportKey(instance, out reimportKey) && TryLoadSlotString(saveName, reimportKey, false, out reimportRaw))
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
            string gearPath = GetInactiveSceneGearEntryName(instance);
            if (gearPath != null && SaveStore.Exists(gearPath))
            {
                WriteLegacyMarker(instance, "mod-data-exists", null, 0, 0, 0, 0);
                return;
            }

            // 3) Brand new game: there is no history to inherit YET.
            //    (CheckNewGameLootLock uses the same threshold.)
            //
            //    DELIBERATELY NOT WRITTEN TO DISK. "This game is three minutes old" is a
            //    statement about this moment, not about the save, and it stops being true
            //    a few minutes later - unlike "mod-data-exists" or "never-visited", which
            //    are facts about the playthrough and are safe to record forever.
            //
            //    Persisting it cost a whole test session: the player started a new game,
            //    spawned INSIDE the original loading-screen Camp Office, spent hours in
            //    there filling the vanilla scene save with real history, walked out - and
            //    met a pristine clone, because a marker written at minute zero had already
            //    answered the question for good.
            if (IsBrandNewGame())
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: the game is still new (<0.05h), there is no history to inherit - the decision is NOT written to disk and will be asked again on the next region load.");
                return;
            }

            // 4) Does the save actually contain this interior?
            //    A building the player never entered in 1000 days has no entry at all -
            //    and that is exactly right: the mod then does its normal first-time loot
            //    roll, so the house is found untouched, as it should be.
            bool ambiguous;
            if (!ResolveLegacySource(instance, out ambiguous))
            {
                if (ambiguous && !finalAttempt)
                {
                    // Buildings are probed in config order, so a sibling sharing this
                    // scene may simply not have claimed its key yet. Deciding now would
                    // be deciding on incomplete information, so no marker is written and
                    // the question is asked again at hydration time, by which point every
                    // sibling has been probed (see HydrateRoutine).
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
                if (s_DebugBounds)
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

        // Under ~3 minutes of played time means the save was made moments ago. The same
        // threshold CheckNewGameLootLock uses; the two must agree, because one decides
        // whether the previous playthrough's files are wiped and the other whether this
        // one has any history to inherit.
        private static bool IsBrandNewGame()
        {
            try
            {
                var timeOfDay = GameManager.GetTimeOfDayComponent();
                return timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f;
            }
            catch { return false; }
        }

        // ─────────────────────────────────────────────────────────────────────
        // IS AN EXISTING MARKER STILL AN ANSWER?
        //
        // Normally yes - that is the whole point of the marker, and re-importing over
        // the mod's own data would be far worse than not importing at all.
        //
        // The exception is a marker that says "new-game". Older builds wrote that at
        // minute zero of a playthrough and treated it as final, which is wrong twice
        // over:
        //
        //   * within one playthrough, the player can walk into an ORIGINAL interior
        //     scene afterwards (the spawn point put them there, or the mod's own
        //     fall-back portal did) and fill it with real history that then had to be
        //     imported - and never was;
        //
        //   * across playthroughs, the game hands the slot name of a deleted save to the
        //     next new game, and the mod's files are not deleted with the save. A
        //     "new-game" marker from the previous occupant of "sandbox30" answered for
        //     its replacement.
        //
        // So a "new-game" marker is honoured only while the game really is still new.
        // Once the clock has moved on it is deleted and the question asked properly.
        // Every other result stays final.
        private static bool ShouldHonourMarker(SeamlessInteriorInstance instance, string markerPath)
        {
            string result = ReadLegacyMarkerResult(markerPath);

            if (result == "new-game" && !IsBrandNewGame())
            {
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: a 'new game' marker was found but the game is no longer new - deleting the marker, the old save will be checked again.");
                return false;
            }

            // Older builds gave up on shared scenes too early; asked again while the mod owns no data here.
            if (result == "ambiguous" && !SaveStore.Exists(GetInactiveSceneGearEntryName(instance)))
            {
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: an old 'ambiguous' verdict is checked again.");
                return false;
            }

            if (s_DebugBounds)
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: the decision has already been made (marker='{result ?? "?"}'), skipping the import.");
            return true;
        }

        // The marker is the mod's own one-line JSON, so the value is pulled out by hand
        // rather than deserialized - a malformed file must not throw inside Run().
        private static string ReadLegacyMarkerResult(string markerPath)
        {
            try { return ExtractString(SaveStore.Read(markerPath), "\"result\":\"", "\""); }
            catch { return null; }
        }

        // For the F6 dump: the marker's verdict.
        private static string DescribeLegacyMarker(SeamlessInteriorInstance instance)
        {
            string entryName = GetLegacyMarkerEntryName(instance);
            if (!SaveStore.Exists(entryName)) return "(none)";
            return $"'{ReadLegacyMarkerResult(entryName) ?? "?"}'";
        }

        // ─────────────────────────────────────────────────────────────────────
        // SOURCE RESOLUTION
        //
        // Several buildings can share one interior scene (LakeCabinA_1/2/3 all use the
        // "LakeCabinA" scene). The game keeps them apart by storing INSTANCED scene
        // saves addressed by the entrance door's LoadScene GUID, so that is tried
        // first. The plain scene name is only accepted when this region has exactly ONE
        // building using that scene - otherwise three identical cabins would all import
        // the same data.
        // ─────────────────────────────────────────────────────────────────────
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

            // 1) The entrance door's GUID (handles instanced scenes exactly).
            //
            // The game stores an instanced scene under the key "<SceneName>_<door GUID>"
            // - confirmed against a real save's key list. The plain key name is tried
            // first because it needs no guid->file map to be intact, with the dedicated
            // guid lookup as a second chance.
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

            // 2) LAST UNCLAIMED INSTANCED KEY.
            //
            // Door resolution can fail for one building out of a set - the trigger may be
            // a loose object on the map rather than a child of the shell, or sit further
            // from the building than the search radius. When every OTHER building sharing
            // this scene has already claimed its key and exactly one key and one building
            // are left over, the pairing is forced and there is nothing to guess.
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

        // When exactly one instanced key and one building are left unpaired, that pairing
        // is the only one possible. Returns null in every other case - a guess between
        // two candidates would put one house's belongings in another.
        private static string FindLastUnclaimedInstancedKey(SeamlessInteriorInstance instance, string baseName)
        {
            if (string.IsNullOrEmpty(baseName)) return null;

            Il2CppSystem.Collections.Generic.List<string> keys;
            try { keys = SaveGameSlots.GetSceneKeysForCurrentSaveSlot(); }
            catch { return null; }
            if (keys == null) return null;

            string prefix = baseName + "_";

            // Keys this scene owns, minus the ones other buildings already took.
            var unclaimed = new List<string>();
            for (int index = 0; index < keys.Count; index++)
            {
                string key = keys[index];
                if (string.IsNullOrEmpty(key) || !key.StartsWith(prefix, System.StringComparison.Ordinal)) continue;

                bool taken = false;
                foreach (var other in ActiveInteriors.Values)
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
            foreach (var config in SupportedInteriors)
            {
                if (config.ExteriorSceneName != instance.Config.ExteriorSceneName) continue;
                if (config.InteriorSceneBaseName != baseName) continue;
                if (config.ResolvedInstanceId == instance.Config.ResolvedInstanceId) continue;

                SeamlessInteriorInstance other;
                if (!ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out other) || other == null)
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
                var facts = FindVanillaFacts(instance.Config.ResolvedInstanceId);
                if (facts == null || facts.Doors.Count == 0) return null;
                var region = RegionSaveOf(saveName, facts.Region ?? instance.Config.ExteriorSceneName, new Dictionary<string, RegionSave>());
                bool guessed;
                string key = facts.KeyFor(region.Choices, region.Doors, out absent, out guessed);
                if (absent) return null;
                return guessed ? null : key;
            }
            catch { absent = false; return null; }
        }

        private static bool LegacyKeyClaimedByOther(SeamlessInteriorInstance instance, string key)
        {
            foreach (var other in ActiveInteriors.Values)
                if (other != null && other != instance && other.LegacySourceId == key) return true;
            return false;
        }

        private static int CountInstancesSharingScene(SeamlessInteriorInstance instance)
        {
            int count = 0;
            foreach (var config in SupportedInteriors)
            {
                if (config.ExteriorSceneName != instance.Config.ExteriorSceneName) continue;
                if (config.InteriorSceneBaseName != instance.Config.InteriorSceneBaseName) continue;
                count++;
            }
            return count;
        }

        // Finds the exterior door that WOULD have loaded this interior in the vanilla
        // game, and returns its LoadScene GUID.
        //
        // The doors inside a clone are skipped: their m_SceneToLoad points back at the
        // region, not at the interior.
        private static string FindLegacyDoorGuid(SeamlessInteriorInstance instance)
        {
            string wanted = instance.Config.InteriorSceneBaseName;
            if (string.IsNullOrEmpty(wanted)) return null;

            Il2CppSystem.Collections.Generic.List<LoadScene> doors = null;
            try { doors = LoadScene.m_LoadScenesList; }
            catch { }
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
                if (IsUnderAnyMasterInterior(loadScene.transform)) continue;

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

        // Reads one entry out of the current save slot as a raw string.
        //
        // The game stores scene data either as a JSON string or as the serialized
        // object itself depending on version, so both are tried. Whichever works, the
        // caller ends up with the JSON text of a SceneSaveGameFormat.
        private static bool TryLoadSlotString(string saveName, string id, bool byGuid, out string raw)
        {
            raw = null;
            if (string.IsNullOrEmpty(saveName) || string.IsNullOrEmpty(id)) return false;

            try
            {
                string asString;
                bool succeeded = byGuid
                    ? SaveGameSlots.TryLoadDataFromSlotUsingGuid<string>(saveName, id, out asString)
                    : SaveGameSlots.TryLoadDataFromSlot<string>(saveName, id, out asString);

                // The result is only trusted when it actually looks like scene save data.
                // Asking for a string back can succeed and still hand over something
                // useless, depending on how the slot stored the entry.
                if (succeeded && LooksLikeSceneSave(asString))
                {
                    raw = asString;
                    return true;
                }
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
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
                if (s_DebugBounds)
                    ModLogger.Info($"[LEGACY] Slot read (object) failed: id={id} byGuid={byGuid} - {exception.Message}");
            }

            return false;
        }

        // A scene save is a JSON object carrying the SceneSaveGameFormat fields. This is
        // deliberately loose - the exact field set varies between game versions - but
        // strict enough to reject a value that is not scene data at all.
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

        // ─────────────────────────────────────────────────────────────────────
        // TRANSCODE - vanilla scene save -> the mod's own JSON files
        //
        // Runs inside the hydration coroutine, so the work is spread over frames: a
        // 1000 day building can hold a few hundred entries and parsing them all in one
        // frame would be a visible hitch.
        // ─────────────────────────────────────────────────────────────────────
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
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: the save could not be read - {exception.Message}"); }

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
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: SceneSaveGameFormat could not be parsed - {exception.Message}"); }

            if (saveFormat == null)
            {
                FailLegacyImport(instance, "parse-failed", "SceneSaveGameFormat cozulemedi");
                yield break;
            }

            // The blob can be hundreds of KB and it has been backed up to disk and parsed
            // into fmt; both the local and the cached reference go now.
            raw = null;
            instance.LegacyRawBlob = null;

            int gearCount = 0, containerCount = 0, stateCount = 0, placeableCount = 0;

            // ─── 1. Placed furniture and decorations ───
            //
            // THIS MUST COME FIRST, AND THE REASON IS NOT OBVIOUS.
            //
            // In The Long Dark a container IS a placeable: lockers, crates and drawers
            // can all be picked up and put down somewhere else. In a base the player has
            // lived in for a thousand days most of them HAVE been moved.
            //
            // The vanilla container records address a container by the position it ended
            // up at. The clone, freshly built from the scene template, still has every
            // container at its original factory position - so matching them before the
            // furniture has been moved compares two completely different layouts and
            // almost everything misses. (Measured on a real save: 5 matched, 68 missed.)
            //
            // Moving the furniture first puts the clone into the layout the save is
            // describing, and the container pass then lines up. It also creates the
            // containers the player crafted, which do not exist in the template at all.
            IEnumerator placeRoutine = ApplyLegacyPlaceablesRoutine(instance, saveFormat, count => placeableCount = count);
            while (placeRoutine.MoveNext()) yield return placeRoutine.Current;

            if (instance.MasterInterior == null)
            {
                instance.LegacyImport = LegacyImportState.Failed;
                yield break;
            }

            // Create the player's own furniture right now, for the same reason: a crafted
            // container has to EXIST before the container pass can find it.
            try { RestoreSpawnedPlaceables(instance); }
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: placed-object creation error - {exception.Message}"); }

            // Curing box contents and framed photos sit in their own lists of the old save.
            try { TranscodeDecorationStates(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: curing box/photo transfer error - {exception.Message}"); }
            yield return null;

            // ─── 2. Container contents ───
            try { containerCount = TranscodeContainers(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: container import error - {exception.Message}"); }
            yield return null;

            // ─── 3. Loose gear ───
            try { gearCount = TranscodeGear(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: gear import error - {exception.Message}"); }
            yield return null;

            // ─── 4. Broken / harvested / opened objects ───
            try { stateCount = TranscodeInteractiveStates(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: interaction state import error - {exception.Message}"); }
            yield return null;

            // ─── 5. Safehouse "clear junk" flag ───
            try { TranscodeJunk(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: junk state import error - {exception.Message}"); }

            // ─── 6. Fires still burning in the old save ───
            try { TranscodeFires(instance, saveFormat); }
            catch (System.Exception exception) { ModLogger.Warning($"[LEGACY] {id}: fire import error - {exception.Message}"); }

            WriteLegacyMarker(instance, "imported", instance.LegacySourceId,
                              gearCount, containerCount, stateCount, placeableCount);
            instance.LegacyImport = LegacyImportState.Done;

            ModLogger.Info($"[LEGACY] {id}: old save imported - {gearCount} items, {containerCount} containers, {stateCount} interaction states, {placeableCount} placed objects.");
        }

        // The import was promised but could not be delivered.
        //
        // SELF-HEALING: Run() suppressed this building's initial loot roll because the
        // import was going to provide the real contents. That promise is now broken, so
        // the "loot already generated" flag is cleared again. The marker written here
        // stops the import from being retried, so the NEXT region load takes the ordinary
        // first-time path and rolls the building's loot properly.
        //
        // For this session the building is left with the scene template's full candidate
        // set, i.e. too much loot rather than none - the harmless direction to fail in.
        private static void FailLegacyImport(SeamlessInteriorInstance instance, string result, string why)
        {
            string id = instance.Config.ResolvedInstanceId;

            ModLogger.Warning($"[LEGACY] {id}: {why}. Import canceled.");
            ModLogger.Warning($"[LEGACY] {id}: this building may show too much loot this session; it will return to the normal loot flow on the next region load. It is tried again on a new save of this game.");

            SetLootGenerated(instance.Config, false);

            WriteLegacyMarker(instance, result, instance.LegacySourceId, 0, 0, 0, 0);
            instance.LegacyImport = LegacyImportState.Failed;
            instance.LegacyRawBlob = null;
        }

        // ─────────────────────────────────────────────────────────────────────
        // RANDOM SPAWN CANDIDATES
        //
        // A RandomSpawnObject is not a spawner, it is a FILTER: the scene ships with
        // every candidate object present and enabled, and at runtime the component
        // leaves only as many enabled as the difficulty allows.
        //
        // Because a pre-mod building must not re-roll its loot, Run() suppresses the roll
        // and destroys the filter components - which leaves EVERY candidate enabled. For
        // gear that does not matter, since all loose gear is destroyed and respawned from
        // the imported list anyway. For everything else that is not gear it very much
        // does: the room fills up with objects the player's real save never had.
        //
        // The vanilla save records exactly which object each filter settled on, so that
        // decision can simply be replayed.
        //
        // MUST BE CALLED FROM Run(), BEFORE THE FILTER COMPONENTS ARE DESTROYED - once
        // they are gone there is no way to tell which objects were candidates.
        //
        // Deliberately conservative: without a usable record nothing is touched at all,
        // so a format surprise can only ever leave the old behaviour, never empty a room.
        public static int ApplyLegacyRandomSpawns(SeamlessInteriorInstance instance)
        {
            if (!IsLegacyImportPending(instance)) return 0;
            if (instance.MasterInterior == null) return 0;

            string raw = instance.LegacyRawBlob;
            if (string.IsNullOrEmpty(raw)) return 0;

            // Only this one field is pulled out of the blob: parsing the whole
            // SceneSaveGameFormat here would put the cost of the entire import back into
            // the loading screen, which is exactly what hydration exists to avoid.
            string blob = ExtractNestedJsonField(raw, "m_RandomSpawnObjectManagerSerialized");
            if (string.IsNullOrEmpty(blob)) return 0;

            RandomSpawnObjectSaveList list = null;
            try { list = Utils.DeserializeObject<RandomSpawnObjectSaveList>(blob); }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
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
                chosenNames.Add(CleanGearName(saveData.m_ObjectName));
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
                    string name = CleanGearName(gameObject.name);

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

        // How far a candidate may sit from the position recorded for it and still be the
        // same object. The clone is an exact copy of the scene, so this only absorbs
        // float round-tripping.
        private const float RANDOM_SPAWN_OBJECT_MATCH_RADIUS = 0.35f;

        // Pulls one nested "…Serialized" string out of a SceneSaveGameFormat blob without
        // deserializing the whole thing. The game escapes those payloads, so the value is
        // unescaped on the way out.
        private static string ExtractNestedJsonField(string blob, string fieldName)
        {
            string marker = "\"" + fieldName + "\"";
            int index = blob.IndexOf(marker, System.StringComparison.Ordinal);
            if (index < 0) return null;

            index = blob.IndexOf(':', index + marker.Length);
            if (index < 0) return null;

            int openingQuote = blob.IndexOf('"', index);
            if (openingQuote < 0) return null;

            int closingQuote = FindClosingQuote(blob, openingQuote + 1);
            if (closingQuote < 0) return null;

            return UnescapeJson(blob.Substring(openingQuote + 1, closingQuote - openingQuote - 1));
        }

        // ─── 1. Gear ───────────────────────────────────────────────────────────
        //
        // Vanilla: GearSaveList { m_SerializedItems: [ { m_PrefabName, m_SearializedGear } ] }
        // The position and rotation live inside m_SearializedGear as a
        // GearItemSaveDataProxy, already in interior-scene space = clone-local space.
        //
        // The mod's format keeps the serialized payload verbatim in "s", so the item's
        // full internal state (condition, decay, food/liquid, cooking pot contents)
        // survives untouched - exactly as it would have in the original scene.
        private static int TranscodeGear(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            string blob = saveFormat.m_GearManagerSerialized;
            if (string.IsNullOrEmpty(blob)) return 0;

            GearSaveList list = null;
            try { list = Utils.DeserializeObject<GearSaveList>(blob); }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[LEGACY-GEAR] GearSaveList could not be parsed: {exception.Message}");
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
                catch { }
                if (proxy == null) continue;

                Vector3 position = proxy.m_Position;
                Quaternion rotation = proxy.m_Rotation;

                // A degenerate quaternion would make the item vanish; identity is safer.
                if (rotation.x == 0f && rotation.y == 0f && rotation.z == 0f && rotation.w == 0f) rotation = Quaternion.identity;

                // The guid keeps the item's identity stable across later save/loads,
                // exactly as the mod's own save path expects.
                string guid = ExtractGuidFromSerialized(proxy.m_ObjectGuidSerialized);
                if (string.IsNullOrEmpty(guid) && !string.IsNullOrEmpty(proxy.m_ObjectGuidSerialized))
                {
                    // Some versions store the bare guid rather than a wrapper object.
                    string bare = proxy.m_ObjectGuidSerialized.Trim();
                    if (bare.Length > 0 && bare[0] != '{' && bare[0] != '[') guid = bare.Trim('"');
                }

                // SCALE IS DELIBERATELY WRITTEN AS ZERO, MEANING "DO NOT TOUCH IT".
                //
                // The vanilla gear record has no scale field at all, and writing 1 in its
                // place is not a harmless default: the game parents some items to a place
                // point on a shelf or workbench, and those anchors carry their own scale.
                // Forcing localScale to 1 threw that away and the item ballooned - a
                // hacksaw the height of the player, a bandage bigger than the player.
                //
                // The restore skips the assignment for a zero scale, leaving whatever the
                // game's own deserialize produced, which is by definition correct.
                entries.Add(
                    $"{{\"name\":\"{EscapeJson(prefabName)}\",\"guid\":\"{EscapeJson(guid ?? "")}\"," +
                    $"\"px\":{position.x:R},\"py\":{position.y:R},\"pz\":{position.z:R}," +
                    $"\"rx\":{rotation.x:R},\"ry\":{rotation.y:R},\"rz\":{rotation.z:R},\"rw\":{rotation.w:R}," +
                    $"\"sx\":0,\"sy\":0,\"sz\":0,\"a\":true," +
                    $"\"s\":\"{EscapeJson(serialized)}\"}}");
            }

            string path = GetInactiveSceneGearEntryName(instance);
            if (path == null) return 0;

            // NOTE: the file is written even when it ends up empty. An empty gear file
            // is meaningful - it tells RestoreInactiveSceneGearItems to clear the raw
            // template loot out of a building the player already stripped bare.
            SaveStore.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
            return entries.Count;
        }

        // ─── 2. Containers ─────────────────────────────────────────────────────
        //
        // Vanilla addresses a container by GUID or by its world position in the
        // original scene. The mod addresses it by "<name>###<index>", where the index
        // counts equal names in GetComponentsInChildren order.
        //
        // So the vanilla entries are matched against the clone's own containers - by
        // guid where possible, by local position otherwise - and rewritten under the
        // mod's key.
        private static int TranscodeContainers(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            string blob = saveFormat.m_ContainerManagerSerialized;
            if (string.IsNullOrEmpty(blob)) return 0;

            ContainerSaveList list = null;
            try { list = Utils.DeserializeObject<ContainerSaveList>(blob); }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[LEGACY-CONTAINER] ContainerSaveList could not be parsed: {exception.Message}");
                return 0;
            }

            if (list == null || list.m_SerializedContainers == null) return 0;

            Transform interiorTransform = instance.MasterInterior.transform;

            // Build the clone's container table in exactly the order SaveContainerData
            // and RestoreContainerData use, so the keys line up.
            var containers = instance.MasterInterior.GetComponentsInChildren<Container>(true);
            var nameCounter = new Dictionary<string, int>();
            var keys = new string[containers.Length];
            var localPositions = new Vector3[containers.Length];
            var guids = new string[containers.Length];
            var claimed = new bool[containers.Length];

            for (int index = 0; index < containers.Length; index++)
            {
                var container = containers[index];
                if (container == null) { keys[index] = null; continue; }

                string cname = container.gameObject.name;
                int otherIndex;
                if (!nameCounter.TryGetValue(cname, out otherIndex)) otherIndex = 0;
                nameCounter[cname] = otherIndex + 1;

                keys[index] = $"{cname}###{otherIndex}";
                localPositions[index] = interiorTransform.InverseTransformPoint(container.transform.position);

                var guidComponent = container.GetComponent<ObjectGuid>();
                string guid = (guidComponent != null) ? ModGuid(guidComponent) : null;
                // CloneContainerGuidFixPatch appends "_CLONE" so the clone's containers
                // do not mirror the originals; strip it back off for matching.
                if (!string.IsNullOrEmpty(guid) && guid.EndsWith("_CLONE"))
                    guid = guid.Substring(0, guid.Length - "_CLONE".Length);
                guids[index] = guid;
            }

            // Clean object names, for the prefab-name fallback below.
            var names = new string[containers.Length];
            for (int index = 0; index < containers.Length; index++)
                names[index] = (containers[index] != null) ? CleanGearName(containers[index].gameObject.name) : null;

            var entries = new List<string>();
            int byGuid = 0, byPosition = 0, byName = 0, missed = 0;

            for (int savedContainerIndex = 0; savedContainerIndex < list.m_SerializedContainers.Count; savedContainerIndex++)
            {
                ContainerSaveData csd = list.m_SerializedContainers[savedContainerIndex];
                if (csd == null) continue;
                if (string.IsNullOrEmpty(csd.m_SearializedContainer)) continue;

                int target = -1;

                // 1) Guid: exact and position independent.
                if (!string.IsNullOrEmpty(csd.m_Guid))
                {
                    for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                    {
                        if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                        if (guids[innerIndex] == csd.m_Guid) { target = innerIndex; break; }
                    }
                    if (target >= 0) byGuid++;
                }

                // 2) Position. By now the furniture has been moved into the layout the
                //    save describes (see the ordering note in TranscodeLegacySaveRoutine),
                //    so this is an almost exact comparison.
                if (target < 0)
                {
                    float bestSquaredDistance = CONTAINER_MATCH_RADIUS * CONTAINER_MATCH_RADIUS;
                    for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                    {
                        if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                        float squaredDistance = (localPositions[innerIndex] - csd.m_Position).sqrMagnitude;
                        if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; target = innerIndex; }
                    }
                    if (target >= 0) byPosition++;
                }

                // 3) Same prefab, nearest one. Last resort for a container whose exact
                //    position could not be reproduced - putting its contents in the same
                //    kind of container a metre away is far better than losing them.
                if (target < 0 && !string.IsNullOrEmpty(csd.m_PrefabName))
                {
                    string wanted = CleanGearName(csd.m_PrefabName);
                    float bestSquaredDistance = CONTAINER_NAME_MATCH_RADIUS * CONTAINER_NAME_MATCH_RADIUS;
                    for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                    {
                        if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                        if (!string.Equals(names[innerIndex], wanted, System.StringComparison.Ordinal)) continue;

                        float squaredDistance = (localPositions[innerIndex] - csd.m_Position).sqrMagnitude;
                        if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; target = innerIndex; }
                    }
                    if (target >= 0) byName++;
                }

                if (target < 0)
                {
                    // The first few misses are reported at normal log level, together with
                    // the closest thing the clone does have. Without that pairing a
                    // mismatch is impossible to diagnose from a log - the numbers alone
                    // never say whether the positions, the names or the guids drifted.
                    if (missed < CONTAINER_MISS_SAMPLES)
                    {
                        int nearest = -1;
                        float nearestSquaredDistance = float.MaxValue;
                        for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                        {
                            if (keys[innerIndex] == null) continue;
                            float squaredDistance = (localPositions[innerIndex] - csd.m_Position).sqrMagnitude;
                            if (squaredDistance < nearestSquaredDistance) { nearestSquaredDistance = squaredDistance; nearest = innerIndex; }
                        }

                        string near = (nearest >= 0)
                            ? $"nearest clone container='{names[nearest]}' distance={Mathf.Sqrt(nearestSquaredDistance):F2}m guid='{guids[nearest] ?? "-"}'"
                            : "the clone has no containers";

                        ModLogger.Info($"[LEGACY-CONTAINER] NO MATCH prefab='{csd.m_PrefabName}' guid='{csd.m_Guid}' pos={csd.m_Position} | {near}");
                    }

                    missed++;
                    continue;
                }

                claimed[target] = true;

                // Same shape SaveContainerData writes: the position is the identity the
                // restore matches on, the key is only kept for older files.
                Vector3 localPosition = localPositions[target];
                entries.Add($"{{\"key\":\"{EscapeJson(keys[target])}\",\"n\":\"{EscapeJson(names[target] ?? "")}\"," +
                            $"\"px\":{localPosition.x:R},\"py\":{localPosition.y:R},\"pz\":{localPosition.z:R}," +
                            $"\"data\":\"{EscapeJson(csd.m_SearializedContainer)}\"}}");
            }

            int matched = byGuid + byPosition + byName;
            ModLogger.Info($"[LEGACY-CONTAINER] {instance.Config.ResolvedInstanceId}: {matched}/{list.m_SerializedContainers.Count} containers matched (guid={byGuid}, position={byPosition}, name={byName}), {missed} did not match. The clone has {containers.Length} containers.");

            // When most of them missed, the numbers alone cannot say why. Showing what
            // the clone actually holds next to what the save expected is what turns
            // "68 missed" into an answer.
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

            string path = GetContainerEntryName(instance);
            if (path == null) return 0;

            SaveStore.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
            return matched;
        }

        // How close a vanilla container position has to be to a clone container's local
        // position to count as the same object. The furniture has already been moved into
        // the saved layout, so this only has to absorb float round-tripping.
        private const float CONTAINER_MATCH_RADIUS = 0.25f;

        // Radius for the "same prefab, nearest one" fallback. Generous on purpose: it is
        // only ever reached when neither the guid nor the exact position matched.
        private const float CONTAINER_NAME_MATCH_RADIUS = 3.0f;

        // How many unmatched containers to describe in the log before going quiet.
        private const int CONTAINER_MISS_SAMPLES = 6;

        // ─── 3. Interaction state ──────────────────────────────────────────────
        //
        // Harvestables, open/closers and broken-down objects. Locks and smashables need
        // no work of their own: the game nests them inside the OpenClose and GearItem
        // payloads, so they come along for free.
        //
        // The mod's key scheme is "<TAG>|g:<guid>", built by BuildStateKey from the
        // guid inside the serialized payload. The vanilla proxies carry the same guid
        // (the clone inherits the scene template's ObjectGuid values), so the key can be
        // written directly without touching the clone at all.
        private static int TranscodeInteractiveStates(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            var entries = new List<string>();
            var usedKeys = new HashSet<string>();

            int stateCount = 0;
            stateCount += CollectLegacyStates(saveFormat.m_BreakDownObjectsSerialized, TAG_BREAKDOWN, instance, entries, usedKeys);
            stateCount += CollectLegacyStates(saveFormat.m_HarvestablesSerialized, TAG_HARVESTABLE, instance, entries, usedKeys);
            stateCount += CollectLegacyStates(saveFormat.m_OpenClosersSerialized, TAG_OPENCLOSE, instance, entries, usedKeys);
            stateCount += CollectLegacyBrokenDecorations(saveFormat, entries, usedKeys);

            string path = GetInteractiveStateEntryName(instance);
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

                string key = $"{TAG_BROKENDECO}|g:{brokenDecorationItemData.m_ItemId}";
                if (!usedKeys.Add(key)) continue;

                string data = $"{{\"m_Guid\":\"{brokenDecorationItemData.m_ItemId}\",\"m_State\":\"{brokenDecorationItemData.m_State}\"}}";
                entries.Add($"{{\"k\":\"{EscapeJson(key)}\",\"d\":\"{EscapeJson(data)}\"}}");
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

                string guid = ExtractGuidFromSerialized(element);
                if (string.IsNullOrEmpty(guid))
                {
                    // Without a guid the mod's fallback key needs the object's NAME,
                    // which the vanilla proxy does not carry. Skipping is the only safe
                    // choice: an ambiguous entry applied to the wrong object is worse
                    // than a missing one (BuildStateKey makes the same trade-off).
                    if (s_DebugBounds)
                        ModLogger.Info($"[LEGACY-STATE] {typeTag}: record without a guid skipped.");
                    continue;
                }

                string key = $"{typeTag}|g:{guid}";
                if (!usedKeys.Add(key)) continue;

                entries.Add($"{{\"k\":\"{EscapeJson(key)}\",\"d\":\"{EscapeJson(element)}\"}}");
                count++;
            }

            return count;
        }

        // ─── 6. Fires ──────────────────────────────────────────────────────────
        // The old scene's FireManager records, put on the clone's fires by guid. The fires
        // are registered first, or the region's next save would not write them.
        private static void TranscodeFires(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            if (string.IsNullOrEmpty(saveFormat.m_FireManagerSerialized) || instance.MasterInterior == null) return;

            var registered = RealFires();
            foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
                if (fire != null && (registered == null || !registered.Contains(fire))) Il2Cpp.FireManager.AddFire(fire);

            int lit = RestoreCloneFireStates(saveFormat.m_FireManagerSerialized, instance);
            if (lit > 0)
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: {lit} fires still burning in the old save were carried over.");
        }

        // ─── 4. Junk ───────────────────────────────────────────────────────────
        private static void TranscodeJunk(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            bool cleared = false;
            try { cleared = saveFormat.m_JunkManagedSerialized.m_ClearedJunk; }
            catch { }

            string path = GetJunkStateEntryName(instance);
            if (path == null) return;

            SaveStore.Write(path, $"{{\"cleared\":{(cleared ? "true" : "false")}}}");
        }

        // ─── 5. Placed furniture and decorations ───────────────────────────────
        //
        // The vanilla placement list holds two very different kinds of thing, and they
        // need opposite treatment:
        //
        //   a) SCENE FURNITURE THE PLAYER MOVED. The object exists in the clone already
        //      (same guid, straight from the scene template), so only its transform has
        //      to be corrected - in place, right now. It must NOT be handed to the
        //      game's placement system: the clone's template placeables are deliberately
        //      invalidated so the vanilla save never adopts them.
        //
        //   b) FURNITURE THE PLAYER PUT DOWN. There is nothing in the clone to match, so
        //      the object has to be re-created. Those entries are written into the mod's
        //      own _spawn_placeables.json, which is re-applied on every load from then on
        //      (see SaveSpawnedPlaceables / RestoreSpawnedPlaceables). Handing them to
        //      the vanilla registry instead would not survive: PlaceableManager.Add is
        //      blocked while any building is still cloning.
        //
        // The vanilla positions are already in interior-scene space, which IS the mod's
        // clone-local space, so the spawn file can be written without any conversion.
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
                catch { }

                // NOTE: only the guid is required here.
                //
                // A "removed" record carries NOTHING ELSE - no name, no position, no
                // payload at all; m_Serialized is null. It is a tombstone, and the guid is
                // the whole of its content. Demanding a payload up front (as this loop
                // originally did) silently threw away every one of them - 406 of the 849
                // records in a real thousand-day save - which is precisely why the
                // imported building looked like the player's belongings dropped into an
                // untouched room.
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

                    // NEVER touch something the player is holding or carrying. A guid can
                    // resolve to an object that has since ended up on the player, and
                    // moving or disabling that would take an item out of their hands.
                    if (inClone && IsPlayerOrInventory(target.transform)) continue;

                    // ─── (c) THINGS THAT ARE NO LONGER IN THE BUILDING ───
                    //
                    // The player picked this chair up, carried it away, or broke it down.
                    // The clone was built from the untouched scene template, so it still
                    // HAS that chair. The template copy has to be switched off.
                    if (state == Il2CppTLD.Placement.PlacementState.Removed ||
                        state == Il2CppTLD.Placement.PlacementState.OnPlayer)
                    {
                        if (!IsLegacyRemovedHandlingEnabled) continue;

                        if (inClone)
                        {
                            target.gameObject.SetActive(false);
                            target.m_Invalidated = true;
                            instance.LegacyRemovedGuids.Add(info.m_Guid);
                            removedCount++;

                            if (s_DebugBounds)
                                ModLogger.Info($"[LEGACY-PLACEABLE] REMOVED: '{target.gameObject.name}' guid={info.m_Guid}");
                        }
                        else
                        {
                            missingRemovals++;
                        }
                        continue;
                    }

                    var data = info.m_Serialized;
                    if (data == null) continue;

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
                            spawnEntries.Add($"{{\"g\":\"{EscapeJson(info.m_Guid)}\",\"d\":\"{EscapeJson(serialized)}\"}}");

                            // Mark it as the player's own from the moment it is imported,
                            // so the passes that follow never mistake it for scene
                            // furniture and switch it off or drop it from the save.
                            instance.SpawnedPlaceableGuids.Add(info.m_Guid);

                            spawnCount++;
                            applied++;
                        }
                    }
                }
                catch (System.Exception exception)
                {
                    if (s_DebugBounds)
                        ModLogger.Info($"[LEGACY-PLACEABLE] '{info.m_Guid}' could not be applied: {exception.Message}");
                }

                if (FrameBudget.Exceeded())
                {
                    yield return null;
                    if (instance.MasterInterior == null) break;
                }
            }

            // Written even when empty: an empty file means "the player placed nothing
            // here", and RestoreSpawnedPlaceables must not resurrect a stale list.
            string spawnPath = GetSpawnedPlaceableEntryName(instance);
            if (spawnPath != null)
                SaveStore.Write(spawnPath, "[\n" + string.Join(",\n", spawnEntries) + "\n]");

            ModLogger.Info($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: {movedCount} moved, {spawnCount} placed by the player, {removedCount} removed (disabled in the clone), {missingRemovals} removed but not present in the clone (total records {list.Count}).");

            // WHAT THE SAVE ACTUALLY HANDED OVER.
            //
            // "0 tasinmis" has two completely different causes and the counts above
            // cannot tell them apart: either the records were there and none of them
            // matched a guid in the clone, or the save carried no transforms in the
            // first place (every record a bare Removed tombstone). Only the second is
            // normal, and only this breakdown says which one happened.
            ModLogger.Info($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: record dump - Active={activeStateCount} Removed={removedStateCount} OnPlayer={onPlayerStateCount} Inactive={inactiveStateCount} Unregistered={unregisteredStateCount} | records carrying a position={withPayload}, guid found in the clone={guidHits}.");

            // A save with records but no transforms among them is the signature of one
            // specific regression: something refusing the game's own
            // PlaceableManager.Add while the player was inside the original interior, so
            // the save kept every "picked up" and lost every "put down".
            // (see PreventPlaceableAutoRegisterPatch / IsInteriorLoadedAsCloneTemplate)
            if (withPayload == 0 && list.Count > 0)
                ModLogger.Warning($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: the placement list in the old save holds {list.Count} records but none of them carries a position (all 'removed'). The placements in the original scene were never written to the game's save - furniture positions cannot be imported.");

            if (onDone != null) onDone(applied);
        }


        // ─── Marker ────────────────────────────────────────────────────────────
        private static void WriteLegacyMarker(SeamlessInteriorInstance instance, string result, string sourceId,
                                              int gear, int containers, int states, int placeables)
        {
            string json =
                $"{{\"v\":1,\"result\":\"{EscapeJson(result)}\",\"source\":\"{EscapeJson(sourceId ?? "")}\"," +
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

        // Splits a top-level JSON array into its element substrings, without
        // deserializing anything. Quote and escape aware, so a payload that itself
        // contains an escaped JSON document (which the game's nested "*Serialized"
        // fields all do) cannot break the split.
        private static List<string> SplitJsonArray(string json)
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

        // The game writes these aggregate lists either as an array of objects or as an
        // array of already-serialized strings, depending on the type. A string element
        // is unwrapped so the caller always sees the object text itself.
        private static string UnwrapJsonStringElement(string element)
        {
            if (string.IsNullOrEmpty(element) || element[0] != '"') return element;

            int end = FindClosingQuote(element, 1);
            if (end < 0) return element;

            return UnescapeJson(element.Substring(1, end - 1));
        }

        // ─────────────────────────────────────────────────────────────────────
        // F6 DIAGNOSTIC
        //
        // The scene keys a save really contains cannot be guessed from outside the
        // game. This dumps them, plus what the mod resolved for every building, so a
        // mismatch can be spotted and fixed with LegacySceneKeyOverride.
        // ─────────────────────────────────────────────────────────────────────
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
                ModLogger.Warning($"[LEGACY-DIAG] Scene keys could not be read: {exception.Message}");
            }

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null) continue;

                string doorGuid = null;
                try { doorGuid = FindLegacyDoorGuid(instance); } catch { }

                // WHY the state is what it is, not just what it is.
                //
                // "durum=NotNeeded kaynak=None" on its own is unreadable: it is the same
                // line whether the building was never visited, was already imported, or
                // was silenced by a leftover marker from a deleted playthrough. The
                // marker file holds the actual reason, so it is printed with it.
                ModLogger.Info($"[LEGACY-DIAG] {instance.Config.ResolvedInstanceId}: scene='{instance.Config.InteriorSceneBaseName}' state={instance.LegacyImport} source={instance.LegacySource} id='{instance.LegacySourceId ?? "-"}' doorGUID='{doorGuid ?? "-"}' hydrated={instance.ContentHydrated} marker={DescribeLegacyMarker(instance)}");
            }

            DumpCarriedWeightDiagnostics();
            DumpOversizedItemDiagnostics();
        }

        // ─── Carried weight ───
        //
        // The backpack listing and the carried-weight readout come from different places:
        // the list shows each item, the readout sums what the game believes is being
        // carried. When they disagree - items adding up to 27kg while the readout says 2 -
        // the interesting values are the override flag and the decoration total.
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

                // How many of the player's carried decorations the placement registry
                // still knows about. If the backpack shows furniture but this is 0, the
                // records were lost and their weight cannot be counted.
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
                ModLogger.Warning($"[WEIGHT-DIAG] Could not be read: {exception.Message}");
            }
        }

        // ─── Oversized items ───
        //
        // Reports anything in the building the player is standing in whose world scale is
        // far from its prefab's, which is what "a bandage bigger than the player" looks
        // like from code.
        private static void DumpOversizedItemDiagnostics()
        {
            var instance = GetInstancePlayerIsIn();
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

                // Items inside a container are scaled by the game itself so they fit the
                // drawer or box they sit in - a fish at 0.35 in a fridge door is correct,
                // not a bug. Reporting those buries the real cases in noise.
                if (IsInsideContainer(gear.transform, interiorTransform)) continue;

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

        // ─── Why is something in this building not on screen? ───
        //
        // "It is gone" has three completely different causes and they need different
        // fixes, so the report separates them:
        //
        //   the GameObject is switched off        - something decided it should not exist
        //   switched on but every renderer is off - the visibility pass never reached it
        //   neither                               - it is fine, look elsewhere
        //
        // For a switched-off object it also says WHO switched it off, which is the part
        // no amount of staring at the hierarchy can tell you.
        private static void DumpMissingObjectDiagnostics(SeamlessInteriorInstance instance)
        {
            int inactive = 0, invisible = 0, fine = 0;

            // Counted separately, because they mean completely different things.
            //
            // A dark piece of SCENE furniture is usually correct - the player broke it
            // down for wood or cleared it as junk, and the interior is supposed to come
            // back stripped. A dark object the PLAYER PUT THERE is always a bug, and it
            // is the one worth reading about, so those are the ones listed.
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

                // Did the game itself hide this because the player broke it down? That is
                // the single most common legitimate reason for scene furniture to be dark,
                // and until it is ruled out every count here is unreadable.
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
                catch { }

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
                    why = "sablon objesi, kapatani bilmiyoruz";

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
