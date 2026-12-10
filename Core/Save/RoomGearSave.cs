using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Saves and restores the loose items of a room.
    internal static class RoomGearSave
    {
        // Marks the clone's containers as invalidated so the game's placement system does
        // not serialize them; their contents are handled by _containers.json instead.
        internal static void DisableInteriorContainerSerialization(GameObject interiorRoot)
        {
            if (interiorRoot == null) return;
            var containers = interiorRoot.GetComponentsInChildren<Il2Cpp.Container>(true);
            foreach (var container in containers)
            {
                if (container != null)
                {
                    var placeable = container.GetComponent<Il2CppTLD.Placement.Placeable>();
                    if (placeable != null) placeable.m_Invalidated = true;
                }
            }
        }

        // ─── Loose GearItems inside clone scenes, saved to JSON ───
        internal static string GetInactiveSceneGearEntryName(SeamlessInteriorInstance instance)
        {
            return SaveData.GetInstanceEntryName(instance, "_inactive_scene_gear.json");
        }

        // Loose items outside the clone that a room file just recorded; the game's own save must not write them again.
        internal static readonly List<Il2Cpp.GearItem> s_GearAdoptedByRoomFile = new List<Il2Cpp.GearItem>();

        public static void SaveAllInactiveSceneGearItems()
        {
            s_GearAdoptedByRoomFile.Clear();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                SaveInactiveSceneGearItems(instance);
            }
        }

        internal static bool IsInsideContainer(Transform transform, Transform stopAt)
        {
            if (transform == null) return false;

            Transform otherTransform = transform.parent;
            while (otherTransform != null && otherTransform != stopAt)
            {
                if (otherTransform.GetComponent<Il2Cpp.Container>() != null) return true;
                otherTransform = otherTransform.parent;
            }
            return false;
        }

        internal static bool IsHierarchyActiveUpTo(Transform transform, Transform stopAt)
        {
            Transform current = transform;
            while (current != null)
            {
                if (current == stopAt) break;
                if (!current.gameObject.activeSelf) return false;
                current = current.parent;
            }
            return true;
        }

        private static bool ShouldPersistGear(Il2Cpp.GearItem gear, Transform interiorTransform)
        {
            if (gear == null || gear.gameObject == null) return false;

            // Filter off: the old behaviour, everything is saved (for troubleshooting).
            if (!SeamlessInteriorsMod.IsGearSaveFilterEnabled) return true;

            if (!gear.gameObject.activeSelf) return false;
            if (IsInsideContainer(gear.transform, interiorTransform)) return false;
            return IsHierarchyActiveUpTo(gear.transform, interiorTransform);
        }

        private static string BuildGearPositionKey(Il2Cpp.GearItem gear, Transform interiorTransform)
        {
            Vector3 relativePosition = interiorTransform.InverseTransformPoint(gear.transform.position);
            return $"{gear.gameObject.name}_{relativePosition.x:F2}_{relativePosition.y:F2}_{relativePosition.z:F2}";
        }

        private static string BuildGearEntryJson(Il2Cpp.GearItem gear, Transform interiorTransform)
        {
            string gearName = gear.gameObject.name;
            var guidComponent = gear.GetComponent<Il2Cpp.ObjectGuid>();
            string guid = ModServices.ModGuidRegistry.ModGuid(guidComponent);
            bool active = gear.gameObject.activeSelf;

            Vector3 relativePosition = interiorTransform.InverseTransformPoint(gear.transform.position);
            Quaternion relativeRotation = Quaternion.Inverse(interiorTransform.rotation) * gear.transform.rotation;
            Vector3 localScale = gear.transform.localScale;

            string serialized = null;
            try
            {
                serialized = gear.SerializeToString();
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.ErrorOnce($"[GEAR-SAVE] SerializeToString error: {gearName}", exception);
            }

            string entry = $"{{\"name\":\"{gearName}\",\"guid\":\"{guid}\",\"px\":{relativePosition.x:R},\"py\":{relativePosition.y:R},\"pz\":{relativePosition.z:R},\"rx\":{relativeRotation.x:R},\"ry\":{relativeRotation.y:R},\"rz\":{relativeRotation.z:R},\"rw\":{relativeRotation.w:R},\"sx\":{localScale.x:R},\"sy\":{localScale.y:R},\"sz\":{localScale.z:R},\"a\":{(active ? "true" : "false")}";

            if (!string.IsNullOrEmpty(serialized))
                entry += $",\"s\":\"{SaveText.EscapeJson(serialized)}\"";

            return entry + "}";
        }

        private static void SaveInactiveSceneGearItems(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null || !instance.RunCompleted) return;
            if (!Hydration.CanPersistContent(instance)) return;
            if (instance.GearSaveBlocked) return;

            string path = GetInactiveSceneGearEntryName(instance);
            if (path == null) return;

            Transform interiorTransform = instance.MasterInterior.transform;

            // includeInactive=true so every GearItem is visible even while the clone scene
            // is switched off. (ShouldPersistGear decides which ones are SAVED.)
            var allGear = ModServices.InteriorScan.Gear(instance.MasterInterior);
            var entries = new List<string>();
            var savedPositions = new HashSet<string>(); // de-duplication
            int skippedCount = 0;

            foreach (var gear in allGear)
            {
                if (gear == null) continue;

                // Container contents / items the player took / eliminated loot candidates are
                // not saved - otherwise another copy is added to the scene on every load.
                if (!ShouldPersistGear(gear, interiorTransform))
                {
                    skippedCount++;
                    continue;
                }

                savedPositions.Add(BuildGearPositionKey(gear, interiorTransform));
                entries.Add(BuildGearEntryJson(gear, interiorTransform));
            }

            AppendStrayGear(instance, ref skippedCount, interiorTransform, entries, savedPositions, out int extraCount);

            entries.AddRange(instance.OrphanGearEntries);
            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            ModServices.Saves.Write(path, json);

            // Reported at normal level: these items were lying outside the clone and were just written into this building's file.
            if (extraCount > 0)
                ModLogger.Info($"[GEAR-SAVE] {instance.Config.ResolvedInstanceId}: {extraCount} items from outside the clone were adopted.");

            // Saved = items standing in the world. Skipped = container contents, items the
            // player took and eliminated loot candidates (see ShouldPersistGear).
            if (ModLogger.IsVerbose)
            {
                ModLogger.Info($"[GEAR-TEST] {instance.Config.InteriorSceneBaseName}: {entries.Count} items saved ({extraCount} extra), {skippedCount} skipped (in a container/taken/filtered out): {path}");

                foreach (var gear in allGear)
                {
                    if (gear == null || gear.gameObject == null) continue;

                    if (ShouldPersistGear(gear, interiorTransform))
                    {
                        ModLogger.Info($"[GEAR-TEST]   -> {gear.gameObject.name} pos={gear.transform.position}");
                    }
                    else
                    {
                        string parentName = gear.transform.parent != null ? gear.transform.parent.name : "ROOT";
                        bool inContainer = IsInsideContainer(gear.transform, interiorTransform);
                        ModLogger.Info($"[GEAR-SKIP]   XX {gear.gameObject.name} parent={parentName} inContainer={inContainer} active={gear.gameObject.activeSelf}");
                    }
                }
            }
        }

        // Adds the loose gear inside the building that is not a child of the room.
        private static void AppendStrayGear(SeamlessInteriorInstance instance, ref int skippedCount, Transform interiorTransform, List<string> entries, HashSet<string> savedPositions, out int extraCount)
        {
            // Gear inside the bounds but not a child (dropped items, items on a stove): the scene scan is shared, a coarse bounds pre-filter drops almost every object, and the clone is toggled only for a borderline candidate.
            extraCount = 0;
            Transform masterTransform = instance.MasterInterior.transform;

            Bounds filter;
            bool hasFilter = InteriorQueries.TryGetWorldFilterBounds(instance, out filter);
            List<Il2Cpp.GearItem> pending = null;

            var allSceneGear = ModServices.SceneScan.GearAll();
            foreach (var gear in allSceneGear)
            {
                if (gear == null || gear.gameObject == null) continue;

                Vector3 position = gear.transform.position;
                StrayVerdict verdict = InteriorQueries.ClassifyStray(instance, hasFilter, filter, position, gear.transform);
                if (verdict == StrayVerdict.Outside) continue;

                if (gear.transform.IsChildOf(masterTransform)) continue; // already saved above
                if (InteriorQueries.IsPlayerOrInventory(gear.transform)) continue; // in the player's hands
                if (Spawning.IsOnExteriorShell(gear.transform)) continue; // outdoor scenery

                // Only items truly standing in the world (see ShouldPersistGear), counted only for this building.
                if (SeamlessInteriorsMod.IsGearSaveFilterEnabled && !gear.gameObject.activeInHierarchy)
                {
                    if (verdict == StrayVerdict.Inside) skippedCount++;
                    continue;
                }

                if (verdict == StrayVerdict.NeedsRaycast)
                {
                    if (pending == null) pending = new List<Il2Cpp.GearItem>();
                    pending.Add(gear);
                    continue;
                }

                if (AppendGearEntry(gear, interiorTransform, entries, savedPositions)) extraCount++;
            }

            if (pending != null && pending.Count > 0)
            {
                // The ray test requires the clone scene to be OPEN.
                bool wasGearActive = instance.MasterInterior.activeSelf;
                if (!wasGearActive) instance.MasterInterior.SetActive(true);

                foreach (var gear in pending)
                {
                    if (gear == null || gear.gameObject == null) continue;
                    if (!instance.IsPositionInsideRaycastOnly(gear.transform.position, SeamlessInteriorInstance.ITEM_RAY_ORIGIN_LIFT)) continue;

                    if (AppendGearEntry(gear, interiorTransform, entries, savedPositions)) extraCount++;
                }

                if (!wasGearActive) instance.MasterInterior.SetActive(false);
            }
        }

        private static bool AppendGearEntry(Il2Cpp.GearItem gear, Transform interiorTransform,
                                            List<string> entries, HashSet<string> savedPositions)
        {
            string positionKey = BuildGearPositionKey(gear, interiorTransform);
            if (!savedPositions.Add(positionKey)) return false; // de-duplication

            entries.Add(BuildGearEntryJson(gear, interiorTransform));
            s_GearAdoptedByRoomFile.Add(gear);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[GEAR-SAVE] EXTRA object: {gear.gameObject.name} parent={gear.transform.parent?.name ?? "ROOT"} posKey={positionKey}");

            return true;
        }

        // Marks the start of a record in the gear save file; it cannot occur inside an escaped data body.
        private const string GEAR_ENTRY_MARKER = "{\"name\":\"";

        internal static List<GearSaveEntry> ParseGearFile(string json)
        {
            var result = new List<GearSaveEntry>();
            int index = 0;

            while (index < json.Length)
            {
                int start = json.IndexOf(GEAR_ENTRY_MARKER, index);
                if (start < 0) break;

                int nextStart = json.IndexOf(GEAR_ENTRY_MARKER, start + 1);
                int stateIndex = json.IndexOf(",\"s\":\"", start);

                // If sIdx lies inside the NEXT record, this record has no "s" field.
                bool hasSerialized = stateIndex >= 0 && (nextStart < 0 || stateIndex < nextStart);

                string head;
                string serialized = null;

                if (hasSerialized)
                {
                    int stateStart = stateIndex + 6; // length of ,"s":"
                    int stateEnd = SaveText.FindClosingQuote(json, stateStart);
                    if (stateEnd < 0) break;

                    head = json.Substring(start + 1, stateIndex - start - 1);
                    serialized = SaveText.UnescapeJson(json.Substring(stateStart, stateEnd - stateStart));
                    index = stateEnd + 1;
                }
                else
                {
                    int end = json.IndexOf('}', start);
                    if (end < 0) break;

                    head = json.Substring(start + 1, end - start - 1);
                    index = end + 1;
                }

                var entry = ParseGearEntry(head);
                if (entry != null && !string.IsNullOrEmpty(entry.name))
                {
                    entry.serialized = serialized;
                    result.Add(entry);
                }
            }

            return result;
        }

        private static GearSaveEntry ParseGearEntry(string block)
        {
            try
            {
                var gearSaveEntry = new GearSaveEntry();
                gearSaveEntry.name = SaveText.ExtractString(block, "\"name\":\"", "\"");
                gearSaveEntry.guid = SaveText.ExtractString(block, "\"guid\":\"", "\"");
                gearSaveEntry.position = new Vector3(
                    SaveText.ExtractFloat(block, "\"px\":"),
                    SaveText.ExtractFloat(block, "\"py\":"),
                    SaveText.ExtractFloat(block, "\"pz\":"));
                gearSaveEntry.rotation = new Quaternion(
                    SaveText.ExtractFloat(block, "\"rx\":"),
                    SaveText.ExtractFloat(block, "\"ry\":"),
                    SaveText.ExtractFloat(block, "\"rz\":"),
                    SaveText.ExtractFloat(block, "\"rw\":"));
                gearSaveEntry.scale = new Vector3(
                    SaveText.ExtractFloat(block, "\"sx\":"),
                    SaveText.ExtractFloat(block, "\"sy\":"),
                    SaveText.ExtractFloat(block, "\"sz\":"));
                string activeText = SaveText.ExtractString(block, "\"a\":", "}");
                if (activeText == null) activeText = SaveText.ExtractString(block, "\"a\":", ",");
                // Without an "a" field (the old format) treat the item as active.
                gearSaveEntry.active = (activeText == null) || activeText.Trim().StartsWith("true");
                return gearSaveEntry;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] ParseGearEntry failed", exception); return null; }
        }

        // Prefab names Addressables could not resolve are remembered, so each dead name is paid for once per session.
        private static readonly HashSet<string> s_MissingGearPrefabs = new HashSet<string>();

        // Prefab names already requested this session, so a second building holding the
        // same items does not queue them again.
        private static readonly HashSet<string> s_WarmedGearPrefabs = new HashSet<string>();

        // Asks Addressables for every distinct prefab the restore will need, all at once and without blocking, then waits for them together.
        private static IEnumerator WarmGearPrefabs(List<GearSaveEntry> savedEntries)
        {
            var wanted = new List<string>();
            var seen = new HashSet<string>();

            foreach (var entry in savedEntries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.name)) continue;

                string clean = SaveText.CleanGearPrefabName(entry.name);
                if (string.IsNullOrEmpty(clean)) continue;
                if (s_MissingGearPrefabs.Contains(clean)) continue;
                if (s_WarmedGearPrefabs.Contains(clean)) continue;
                if (!seen.Add(clean)) continue;

                wanted.Add(clean);
            }

            if (wanted.Count == 0) yield break;

            var handles = new List<UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<GameObject>>(wanted.Count);
            foreach (var name in wanted)
            {
                try
                {
                    handles.Add(UnityEngine.AddressableAssets.Addressables.LoadAssetAsync<GameObject>(name));
                    s_WarmedGearPrefabs.Add(name);
                }
                catch
                {
                    s_MissingGearPrefabs.Add(name);
                }
            }

            // Give the loads frames to finish. They run in parallel, so this is bounded
            // by the slowest one rather than by their sum.
            float deadline = Time.realtimeSinceStartup + GEAR_WARMUP_TIMEOUT;
            while (Time.realtimeSinceStartup < deadline)
            {
                bool allDone = true;
                for (int innerIndex = 0; innerIndex < handles.Count; innerIndex++)
                {
                    if (!handles[innerIndex].IsDone) { allDone = false; break; }
                }
                if (allDone) break;
                yield return null;
            }

            int loaded = 0, failed = 0;
            for (int index = 0; index < handles.Count; index++)
            {
                if (!handles[index].IsDone) continue;
                if (handles[index].Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded) loaded++;
                else failed++;
            }

            ModLogger.Info($"[GEAR-WARMUP] {wanted.Count} distinct prefabs requested: {loaded} loaded, {failed} failed, {handles.Count - loaded - failed} still pending ({(Time.realtimeSinceStartup - (deadline - GEAR_WARMUP_TIMEOUT)) * 1000f:F0} ms).");
        }

        // Upper bound on the warm-up wait. Anything still loading after this is simply
        // paid for item by item, exactly as before.
        private const float GEAR_WARMUP_TIMEOUT = 20f;

        // Synchronous wrapper: draining the enumerator ignores its yields, so the restore finishes inside one frame.
        private static void RestoreInactiveSceneGearItems(SeamlessInteriorInstance instance)
        {
            var routine = RestoreInactiveSceneGearItemsRoutine(instance, false);
            while (routine.MoveNext()) { }
        }

        public static IEnumerator RestoreInactiveSceneGearItemsRoutine(SeamlessInteriorInstance instance, bool spread)
        {
            if (instance.MasterInterior == null) yield break;

            string path = GetInactiveSceneGearEntryName(instance);
            if (path == null || !ModServices.Saves.Exists(path))
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName} gear save file not found, skipping.");
                yield break;
            }

            string fileText = ModServices.Saves.Read(path);
            var savedEntries = ParseGearFile(fileText);

            if (savedEntries.Count == 0)
            {
                // An empty file is meaningful (the player stripped the building bare), so the template loot is cleared; a file that has records but parsed to none is corrupt and keeps the old bail-out.
                if (fileText.IndexOf(GEAR_ENTRY_MARKER, System.StringComparison.Ordinal) >= 0)
                {
                    ModLogger.Warning($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: the gear file could not be read (a save appears to exist but could not be parsed), the items are being left alone.");
                    SaveData.KeepUnreadableEntry(path);
                    instance.GearSaveBlocked = true;
                    yield break;
                }

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName} has no saved gear, the template loot will be cleared.");
            }

            Transform interiorTransform = instance.MasterInterior.transform;

            // Every record starts as an orphan; it is taken off the list once it stands in the clone.
            instance.OrphanGearEntries.Clear();
            foreach (var gearSaveEntry in savedEntries)
                if (gearSaveEntry != null && (gearSaveEntry.active || !SeamlessInteriorsMod.IsGearSaveFilterEnabled)) instance.OrphanGearEntries.Add(GearRecordJson(gearSaveEntry));

            // Backwards compatibility: old files also hold disabled records (container contents, taken items, eliminated loot), which are now skipped.
            int ghostCount = SeamlessInteriorsMod.IsGearSaveFilterEnabled
                ? savedEntries.RemoveAll(gearSaveEntry => gearSaveEntry != null && !gearSaveEntry.active)
                : 0;
            if (ghostCount > 0)
                ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: {ghostCount} disabled (ghost) records skipped - container contents/taken items/filtered-out loot.");

            DestroyTemplateGear(instance, interiorTransform);

            // Warm the asset cache first: asking for the distinct prefab names asynchronously turns almost all cold synchronous loads into warm ones; the handles are not released.
            if (spread)
            {
                IEnumerator warm = WarmGearPrefabs(savedEntries);
                while (warm.MoveNext()) yield return warm.Current;
                if (instance.MasterInterior == null) yield break;
            }

            int restoredCount = 0;
            int failedCount = 0;
            int statefulCount = 0;
            string firstFailure = null;
            var unspawned = new List<string>();

            foreach (var entry in savedEntries)
            {
                // Frame spreading (lazy hydration only): budgeted rather than a fixed count, since spawn cost per item varies by two orders of magnitude (see FrameBudget).
                if (spread && ModServices.FrameBudget.Exceeded())
                {
                    yield return null;

                    // The clone can be torn down mid-restore (region change, save load).
                    if (instance.MasterInterior == null) yield break;
                }

                GameObject spawnedGameObject = null;
                bool stateful = false;
                try { spawnedGameObject = SpawnGearRecord(instance, entry, interiorTransform, ref stateful); }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[GEAR-RESTORE] '{entry.name}' could not be created", exception);
                    if (firstFailure == null) firstFailure = $"'{entry.name}': {exception.GetType().Name}: {exception.Message}";
                }

                if (spawnedGameObject == null)
                {
                    // Kept in the save as-is; the next load tries again.
                    failedCount++;
                    unspawned.Add(GearRecordJson(entry));
                    continue;
                }

                restoredCount++;
                if (stateful) statefulCount++;
            }

            instance.OrphanGearEntries.Clear();
            instance.OrphanGearEntries.AddRange(unspawned);

            ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: {restoredCount} gear items restored ({statefulCount} with state data), {failedCount} could not be created and were kept in the save (total records: {savedEntries.Count}){(firstFailure != null ? $"; first failure {firstFailure}" : "")}");
        }

        // Removes the gear the scene copy came with, before the saved gear is spawned.
        private static void DestroyTemplateGear(SeamlessInteriorInstance instance, Transform interiorTransform)
        {
            // NOTE: the cleanup below MUST run even when savedEntries ends up empty -
            // otherwise the raw loot from the scene template stays in place.

            // Delete every existing GearItem in the clone before restoring (DestroyImmediate, since Destroy is deferred); container contents are left to RestoreContainerData.
            var existingGear = ModServices.InteriorScan.Gear(instance.MasterInterior);
            int deletedCount = 0;
            foreach (var gear in existingGear)
            {
                if (gear == null || gear.gameObject == null) continue;
                if (SeamlessInteriorsMod.IsGearSaveFilterEnabled && IsInsideContainer(gear.transform, interiorTransform)) continue;

                UnityEngine.Object.DestroyImmediate(gear.gameObject);
                deletedCount++;
            }

            // Loose gear in the room is never destroyed here; exact copies of recorded items are removed by identity after the restore (PurgeLeakedCloneGearDuplicates).

            // DestroyImmediate changed the hierarchy INSTANTLY: the shared scan cache now
            // holds dead references and has to be refreshed.
            ModServices.SceneScan.InvalidateVolatile();

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: {deletedCount} existing gear items deleted (duplicate prevention).");
        }

        private const string INSTANTIATE_AND_DESERIALIZE_METHOD_NAME = "InstantiateAndDeserializeGearItem";

        private const int INSTANTIATE_AND_DESERIALIZE_PARAMETER_COUNT = 5;

        private const int INSTANTIATE_AND_DESERIALIZE_LAST_PARAMETER = 4;

        private static readonly object s_BoxedFalse = false;

        private static readonly object[] s_InstantiateAndDeserializeArguments = new object[INSTANTIATE_AND_DESERIALIZE_PARAMETER_COUNT];

        private static System.Reflection.MethodInfo s_InstantiateAndDeserializeMethod;

        private static bool s_InstantiateAndDeserializeSearched;

        private static object s_InstantiateAndDeserializeLastArgument;

        // The game's spawn-and-deserialize call, found at run time: its last parameter is a bool before 2.61 and a callback from 2.61.
        private static GearItem InstantiateAndDeserializeGear(string prefabName, string serialized, Transform parent)
        {
            if (!s_InstantiateAndDeserializeSearched)
            {
                s_InstantiateAndDeserializeSearched = true;
                s_InstantiateAndDeserializeMethod = FindInstantiateAndDeserializeMethod();
                // Before 2.61 "not inside a container"; from 2.61 no callback.
                if (s_InstantiateAndDeserializeMethod != null && s_InstantiateAndDeserializeMethod.GetParameters()[INSTANTIATE_AND_DESERIALIZE_LAST_PARAMETER].ParameterType == typeof(bool))
                    s_InstantiateAndDeserializeLastArgument = s_BoxedFalse;
                if (s_InstantiateAndDeserializeMethod == null)
                    ModLogger.Error($"[GEAR-RESTORE] GearItem.{INSTANTIATE_AND_DESERIALIZE_METHOD_NAME} was not found in this game version; saved items are created without their state.");
            }
            if (s_InstantiateAndDeserializeMethod == null) return null;

            object[] arguments = s_InstantiateAndDeserializeArguments;
            arguments[0] = prefabName;
            arguments[1] = serialized;
            arguments[2] = parent;
            arguments[3] = s_BoxedFalse;   // applyPositioningFix: the position is set by the caller
            arguments[INSTANTIATE_AND_DESERIALIZE_LAST_PARAMETER] = s_InstantiateAndDeserializeLastArgument;
            try { return (GearItem)s_InstantiateAndDeserializeMethod.Invoke(null, arguments); }
            catch (System.Reflection.TargetInvocationException exception) when (exception.InnerException != null) { throw exception.InnerException; }
            finally { System.Array.Clear(arguments, 0, arguments.Length); }
        }

        private static System.Reflection.MethodInfo FindInstantiateAndDeserializeMethod()
        {
            foreach (var method in typeof(GearItem).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            {
                if (method.Name != INSTANTIATE_AND_DESERIALIZE_METHOD_NAME) continue;
                var parameters = method.GetParameters();
                if (parameters.Length == INSTANTIATE_AND_DESERIALIZE_PARAMETER_COUNT && parameters[0].ParameterType == typeof(string)
                    && parameters[1].ParameterType == typeof(string) && parameters[2].ParameterType == typeof(Transform) && parameters[3].ParameterType == typeof(bool))
                    return method;
            }
            return null;
        }

        // One saved loose item back into the clone; null when it could not be created.
        private static GameObject SpawnGearRecord(SeamlessInteriorInstance instance, GearSaveEntry entry, Transform interiorTransform, ref bool stateful)
        {
            // Strip "(Clone)" and trailing numbers to get the Addressables key, shared with the warm-up so both ask for the same key.
            string cleanName = SaveText.CleanGearPrefabName(entry.name);

            GameObject spawned = null;

            // 1) Preferred: the game's own spawn-and-deserialize path, which restores the item's internal state (condition, decay, liquids, cooking pot data).
            if (!string.IsNullOrEmpty(entry.serialized))
            {
                try
                {
                    var gearItem = InstantiateAndDeserializeGear(cleanName, entry.serialized, instance.MasterInterior.transform);

                    if (gearItem != null) spawned = gearItem.gameObject;
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[GEAR-RESTORE] Stateful spawn failed ({cleanName}) - falling back to a plain spawn.", exception);
                    spawned = null;
                }

                if (spawned != null) stateful = true;
            }

            // 2) Fallback: prefab and transform only, used when the record has no "s" field or the deserializing spawn failed.
            if (spawned == null)
            {
                GameObject prefab = null;

                // A name Addressables has already failed on is not retried, since each miss costs a full synchronous wait.
                if (!s_MissingGearPrefabs.Contains(cleanName))
                {
                    try
                    {
                        var handle = UnityEngine.AddressableAssets.Addressables.LoadAssetAsync<GameObject>(cleanName);
                        handle.WaitForCompletion();
                        if (handle.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded && handle.Result != null)
                            prefab = handle.Result;
                    }
                    catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] Loading a gear prefab failed", exception); }

                    if (prefab == null) s_MissingGearPrefabs.Add(cleanName);
                }

                if (prefab == null)
                {
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[GEAR-RESTORE] PREFAB NOT FOUND: {cleanName} (original: {entry.name})");
                    return null;
                }

                spawned = UnityEngine.Object.Instantiate(prefab);

                // The record says this item is standing here, so the prefab's spawn chance must not decide once the building opens (see PreRollGearSpawnChance).
                var spawnedGear = spawned.GetComponent<Il2Cpp.GearItem>();
                if (spawnedGear != null) spawnedGear.m_RolledSpawnChance = true;
            }

            // The stored position is clone-local, so convert it to world space.
            Vector3 worldPosition = interiorTransform.TransformPoint(entry.position);
            Quaternion worldRotation = interiorTransform.rotation * entry.rotation;

            // Saved after it fell through the room (see GearLeak.FreezeGearPhysics): put back at the door.
            Bounds room;
            Vector3 entryPoint;
            bool relocated = false;
            if (InteriorQueries.TryGetWorldFilterBounds(instance, out room) && worldPosition.y < room.min.y - 10f && TryGetRoomEntryPoint(instance, out entryPoint))
            {
                ModLogger.Info($"[GEAR-RESTORE] {instance.Config.ResolvedInstanceId}: '{entry.name}' was saved after falling under the room (y {worldPosition.y:F0}); put back by the door.");
                worldPosition = entryPoint;
                relocated = true;
            }

            if (spawned.transform.parent != instance.MasterInterior.transform)
                spawned.transform.SetParent(instance.MasterInterior.transform, true);

            spawned.transform.position = worldPosition;
            spawned.transform.rotation = worldRotation;

            // A zero scale means the record has none: keep what the game's deserialize produced, since overwriting it would balloon items parented to scaled anchors.
            if (entry.scale.sqrMagnitude > 1e-8f)
                spawned.transform.localScale = entry.scale;

            spawned.SetActive(entry.active);
            GearLeak.FreezeGearPhysics(spawned.GetComponent<Il2Cpp.GearItem>());
            // The entry point stands at head height: lowered onto the floor now, or once its colliders are on.
            if (relocated && !TrySettleOnRoomFloor(instance, spawned)) instance.GearToSettle.Add(spawned);

            RestoreGearModGuid(entry, spawned);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[GEAR-RESTORE] SPAWNED: {entry.name} worldPos={worldPosition} stateful={(!string.IsNullOrEmpty(entry.serialized))}");
            return spawned;
        }

        // Gives the spawned gear the guid it was saved with.
        private static void RestoreGearModGuid(GearSaveEntry entry, GameObject spawned)
        {
            // The GUID has to be restored too, otherwise the item is seen as a new
            // object on the next save.
            if (!string.IsNullOrEmpty(entry.guid))
            {
                var guidComponent = spawned.GetComponent<Il2Cpp.ObjectGuid>();
                if (guidComponent == null) guidComponent = spawned.AddComponent<Il2Cpp.ObjectGuid>();
                ModServices.ModGuidRegistry.SetModGuid(guidComponent, entry.guid);
            }
        }

        // Onto the highest surface of the room under the item; false while the room has no live collider there.
        private static bool TrySettleOnRoomFloor(SeamlessInteriorInstance instance, GameObject gameObject)
        {
            if (gameObject == null || instance.MasterInterior == null || !instance.MasterInterior.activeInHierarchy) return false;

            Transform masterTransform = instance.MasterInterior.transform;
            Vector3 position = gameObject.transform.position;
            int count = ModServices.RayScan.Cast(position + Vector3.up * 0.5f, Vector3.down, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float floorY = float.MinValue;
            for (int index = 0; index < count; index++)
            {
                RaycastHit hit = ModServices.RayScan.Get(index);
                Collider collider = hit.collider;
                if (collider == null || !collider.transform.IsChildOf(masterTransform) || collider.transform.IsChildOf(gameObject.transform)) continue;
                if (hit.point.y > floorY) floorY = hit.point.y;
            }
            if (floorY == float.MinValue) return false;

            gameObject.transform.position = new Vector3(position.x, floorY, position.z);
            return true;
        }

        internal static void SettlePendingGear(SeamlessInteriorInstance instance)
        {
            for (int index = instance.GearToSettle.Count - 1; index >= 0; index--)
            {
                GameObject gameObject = instance.GearToSettle[index];
                if (gameObject != null && !TrySettleOnRoomFloor(instance, gameObject)) continue;
                instance.GearToSettle.RemoveAt(index);
                if (gameObject != null)
                    ModLogger.Info($"[GEAR-RESTORE] {instance.Config.ResolvedInstanceId}: '{gameObject.name}' lowered onto the room's floor.");
            }
        }

        // Where the player comes in: the first door's entry point, else the config's, else the game's own.
        private static bool TryGetRoomEntryPoint(SeamlessInteriorInstance instance, out Vector3 point)
        {
            point = Vector3.zero;
            var doors = instance.Config.DoorSpawnPoints;
            if (doors != null && doors.Count > 0 && doors[0] != null) point = ParkedRoomYaw.ParkedInteriorPoint(instance, doors[0].EntryPosition);
            else if (instance.Config.EntrySpawnPosition != Vector3.zero) point = ParkedRoomYaw.ParkedInteriorPoint(instance, instance.Config.EntrySpawnPosition);
            else if (instance.MasterInterior != null)
            {
                foreach (Transform transform in instance.MasterInterior.GetComponentsInChildren<Transform>(true))
                    if (transform != null && transform.name.EndsWith("EnterPoint", System.StringComparison.Ordinal)) { point = transform.position; break; }
            }
            return point != Vector3.zero;
        }

        // A parsed record back in the file's own format (same fields as BuildGearEntryJson).
        private static string GearRecordJson(GearSaveEntry gearSaveEntry)
        {
            string entry = $"{{\"name\":\"{gearSaveEntry.name}\",\"guid\":\"{gearSaveEntry.guid}\",\"px\":{gearSaveEntry.position.x:R},\"py\":{gearSaveEntry.position.y:R},\"pz\":{gearSaveEntry.position.z:R},\"rx\":{gearSaveEntry.rotation.x:R},\"ry\":{gearSaveEntry.rotation.y:R},\"rz\":{gearSaveEntry.rotation.z:R},\"rw\":{gearSaveEntry.rotation.w:R},\"sx\":{gearSaveEntry.scale.x:R},\"sy\":{gearSaveEntry.scale.y:R},\"sz\":{gearSaveEntry.scale.z:R},\"a\":{(gearSaveEntry.active ? "true" : "false")}";
            if (!string.IsNullOrEmpty(gearSaveEntry.serialized))
                entry += $",\"s\":\"{SaveText.EscapeJson(gearSaveEntry.serialized)}\"";
            return entry + "}";
        }
    }
}
