using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SeamlessInteriors
{
    // Prepares a save for uninstall: writes every building's data into the game's save under the key the base game reads for that interior scene.
    internal static class VanillaExport
    {
        private static bool s_VanillaExportArmed;

        // Settings page: save once with the export on.
        public static void RequestVanillaExport()
        {
            if (string.IsNullOrEmpty(SaveGameSystem.m_CurrentSaveName))
            {
                ShowExportMessage("Seamless Interiors: load your save first.");
                return;
            }
            MelonCoroutines.Start(VanillaExportRoutine());
        }

        private static IEnumerator VanillaExportRoutine()
        {
            yield return null;
            s_VanillaExportArmed = true;
            ShowExportMessage("Seamless Interiors: saving your buildings for the base game...");
            try { GameManager.TriggerSurvivalSaveAndDisplayHUDMessage(); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[UNINSTALL] Could not start the save", exception);
            }
        }

        internal static string GetExportFilePath(string saveName, string instanceId, string suffix)
        {
            return Path.Combine(ModServices.ModPaths.DataDirectory(), saveName + "_" + instanceId + suffix);
        }

        // SaveSceneData postfix (last), after the mod's own files and SC+'s records were written for this save.
        public static void WriteVanillaExportIfArmed(SlotData slot)
        {
            VanillaIndex.UpdateAllVanillaFacts();

            if (!s_VanillaExportArmed || slot == null) return;
            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName) || !SaveIdentity.SlotBelongsToSave(slot, saveName)) return;
            s_VanillaExportArmed = false;

            int written = 0, failed = 0;
            var missing = new Dictionary<string, int>();
            var usedKeys = new HashSet<string>();
            var exported = new List<VanillaRoomFacts>();
            var fireCache = new Dictionary<string, Dictionary<string, string>>();
            var regionCache = new Dictionary<string, RegionSave>();

            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                string instanceId = config.ResolvedInstanceId;

                // A building the mod owns has its gear file, so ProbeLegacySave never imports it again.
                if (!ModServices.Saves.Exists(instanceId + "_inactive_scene_gear.json")) continue;

                try
                {
                    VanillaRoomFacts facts = null;
                    SeamlessInteriorInstance live;
                    if (ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(instanceId, out live) && live != null && live.VanillaFacts != null && live.VanillaFacts.HasTransform)
                        facts = live.VanillaFacts;
                    if (facts == null) facts = VanillaIndex.FindVanillaFacts(instanceId);
                    VanillaIndex.BorrowSceneFacts(facts);
                    if (facts == null || !facts.HasTransform || string.IsNullOrEmpty(facts.Key))
                    {
                        int missingCount;
                        missing.TryGetValue(config.ExteriorSceneName, out missingCount);
                        missing[config.ExteriorSceneName] = missingCount + 1;
                        ModLogger.Warning($"[UNINSTALL] {instanceId}: no index for this building, skipped.");
                        continue;
                    }
                    // The door of the town layout this save has (Milton's random houses).
                    bool absent, guessed;
                    var regionSave = RegionSaveOf(saveName, facts.Region, regionCache);
                    string key = facts.KeyFor(regionSave.Choices, regionSave.Doors, out absent, out guessed);
                    if (absent)
                    {
                        ModLogger.Info($"[UNINSTALL] {instanceId}: not part of this save's town layout, skipped.");
                        continue;
                    }
                    if (guessed && key != null && key != facts.Scene)
                        ModLogger.Warning($"[UNINSTALL] {instanceId}: the door's id in this save was not found, the index's is used ({key}).");
                    if (string.IsNullOrEmpty(key) || !usedKeys.Add(key))
                    {
                        ModLogger.Warning($"[UNINSTALL] {instanceId}: key '{key}' already used, skipped.");
                        failed++;
                        continue;
                    }
                    facts.ExportKey = key;

                    string summary;
                    string json = BuildVanillaSceneJson(saveName, instanceId, facts, FireRecordsOf(saveName, facts.Region, fireCache), out summary);
                    var saveFormat = Utils.DeserializeObject<SceneSaveGameFormat>(json);
                    if (saveFormat == null || string.IsNullOrEmpty(saveFormat.m_GearManagerSerialized))
                    {
                        ModLogger.Warning($"[UNINSTALL] {instanceId}: scene record could not be built, skipped.");
                        failed++;
                        continue;
                    }

                    BackUpVanillaKey(saveName, instanceId, key);
                    if (!SaveGameSlots.SaveDataToSlot(slot, key, saveFormat))
                    {
                        ModLogger.Warning($"[UNINSTALL] {instanceId}: the game refused the record '{key}'.");
                        failed++;
                        continue;
                    }

                    try { File.WriteAllText(GetExportFilePath(saveName, instanceId, "_vanilla_export.json"), json); } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] File.WriteAllText failed", exception); }
                    ModLogger.Info($"[UNINSTALL] {instanceId} -> '{key}': {summary}");
                    exported.Add(facts);
                    written++;
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[UNINSTALL] {instanceId}: error", exception);
                    failed++;
                }
            }

            // The region's own records of the clones' containers would land in a lost-and-found box (SI destroys those boxes).
            StripCloneContainersFromRegions(slot, saveName, exported);

            // Objects moved with Safehouse Customization+ go to the interior's own SC+ records.
            ModExceptions.ExportSafehouseCustomizationPlus(exported, saveName);

            // Which buildings the game now holds, for a reinstall after playing without the mod (VanillaReturn.cs).
            VanillaReturn.RecordVanillaExport(saveName, exported);

            ReportVanillaExport(written, failed, missing);
        }

        // Tells the player how many buildings were written back to the game's save.
        private static void ReportVanillaExport(int written, int failed, Dictionary<string, int> missing)
        {
            var message = new StringBuilder($"Seamless Interiors: {written} buildings are ready for the base game.");
            if (failed > 0) message.Append($" {failed} could not be written (see the log).");
            if (missing.Count > 0)
            {
                var parts = new List<string>();
                foreach (var pair in missing) parts.Add($"{pair.Key} ({pair.Value})");
                message.Append(" Not prepared, enter these regions once and repeat: ").Append(string.Join(", ", parts)).Append('.');
            }
            ModLogger.Info($"[UNINSTALL] {message}");
            ShowExportMessage(message.ToString());
        }

        // A region's container record belongs to a clone when its id is an interior scene's (or carries "_CLONE"),
        // or it lies inside an SI room and has the name of one of that room's containers.
        private static void StripCloneContainersFromRegions(SlotData slot, string saveName, List<VanillaRoomFacts> exported)
        {
            // Every region the mod has buildings in; one the player never visited has no record and is skipped.
            var regions = new HashSet<string>();
            foreach (var config in InteriorCatalog.SupportedInteriors) regions.Add(config.ExteriorSceneName);

            foreach (string region in regions)
            {
                try
                {
                    SceneSaveGameFormat saveFormat = null;
                    string raw;
                    if (!SaveGameSlots.TryLoadDataFromSlot<SceneSaveGameFormat>(saveName, region, out saveFormat) || saveFormat == null)
                    {
                        saveFormat = null;
                        if (LegacyImport.TryLoadSlotString(saveName, region, false, out raw)) saveFormat = Utils.DeserializeObject<SceneSaveGameFormat>(raw);
                    }
                    if (saveFormat == null || string.IsNullOrEmpty(saveFormat.m_ContainerManagerSerialized)) continue;

                    var list = Utils.DeserializeObject<ContainerSaveList>(saveFormat.m_ContainerManagerSerialized);
                    if (list == null || list.m_SerializedContainers == null) continue;

                    // Every SI building of the region, exported or not: their clones all leave records.
                    var rooms = new List<VanillaRoomFacts>();
                    var interiorIds = new HashSet<string>();
                    foreach (var config in InteriorCatalog.SupportedInteriors)
                    {
                        if (config.ExteriorSceneName != region) continue;
                        SeamlessInteriorInstance live;
                        VanillaRoomFacts vanillaRoomFacts = ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out live) && live != null ? live.VanillaFacts : null;
                        if (vanillaRoomFacts == null) vanillaRoomFacts = VanillaIndex.FindVanillaFacts(config.ResolvedInstanceId);
                        if (vanillaRoomFacts == null) continue;
                        VanillaIndex.BorrowSceneFacts(vanillaRoomFacts);
                        rooms.Add(vanillaRoomFacts);
                        foreach (var containerFact in vanillaRoomFacts.Containers) interiorIds.Add(containerFact.Guid);
                    }

                    var removedNames = new List<string>();
                    for (int innerIndex = list.m_SerializedContainers.Count - 1; innerIndex >= 0; innerIndex--)
                    {
                        var containerSaveData = list.m_SerializedContainers[innerIndex];
                        if (containerSaveData == null || !IsCloneContainerRecord(containerSaveData, region, rooms, interiorIds)) continue;
                        removedNames.Add(containerSaveData.m_PrefabName);
                        list.m_SerializedContainers.RemoveAt(innerIndex);
                    }
                    if (removedNames.Count == 0) continue;

                    string backup = GetExportFilePath(saveName, region, "_region_before_export.json");
                    try { if (!File.Exists(backup)) File.WriteAllText(backup, Utils.SerializeObject(saveFormat)); } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] File.WriteAllText failed", exception); }

                    saveFormat.m_ContainerManagerSerialized = Utils.SerializeObject(list);
                    if (SaveGameSlots.SaveDataToSlot(slot, region, saveFormat))
                        ModLogger.Info($"[UNINSTALL] {region}: {removedNames.Count} clone containers taken out of the region's record ({string.Join(", ", removedNames)}).");
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[UNINSTALL] {region}: region record not cleaned", exception);
                }
            }
        }

        private static bool IsCloneContainerRecord(ContainerSaveData containerSaveData, string region, List<VanillaRoomFacts> rooms, HashSet<string> interiorIds)
        {
            if (!string.IsNullOrEmpty(containerSaveData.m_Guid) && (containerSaveData.m_Guid.EndsWith("_CLONE") || interiorIds.Contains(containerSaveData.m_Guid))) return true;
            string name = SaveText.CleanGearName(containerSaveData.m_PrefabName ?? "");
            foreach (var vanillaRoomFacts in rooms)
            {
                if (vanillaRoomFacts.Region != region || !vanillaRoomFacts.HasTransform || !vanillaRoomFacts.ContainsLocal(vanillaRoomFacts.ToLocal(containerSaveData.m_Position), 0.5f)) continue;
                foreach (var containerFact in vanillaRoomFacts.Containers)
                    if (containerFact.Name == name) return true;
            }
            return false;
        }

        private static void ShowExportMessage(string text)
        {
            try { HUDMessage.AddMessage(text, 10f, true, true); } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] HUDMessage.AddMessage failed", exception); }
        }

        // Before a key is replaced, its current value is kept once in the mod's data folder.
        private static void BackUpVanillaKey(string saveName, string instanceId, string key)
        {
            string path = GetExportFilePath(saveName, instanceId, "_vanilla_before_export.json");
            if (File.Exists(path)) return;
            string raw;
            if (LegacyImport.TryLoadSlotString(saveName, key, false, out raw) && !string.IsNullOrEmpty(raw))
            {
                try { File.WriteAllText(path, raw); } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] File.WriteAllText failed", exception); }
            }
        }

        // ─── The key the base game reads ───
        // An instanced scene is saved as "<scene>_<door guid>", any other as "<scene>".
        internal static string ResolveVanillaSceneKey(SeamlessInteriorInstance instance)
        {
            string scene = instance.Config.InteriorSceneBaseName;
            if (string.IsNullOrEmpty(scene)) return null;

            string over = instance.Config.LegacySceneKeyOverride;
            if (!string.IsNullOrEmpty(over)) return over;

            bool shared = LegacyImport.CountInstancesSharingScene(instance) > 1;
            LoadScene door = FindVanillaEntryDoor(instance, shared);
            if (door != null) return door.m_SceneCanBeInstanced ? scene + "_" + door.m_GUID : scene;

            // The key a pre-mod import read is the right one too.
            if (instance.LegacySource == LegacySourceKind.Name && !string.IsNullOrEmpty(instance.LegacySourceId))
                return instance.LegacySourceId;

            return shared ? null : scene;
        }

        private static LoadScene FindVanillaEntryDoor(SeamlessInteriorInstance instance, bool shared)
        {
            string wanted = instance.Config.InteriorSceneBaseName;
            Il2CppSystem.Collections.Generic.List<LoadScene> doors = null;
            try { doors = LoadScene.m_LoadScenesList; } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] LoadScene.m_LoadScenesList failed", exception); }
            if (doors == null) return null;

            // A door of a town layout the save did not pick is switched off; the live one wins.
            LoadScene best = null, bestOff = null, anyInClone = null;
            float bestDistance = 60f, bestOffDistance = 60f;
            for (int index = 0; index < doors.Count; index++)
            {
                LoadScene loadScene = doors[index];
                if (loadScene == null || loadScene.gameObject == null || loadScene.m_SceneToLoad != wanted || string.IsNullOrEmpty(loadScene.m_GUID)) continue;

                // A cellar door sits inside the parent building's clone.
                if (ModServices.InteriorRegistry.IsUnderAnyMasterInterior(loadScene.transform))
                {
                    if (anyInClone == null) anyInClone = loadScene;
                    continue;
                }
                float distance = Vector3.Distance(loadScene.transform.position, instance.Config.FallbackPosition);
                if (loadScene.gameObject.activeInHierarchy) { if (distance < bestDistance) { bestDistance = distance; best = loadScene; } }
                else if (distance < bestOffDistance) { bestOffDistance = distance; bestOff = loadScene; }
            }
            if (best != null) return best;
            if (bestOff != null) return bestOff;
            return shared ? null : anyInClone;
        }

        // ─── The scene record ───
        private static string BuildVanillaSceneJson(string saveName, string instanceId, VanillaRoomFacts facts,
                                                    Dictionary<string, string> regionFires, out string summary)
        {
            int gearCount, containerCount, placeableCount, removedCount, stateCount, fireCount;

            var placeRecords = ReadPlaceableRecords(instanceId + "_placeables.json");
            var spawnRecords = ReadSpawnRecords(instanceId + "_spawn_placeables.json");

            string gear = BuildExportGear(instanceId + "_inactive_scene_gear.json", out gearCount);
            string containers = BuildExportContainers(instanceId + "_containers.json", facts, placeRecords, spawnRecords, out containerCount);
            string curing, photos;
            string placements = BuildExportPlacements(facts, placeRecords, spawnRecords, out placeableCount, out removedCount, out curing, out photos);
            string breakDowns, harvestables, openClosers, brokenDecor;
            stateCount = BuildExportStates(instanceId + "_interactive_v2.json", facts,
                                       out breakDowns, out harvestables, out openClosers, out brokenDecor);
            string fires = BuildExportFires(facts, regionFires, out fireCount);
            bool junkCleared = ReadJunkCleared(instanceId + "_junk.json");

            float hours = 0f;
            try { hours = GameManager.GetTimeOfDayComponent().GetHoursPlayedNotPaused(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] GameManager.GetTimeOfDayComponent failed", exception); }
            int version = 4;
            try { if (SaveGameSystem.m_SceneSaveGameFormatVersion > 0) version = SaveGameSystem.m_SceneSaveGameFormatVersion; } catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] SaveGameSystem.m_SceneSaveGameFormatVersion failed", exception); }

            var builder = new StringBuilder(4096);
            builder.Append("{\"m_Version\":").Append(version);
            AppendTextField(builder, "m_ContainerManagerSerialized", containers);
            AppendTextField(builder, "m_GearManagerSerialized", gear);
            AppendTextField(builder, "m_GearSpawnInOldSavesGUIDs", BuildSpawnedInOldSavesList(facts));
            AppendTextField(builder, "m_FireManagerSerialized", fires);
            AppendTextField(builder, "m_BreakDownObjectsSerialized", breakDowns);
            if (harvestables != null) AppendTextField(builder, "m_HarvestablesSerialized", harvestables);
            if (openClosers != null) AppendTextField(builder, "m_OpenClosersSerialized", openClosers);

            // Everything else as the game writes it for a room it has nothing to say about.
            AppendTextField(builder, "m_ArrowManagerSerialized", "{\"m_SerializedItems\":[]}");
            AppendTextField(builder, "m_FlareGunRoundManagerSerialized", "{\"m_SerializedItems\":[]}");
            AppendTextField(builder, "m_MusicTriggersSerialized", "{\"strings\":[]}");
            AppendTextField(builder, "m_LoadSceneTriggersSerialized", "{\"strings\":[]}");
            AppendTextField(builder, "m_RandomSpawnObjectManagerSerialized", "{\"m_SaveDataList\":[]}");
            AppendTextField(builder, "m_WaterSourceManagerSerialized", "{\"m_SerializedWaterSources\":[]}");
            AppendTextField(builder, "m_BodyHarvestManagerSerialized", "{\"m_SerializedBodyHarvests\":[]}");
            AppendTextField(builder, "m_DynamicDecalsManagerSerialized", "{\"m_SerializedDecalProjectors\":[]}");
            AppendTextField(builder, "m_FootstepsSerialized", "{\"m_Trails\":[]}");
            AppendTextField(builder, "m_SnowShelterManagerSerialized", "{\"m_SerializedSnowShelters\":[]}");
            AppendTextField(builder, "m_RockCacheSerialized", "{\"m_SerializedRockCacheList\":[]}");
            AppendTextField(builder, "m_BaseAiManagerSerialized", "{\"m_SerializedBaseAI\":[]}");
            AppendTextField(builder, "m_ActiveSwitchesSerialized", "[]");
            AppendTextField(builder, "m_TLDBehaviourTreeManagerSerialized", "{\"m_TLDBehaviourTreeOwnerProxyList\":[]}");
            AppendTextField(builder, "m_AuroraFieldsSerialized", "{\"m_SerializedFields\":[]}");
            AppendTextField(builder, "m_QuarteringSiteCarrionSerialized", "{\"m_ProxyDataList\":[]}");
            AppendTextField(builder, "m_MapDetailManagerSerialized", "{\"m_MapDetailUnlockedStates\":{},\"m_NewMapDetailStates\":{}}");
            AppendTextField(builder, "m_DialogueModeRigFPSerialized", "[]");
            AppendTextField(builder, "m_ScriptLightSerialized", "[]");
            AppendTextField(builder, "m_PersistentControllerStateSerialized", "[]");
            AppendTextField(builder, "m_PackManagerSerialized", "{\"m_SerializedDataProxyList\":[],\"m_RemoveOnLoadGuids\":[],\"m_SerializedTime\":" + FormatFloat(hours) + "}");
            AppendTextField(builder, "m_AuroraElectrolizerControllerSerialized", "[]");
            AppendTextField(builder, "m_PrefabSpawnSerialized", "");
            AppendTextField(builder, "m_SpawnWildlife_TriggerSerialized", "[]");
            AppendTextField(builder, "m_NPCSerialized", "[]");
            AppendTextField(builder, "m_BedSerialized", "{\"strings\":[]}");
            AppendTextField(builder, "m_SteamPipeValveSerialized", "{\"m_SerializedSteamPipeValves\":[],\"m_SerializedSteamPipeValveSockets\":[]}");
            AppendTextField(builder, "m_SteamPipeSerialized", "{\"m_SerializedSteamPipes\":[]}");
            AppendTextField(builder, "m_ElevatorSerialized", "{\"strings\":[]}");
            AppendTextField(builder, "m_SpawnGearVariantsSerialized", "[]");
            AppendTextField(builder, "m_CustomSpawnedItemManagerSerialized", "[]");
            AppendTextField(builder, "m_BeachcombingSpawnersSerialized", "[]");

            builder.Append(",\"m_BrokenDecorationSaveData\":").Append(brokenDecor);
            builder.Append(",\"m_PlacementListSerialized\":").Append(placements);
            builder.Append(",\"m_DecorationItemData\":{\"m_ParentData\":[],\"m_CraftedItemPlacementPendingData\":[]}");
            if (curing != null) builder.Append(",\"m_CuringStorageSerialized\":").Append(curing);
            if (photos != null) builder.Append(",\"m_FramedPhotoSerialized\":").Append(photos);
            builder.Append(",\"m_JunkManagedSerialized\":{\"m_ClearedJunk\":").Append(junkCleared ? "true" : "false").Append('}');
            builder.Append('}');

            summary = $"{gearCount} gear ({facts.SceneIds.Count} scene ids), {containerCount} containers, {placeableCount} placed/moved, " +
                      $"{removedCount} removed, {stateCount} states, {fireCount} fires";
            return builder.ToString();
        }

        // Gear and loot pickers marked "spawn in old saves" are only deleted / left alone on load when their
        // id is in m_GearSpawnInOldSavesGUIDs; without it the scene's own copy stays next to the saved one.
        private static string BuildSpawnedInOldSavesList(VanillaRoomFacts facts)
        {
            var items = new List<string>(facts.SceneIds.Count);
            foreach (var sceneId in facts.SceneIds) items.Add(JsonString(sceneId));
            return "[" + string.Join(",", items) + "]";
        }

        private static Dictionary<string, PlaceableEntry> ReadPlaceableRecords(string entryName)
        {
            var records = new Dictionary<string, PlaceableEntry>();
            if (!ModServices.Saves.Exists(entryName)) return records;
            foreach (var element in SaveText.SplitJsonArray(ModServices.Saves.Read(entryName)))
            {
                var placeableEntry = RoomPlaceableSave.ParseEntry(element);
                if (placeableEntry == null || string.IsNullOrEmpty(placeableEntry.guid) || placeableEntry.guid == StableGuids.StableGuidMarker) continue;
                records[placeableEntry.guid] = placeableEntry;
            }
            return records;
        }

        private static List<SpawnRecord> ReadSpawnRecords(string entryName)
        {
            var result = new List<SpawnRecord>();
            if (!ModServices.Saves.Exists(entryName)) return result;
            foreach (var element in SaveText.SplitJsonArray(ModServices.Saves.Read(entryName)))
            {
                var spawnRecord = new SpawnRecord { Guid = SaveText.ExtractString(element, "\"g\":\"", "\""), Data = RoomContainerSave.ExtractEscapedField(element, "d"), Element = element };
                if (string.IsNullOrEmpty(spawnRecord.Guid) || string.IsNullOrEmpty(spawnRecord.Data)) continue;
                spawnRecord.HasPosition = TryReadTopVector(spawnRecord.Data, "m_Position", out spawnRecord.Position);
                result.Add(spawnRecord);
            }
            return result;
        }

        private static bool ReadJunkCleared(string entryName)
        {
            try { return ModServices.Saves.Exists(entryName) && ModServices.Saves.Read(entryName).Replace(" ", "").Contains("\"cleared\":true"); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[UNINSTALL] ReadJunkCleared failed", exception); return false; }
        }

        // Gear: the payload's world position replaced by the clone-local one the file records.
        private static string BuildExportGear(string entryName, out int count)
        {
            var items = new List<string>();
            if (ModServices.Saves.Exists(entryName))
            {
                foreach (var gearSaveEntry in RoomGearSave.ParseGearFile(ModServices.Saves.Read(entryName)))
                {
                    if (gearSaveEntry == null || string.IsNullOrEmpty(gearSaveEntry.name) || string.IsNullOrEmpty(gearSaveEntry.serialized)) continue;
                    string serializedGear = SetTopVector(gearSaveEntry.serialized, "m_Position", FormatVector(gearSaveEntry.position));
                    serializedGear = SetTopVector(serializedGear, "m_Rotation", FormatQuaternion(gearSaveEntry.rotation));
                    items.Add($"{{\"m_PrefabName\":\"{SaveText.EscapeJson(SaveText.CleanGearPrefabName(gearSaveEntry.name))}\",\"m_SearializedGear\":\"{SaveText.EscapeJson(serializedGear)}\"}}");
                }
            }
            count = items.Count;
            return "{\"m_SerializedItems\":[" + string.Join(",", items) + "],\"m_SpawnedGearInOldSavesGUIDs\":[]}";
        }

        // Containers are matched by id on load: the scene's container where it now stands (after the
        // furniture it sits on was moved), else furniture the player placed at that spot.
        private static string BuildExportContainers(string entryName, VanillaRoomFacts facts, Dictionary<string, PlaceableEntry> placeRecords,
                                                    List<SpawnRecord> spawnRecords, out int count)
        {
            var where = new List<Vector3>(facts.Containers.Count);
            foreach (var containerFact in facts.Containers)
            {
                PlaceableEntry moved;
                if (containerFact.PlaceableGuid != null && placeRecords.TryGetValue(containerFact.PlaceableGuid, out moved))
                {
                    Vector3 scale = moved.scale == Vector3.zero ? Vector3.one : moved.scale;
                    where.Add(moved.position + moved.rotation * Vector3.Scale(scale, containerFact.RelativePosition));
                }
                else where.Add(containerFact.Position);
            }
            var claimed = new bool[facts.Containers.Count];
            float squaredRadius = RoomContainerSave.CONTAINER_RESTORE_RADIUS * RoomContainerSave.CONTAINER_RESTORE_RADIUS;

            var items = new List<string>();
            if (ModServices.Saves.Exists(entryName))
            {
                foreach (var rec in RoomContainerSave.ParseContainerFile(ModServices.Saves.Read(entryName)))
                {
                    if (!rec.hasPosition || string.IsNullOrEmpty(rec.data)) continue;

                    int best = -1;
                    float bestSquaredDistance = squaredRadius;
                    for (int innerIndex = 0; innerIndex < where.Count; innerIndex++)
                    {
                        if (claimed[innerIndex]) continue;
                        float squaredDistance = (where[innerIndex] - rec.position).sqrMagnitude;
                        if (squaredDistance <= bestSquaredDistance) { bestSquaredDistance = squaredDistance; best = innerIndex; }
                    }

                    string guid = null, name = rec.name;
                    if (best >= 0)
                    {
                        claimed[best] = true;
                        guid = facts.Containers[best].Guid;
                        if (string.IsNullOrEmpty(name)) name = facts.Containers[best].Name;
                    }
                    else
                    {
                        // A crafted container is re-created with its furniture's id.
                        foreach (var spawnRecord in spawnRecords)
                            if (spawnRecord.HasPosition && (spawnRecord.Position - rec.position).sqrMagnitude <= squaredRadius) { guid = spawnRecord.Guid; break; }
                    }

                    string data = SetTopVector(rec.data, "m_Position", FormatVector(rec.position));
                    Quaternion worldRotation;
                    if (TryReadTopQuaternion(data, "m_Rotation", out worldRotation)) data = SetTopVector(data, "m_Rotation", FormatQuaternion(facts.ToLocal(worldRotation)));

                    var builder = new StringBuilder();
                    builder.Append("{\"m_Position\":").Append(FormatVector(rec.position));
                    builder.Append(",\"m_PrefabName\":\"").Append(SaveText.EscapeJson(name ?? "")).Append('"');
                    builder.Append(",\"m_SearializedContainer\":\"").Append(SaveText.EscapeJson(data)).Append('"');
                    if (!string.IsNullOrEmpty(guid)) builder.Append(",\"m_Guid\":\"").Append(SaveText.EscapeJson(guid)).Append('"');
                    builder.Append('}');
                    items.Add(builder.ToString());
                }
            }
            count = items.Count;
            return "{\"m_SerializedContainers\":[" + string.Join(",", items) + "]}";
        }

        // Placeables: player-placed ones from the spawn file, the scene's own furniture from the position
        // file; scene furniture that is gone becomes a "Removed" record.
        private static string BuildExportPlacements(VanillaRoomFacts facts, Dictionary<string, PlaceableEntry> placeRecords, List<SpawnRecord> spawnRecords,
                                                    out int placed, out int removed, out string curing, out string photos)
        {
            placed = 0; removed = 0; curing = null; photos = null;
            var items = new List<string>();
            var done = new HashSet<string>();
            var curingStates = new List<string>();
            var photoStates = new List<string>();

            // 1. Player-placed furniture: the record is already a clone-local RoomPlaceableSave.
            foreach (var spawnRecord in spawnRecords)
            {
                if (!done.Add(spawnRecord.Guid)) continue;
                items.Add($"{{\"m_Guid\":\"{SaveText.EscapeJson(spawnRecord.Guid)}\",\"m_Serialized\":{spawnRecord.Data}}}");
                placed++;

                // Curing box / photo state, keyed by the id the game recreates the object with.
                string curingState = DecorationState.ReadEscapedField(spawnRecord.Element, "\"cs\":\"");
                if (!string.IsNullOrEmpty(curingState)) curingStates.Add(SetTopString(curingState, "m_GUID", spawnRecord.Guid));
                string photoState = DecorationState.ReadEscapedField(spawnRecord.Element, "\"fp\":\"");
                if (!string.IsNullOrEmpty(photoState)) photoStates.Add(SetTopString(photoState, "m_GUID", spawnRecord.Guid));
            }

            // 2. The scene's furniture with the transform the mod keeps for it; without a record it was taken.
            if (placeRecords.Count > 0)
            {
                foreach (var placeableFact in facts.Placeables.Values)
                {
                    if (!done.Add(placeableFact.Guid)) continue;
                    PlaceableEntry placeableEntry;
                    if (!placeRecords.TryGetValue(placeableFact.Guid, out placeableEntry) || !placeableEntry.active)
                    {
                        items.Add($"{{\"m_Guid\":\"{SaveText.EscapeJson(placeableFact.Guid)}\",\"m_State\":\"Removed\"}}");
                        removed++;
                        continue;
                    }
                    Vector3 scale = placeableEntry.scale == Vector3.zero ? Vector3.one : placeableEntry.scale;
                    items.Add($"{{\"m_Guid\":\"{SaveText.EscapeJson(placeableFact.Guid)}\",\"m_Serialized\":{{\"m_ActiveSelf\":true," +
                              $"\"m_Name\":{JsonString(placeableFact.Name)},\"m_Addressable\":{JsonString(placeableFact.Addressable)}," +
                              $"\"m_Position\":{FormatVector(placeableEntry.position)},\"m_Rotation\":{FormatQuaternion(placeableEntry.rotation)},\"m_Scale\":{FormatVector(scale)}}}}}");
                    placed++;
                }
            }

            if (curingStates.Count > 0) curing = "[" + string.Join(",", curingStates) + "]";
            if (photoStates.Count > 0) photos = "[" + string.Join(",", photoStates) + "]";
            return "[" + string.Join(",", items) + "]";
        }

        // Broken-down, harvested, opened objects and repaired cabinet doors, from the mod's file.
        // Smashables and locks have no list of their own in a scene save.
        private static int BuildExportStates(string entryName, VanillaRoomFacts facts,
                                             out string breakDowns, out string harvestables, out string openClosers, out string brokenDecor)
        {
            var breakDownEntries = new List<string>();
            var harvestableEntries = new List<string>();
            var openCloserEntries = new List<string>();
            var brokenDecorations = new List<string>();

            if (ModServices.Saves.Exists(entryName))
            {
                foreach (var pair in InteractiveState.ParseStateFile(ModServices.Saves.Read(entryName)))
                {
                    int bar = pair.Key.IndexOf('|');
                    string tag = bar > 0 ? pair.Key.Substring(0, bar) : pair.Key;
                    string data = pair.Value;
                    if (string.IsNullOrEmpty(data)) continue;

                    // The mod's records were taken from the parked clone, in world space.
                    Vector3 world;
                    if (TryReadTopVector(data, "m_Position", out world))
                        data = SetTopVector(data, "m_Position", FormatVector(facts.ToLocal(world)));

                    switch (tag)
                    {
                        case InteractiveState.TAG_BREAKDOWN: breakDownEntries.Add(JsonString(data)); break;
                        case InteractiveState.TAG_HARVESTABLE: harvestableEntries.Add(JsonString(data)); break;
                        case InteractiveState.TAG_OPENCLOSE: openCloserEntries.Add(JsonString(data)); break;
                        case InteractiveState.TAG_BROKENDECO:
                            {
                                string guid = InteractiveState.ExtractGuidFromSerialized(data);
                                if (string.IsNullOrEmpty(guid)) break;
                                string state = data.Contains("\"Repaired\"") ? "Repaired" : "Broken";
                                brokenDecorations.Add($"{{\"m_State\":\"{state}\",\"m_ItemId\":\"{SaveText.EscapeJson(guid)}\"}}");
                                break;
                            }
                    }
                }
            }

            breakDowns = "{\"strings\":[" + string.Join(",", breakDownEntries) + "]}";
            harvestables = harvestableEntries.Count > 0 ? "{\"strings\":[" + string.Join(",", harvestableEntries) + "]}" : null;
            openClosers = openCloserEntries.Count > 0 ? "{\"strings\":[" + string.Join(",", openCloserEntries) + "]}" : null;
            brokenDecor = "{\"m_DataList\":[" + string.Join(",", brokenDecorations) + "]}";
            return breakDownEntries.Count + harvestableEntries.Count + openCloserEntries.Count + brokenDecorations.Count;
        }

        internal static RegionSave RegionSaveOf(string saveName, string region, Dictionary<string, RegionSave> cache)
        {
            RegionSave result;
            if (cache.TryGetValue(region, out result)) return result;
            result = new RegionSave();
            cache[region] = result;
            try
            {
                string raw;
                if (!LegacyImport.TryLoadSlotString(saveName, region, false, out raw)) return result;
                result.Choices = VanillaIndex.ReadVariantChoices(LegacyTranscoder.ExtractNestedJsonField(raw, "m_RandomSpawnObjectManagerSerialized"));

                // {"strings":["{\"m_Position\":[..],\"m_GUID\":\"..\",..}", ..]}
                result.Doors = new List<KeyValuePair<Vector3, string>>();
                string triggers = LegacyTranscoder.ExtractNestedJsonField(raw, "m_LoadSceneTriggersSerialized");
                if (!string.IsNullOrEmpty(triggers))
                    foreach (var element in SaveText.SplitJsonArray(ExtractJsonArrayOf(triggers, "strings")))
                    {
                        string door = LegacyImport.UnwrapJsonStringElement(element);
                        Vector3 position;
                        string guid = SaveText.ExtractString(door ?? "", "\"m_GUID\":\"", "\"");
                        if (!string.IsNullOrEmpty(guid) && TryReadTopVector(door, "m_Position", out position))
                            result.Doors.Add(new KeyValuePair<Vector3, string>(position, guid));
                    }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[UNINSTALL] {region}: region record could not be read", exception);
            }
            return result;
        }

        // The [..] value of a top-level array field, brackets included.
        private static string ExtractJsonArrayOf(string json, string field)
        {
            int start = FindTopField(json, field);
            if (start < 0 || start >= json.Length || json[start] != '[') return "[]";
            int depth = 0;
            bool inString = false;
            for (int index = start; index < json.Length; index++)
            {
                char character = json[index];
                if (inString) { if (character == '\\') index++; else if (character == '"') inString = false; continue; }
                if (character == '"') inString = true;
                else if (character == '[') depth++;
                else if (character == ']' && --depth == 0) return json.Substring(start, index - start + 1);
            }
            return "[]";
        }

        // Fires of a clone are saved with the region (SI registers them with the game's FireManager).
        // Id -> the fire's own record, from the region's entry in the save.
        private static Dictionary<string, string> FireRecordsOf(string saveName, string region, Dictionary<string, Dictionary<string, string>> cache)
        {
            Dictionary<string, string> result;
            if (cache.TryGetValue(region, out result)) return result;
            result = new Dictionary<string, string>();
            cache[region] = result;
            try
            {
                string raw;
                if (!LegacyImport.TryLoadSlotString(saveName, region, false, out raw)) return result;
                string blob = LegacyTranscoder.ExtractNestedJsonField(raw, "m_FireManagerSerialized");
                if (string.IsNullOrEmpty(blob)) return result;
                var list = Utils.DeserializeObject<FireSaveList>(blob);
                if (list == null || list.m_SerializedFires == null) return result;
                foreach (var fsd in list.m_SerializedFires)
                    if (fsd != null && !string.IsNullOrEmpty(fsd.m_Guid) && !string.IsNullOrEmpty(fsd.m_SearializedFire))
                        result[fsd.m_Guid] = fsd.m_SearializedFire;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[UNINSTALL] {region}: fire records could not be read", exception);
            }
            return result;
        }

        private static string BuildExportFires(VanillaRoomFacts facts, Dictionary<string, string> regionFires, out int count)
        {
            var items = new List<string>();
            foreach (var fire in facts.Fires)
            {
                string serializedFire;
                if (!regionFires.TryGetValue(fire.Guid, out serializedFire)) continue;
                serializedFire = SetTopVector(serializedFire, "m_Position", FormatVector(fire.FirePosition));
                serializedFire = SetTopVector(serializedFire, "m_Rotation", FormatQuaternion(fire.FireRotation));
                items.Add("{\"m_Position\":" + FormatVector(fire.StovePosition) + ",\"m_InWoodStove\":true,\"m_SearializedFire\":" + JsonString(serializedFire) +
                          ",\"m_Guid\":" + JsonString(fire.Guid) + "}");
            }
            count = items.Count;
            return "{\"m_SerializedFires\":[" + string.Join(",", items) + "],\"m_DestroyedFires\":[]}";
        }

        // ─── JSON helpers ───
        private static void AppendTextField(StringBuilder builder, string field, string value)
        {
            builder.Append(",\"").Append(field).Append("\":").Append(JsonString(value));
        }

        private static string JsonString(string value)
        {
            return "\"" + SaveText.EscapeJson(value ?? "") + "\"";
        }

        private static string FormatFloat(float inputValue)
        {
            return inputValue.ToString("R", CultureInfo.InvariantCulture);
        }

        private static string FormatVector(Vector3 vector)
        {
            return "[" + FormatFloat(vector.x) + "," + FormatFloat(vector.y) + "," + FormatFloat(vector.z) + "]";
        }

        private static string FormatQuaternion(Quaternion rotation)
        {
            return "[" + FormatFloat(rotation.x) + "," + FormatFloat(rotation.y) + "," + FormatFloat(rotation.z) + "," + FormatFloat(rotation.w) + "]";
        }

        // Index of `"field":` at the object's own level. Nested payloads are escaped
        // strings, so their keys read \"field\" and never match.
        private static int FindTopField(string json, string field)
        {
            string marker = "\"" + field + "\":";
            int index = json.IndexOf(marker, System.StringComparison.Ordinal);
            while (index > 0 && json[index - 1] == '\\')
                index = json.IndexOf(marker, index + marker.Length, System.StringComparison.Ordinal);
            return index < 0 ? -1 : index + marker.Length;
        }

        // Replaces the [..] value of a top-level field; a missing field is left alone.
        private static string SetTopVector(string json, string field, string array)
        {
            if (string.IsNullOrEmpty(json)) return json;
            int start = FindTopField(json, field);
            if (start < 0 || start >= json.Length || json[start] != '[') return json;
            int end = json.IndexOf(']', start);
            if (end < 0) return json;
            return json.Substring(0, start) + array + json.Substring(end + 1);
        }

        private static float[] ReadTopNumbers(string json, string field)
        {
            int start = FindTopField(json, field);
            if (start < 0 || start >= json.Length || json[start] != '[') return null;
            int end = json.IndexOf(']', start);
            if (end < 0) return null;
            var parts = json.Substring(start + 1, end - start - 1).Split(',');
            var result = new float[parts.Length];
            for (int index = 0; index < parts.Length; index++)
                if (!float.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out result[index])) return null;
            return result;
        }

        private static bool TryReadTopVector(string json, string field, out Vector3 vector)
        {
            var numbers = ReadTopNumbers(json, field);
            vector = numbers != null && numbers.Length == 3 ? new Vector3(numbers[0], numbers[1], numbers[2]) : Vector3.zero;
            return numbers != null && numbers.Length == 3;
        }

        private static bool TryReadTopQuaternion(string json, string field, out Quaternion rotation)
        {
            var numbers = ReadTopNumbers(json, field);
            rotation = numbers != null && numbers.Length == 4 ? new Quaternion(numbers[0], numbers[1], numbers[2], numbers[3]) : Quaternion.identity;
            return numbers != null && numbers.Length == 4;
        }

        // Sets a top-level string field, adding it when missing.
        private static string SetTopString(string json, string field, string value)
        {
            int start = FindTopField(json, field);
            if (start >= 0 && start < json.Length && json[start] == '"')
            {
                int end = SaveText.FindClosingQuote(json, start + 1);
                if (end > 0) return json.Substring(0, start) + JsonString(value) + json.Substring(end + 1);
            }
            int brace = json.IndexOf('{');
            if (brace < 0) return json;
            string separator = json.Substring(brace + 1).TrimStart().StartsWith("}") ? "" : ",";
            return json.Substring(0, brace + 1) + "\"" + field + "\":" + JsonString(value) + separator + json.Substring(brace + 1);
        }
    }
}
