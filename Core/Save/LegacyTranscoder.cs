using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Rewrites the game's own save of a room into the mod's entries.
    internal static class LegacyTranscoder
    {
        // Random spawn candidates: a RandomSpawnObject is a filter, so the vanilla save's recorded choice is replayed before Run() destroys the filter components; without a usable record nothing is touched.
        public static int ApplyLegacyRandomSpawns(SeamlessInteriorInstance instance)
        {
            if (!LegacyImport.IsLegacyImportPending(instance)) return 0;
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
                chosenNames.Add(SaveText.CleanGearName(saveData.m_ObjectName));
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
                    string name = SaveText.CleanGearName(gameObject.name);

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

            int closingQuote = SaveText.FindClosingQuote(blob, openingQuote + 1);
            if (closingQuote < 0) return null;

            return SaveText.UnescapeJson(blob.Substring(openingQuote + 1, closingQuote - openingQuote - 1));
        }

        // 1. Gear: the vanilla list's position and rotation are already in clone-local space, and the serialized payload is kept verbatim in "s".
        internal static int TranscodeGear(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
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
                    $"{{\"name\":\"{SaveText.EscapeJson(prefabName)}\",\"guid\":\"{SaveText.EscapeJson(guid ?? "")}\"," +
                    $"\"px\":{position.x:R},\"py\":{position.y:R},\"pz\":{position.z:R}," +
                    $"\"rx\":{rotation.x:R},\"ry\":{rotation.y:R},\"rz\":{rotation.z:R},\"rw\":{rotation.w:R}," +
                    $"\"sx\":0,\"sy\":0,\"sz\":0,\"a\":true," +
                    $"\"s\":\"{SaveText.EscapeJson(serialized)}\"}}");
            }

            string path = RoomGearSave.GetInactiveSceneGearEntryName(instance);
            if (path == null) return 0;

            // The file is written even when empty, since an empty gear file tells the restore to clear the template loot out of a building the player stripped bare.
            ModServices.Saves.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
            return entries.Count;
        }

        // 2. Containers: vanilla entries are matched to the clone's containers by guid or local position and rewritten under the mod's "<name>###<index>" key.
        internal static int TranscodeContainers(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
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
                entries.Add($"{{\"key\":\"{SaveText.EscapeJson(keys[target])}\",\"n\":\"{SaveText.EscapeJson(names[target] ?? "")}\"," +
                            $"\"px\":{localPosition.x:R},\"py\":{localPosition.y:R},\"pz\":{localPosition.z:R}," +
                            $"\"data\":\"{SaveText.EscapeJson(savedContainer.m_SearializedContainer)}\"}}");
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

            string path = RoomContainerSave.GetContainerEntryName(instance);
            if (path == null) return 0;

            ModServices.Saves.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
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
                string guid = (guidComponent != null) ? ModServices.ModGuidRegistry.ModGuid(guidComponent) : null;
                // CloneContainerGuidFixPatch appends "_CLONE" so the clone's containers
                // do not mirror the originals; strip it back off for matching.
                if (!string.IsNullOrEmpty(guid) && guid.EndsWith("_CLONE"))
                    guid = guid.Substring(0, guid.Length - "_CLONE".Length);
                guids[index] = guid;
            }

            // Clean object names, for the prefab-name fallback below.
            names = new string[containers.Length];
            for (int index = 0; index < containers.Length; index++)
                names[index] = (containers[index] != null) ? SaveText.CleanGearName(containers[index].gameObject.name) : null;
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
                string wanted = SaveText.CleanGearName(savedContainer.m_PrefabName);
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
        internal static int TranscodeInteractiveStates(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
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

            ModServices.Saves.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");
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
                entries.Add($"{{\"k\":\"{SaveText.EscapeJson(key)}\",\"d\":\"{SaveText.EscapeJson(data)}\"}}");
                count++;
            }
            return count;
        }

        private static int CollectLegacyStates(string blob, string typeTag, SeamlessInteriorInstance instance,
                                               List<string> entries, HashSet<string> usedKeys)
        {
            if (string.IsNullOrEmpty(blob)) return 0;

            var elements = SaveText.SplitJsonArray(blob);
            int count = 0;

            foreach (var rawElement in elements)
            {
                string element = LegacyImport.UnwrapJsonStringElement(rawElement);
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

                entries.Add($"{{\"k\":\"{SaveText.EscapeJson(key)}\",\"d\":\"{SaveText.EscapeJson(element)}\"}}");
                count++;
            }

            return count;
        }

        // 6. Fires: the old scene's FireManager records are put on the clone's fires by guid, with the fires registered first so the region's next save writes them.
        internal static void TranscodeFires(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            if (string.IsNullOrEmpty(saveFormat.m_FireManagerSerialized) || instance.MasterInterior == null) return;

            var registered = VanillaView.RealFires();
            foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
                if (fire != null && (registered == null || !registered.Contains(fire))) Il2Cpp.FireManager.AddFire(fire);

            int lit = RoomFireSave.RestoreCloneFireStates(saveFormat.m_FireManagerSerialized, instance);
            if (lit > 0)
                ModLogger.Info($"[LEGACY] {instance.Config.ResolvedInstanceId}: {lit} fires still burning in the old save were carried over.");
        }

        // ─── 4. Junk ───────────────────────────────────────────────────────────
        internal static void TranscodeJunk(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            bool cleared = false;
            try { cleared = saveFormat.m_JunkManagedSerialized.m_ClearedJunk; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] Reading the cleared junk flag failed", exception); }

            string path = Junk.GetJunkStateEntryName(instance);
            if (path == null) return;

            ModServices.Saves.Write(path, $"{{\"cleared\":{(cleared ? "true" : "false")}}}");
        }

        // 5. Placed furniture and decorations: (a) scene furniture the player moved is corrected in place, (b) furniture the player put down is re-created through the mod's own spawn file.
        internal static IEnumerator ApplyLegacyPlaceablesRoutine(SeamlessInteriorInstance instance,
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
            foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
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
                Il2CppTLD.Placement.PlaceableInfoSaveData placeableInfo = null;
                try { placeableInfo = list[index]; }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[LEGACY] Reading a placed object's save record failed", exception); }

                // Only the guid is required: a "removed" record is a tombstone that carries nothing else.
                if (placeableInfo == null || string.IsNullOrEmpty(placeableInfo.m_Guid)) continue;

                try
                {
                    var state = placeableInfo.m_State;

                    Il2CppTLD.Placement.Placeable target;
                    bool inClone = existing.TryGetValue(placeableInfo.m_Guid, out target) && target != null;

                    // Census only - no behaviour depends on these.
                    switch (state)
                    {
                        case Il2CppTLD.Placement.PlacementState.Active: activeStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.Removed: removedStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.OnPlayer: onPlayerStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.Inactive: inactiveStateCount++; break;
                        case Il2CppTLD.Placement.PlacementState.Unregistered: unregisteredStateCount++; break;
                    }
                    if (placeableInfo.m_Serialized != null) withPayload++;
                    if (inClone) guidHits++;

                    // Never touch something the player is holding or carrying.
                    if (inClone && InteriorQueries.IsPlayerOrInventory(target.transform)) continue;

                    if (!TryApplyLegacyPlaceable(state, inClone, target, instance, placeableInfo, ref removedCount, ref missingRemovals, interiorTransform, ref movedCount, ref applied, spawnEntries, ref spawnCount)) continue;
                }
                catch (System.Exception exception)
                {
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[LEGACY-PLACEABLE] '{placeableInfo.m_Guid}' could not be applied: {exception.Message}");
                }

                if (ModServices.FrameBudget.Exceeded())
                {
                    yield return null;
                    if (instance.MasterInterior == null) break;
                }
            }

            // Written even when empty: an empty file means "the player placed nothing
            // here", and SaveData.RestoreSpawnedPlaceables must not resurrect a stale list.
            string spawnPath = RoomPlaceableSave.GetSpawnedPlaceableEntryName(instance);
            if (spawnPath != null)
                ModServices.Saves.Write(spawnPath, "[\n" + string.Join(",\n", spawnEntries) + "\n]");

            ModLogger.Info($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: {movedCount} moved, {spawnCount} placed by the player, {removedCount} removed (disabled in the clone), {missingRemovals} removed but not present in the clone (total records {list.Count}).");

            // Record dump: tells whether the records were there but matched nothing in the clone, or the save carried no transforms at all.
            ModLogger.Info($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: record dump - Active={activeStateCount} Removed={removedStateCount} OnPlayer={onPlayerStateCount} Inactive={inactiveStateCount} Unregistered={unregisteredStateCount} | records carrying a position={withPayload}, guid found in the clone={guidHits}.");

            // A save with records but no transforms means the game's PlaceableManager.Add was refused while the player was inside the original interior.
            if (withPayload == 0 && list.Count > 0)
                ModLogger.Warning($"[LEGACY-PLACEABLE] {instance.Config.ResolvedInstanceId}: the placement list in the old save holds {list.Count} records but none of them carries a position (all 'removed'). The placements in the original scene were never written to the game's save - furniture positions cannot be imported.");

            if (onDone != null) onDone(applied);
        }

        // Removes, moves or records one piece of furniture from the vanilla placement list.
        private static bool TryApplyLegacyPlaceable(Il2CppTLD.Placement.PlacementState state, bool inClone, Il2CppTLD.Placement.Placeable target, SeamlessInteriorInstance instance, Il2CppTLD.Placement.PlaceableInfoSaveData placeableInfo, ref int removedCount, ref int missingRemovals, Transform interiorTransform, ref int movedCount, ref int applied, List<string> spawnEntries, ref int spawnCount)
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
                    instance.LegacyRemovedGuids.Add(placeableInfo.m_Guid);
                    removedCount++;

                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[LEGACY-PLACEABLE] REMOVED: '{target.gameObject.name}' guid={placeableInfo.m_Guid}");
                }
                else
                {
                    missingRemovals++;
                }
                return false;
            }

            var data = placeableInfo.m_Serialized;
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
                    spawnEntries.Add($"{{\"g\":\"{SaveText.EscapeJson(placeableInfo.m_Guid)}\",\"d\":\"{SaveText.EscapeJson(serialized)}\"}}");

                    // Mark it as the player's own from the moment it is imported, so later passes never mistake it for scene furniture.
                    instance.SpawnedPlaceableGuids.Add(placeableInfo.m_Guid);

                    spawnCount++;
                    applied++;
                }
            }
            return true;
        }
    }
}
