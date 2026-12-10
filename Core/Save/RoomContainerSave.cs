using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Saves and restores what the containers of a room hold.
    internal static class RoomContainerSave
    {
        // ─── Saving/loading the container data of a clone scene ───
        internal static string GetContainerEntryName(SeamlessInteriorInstance instance)
        {
            return SaveData.GetInstanceEntryName(instance, "_containers.json");
        }

        public static void SaveAllContainerData()
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                SaveContainerData(instance);
            }
        }

        private static void SaveContainerData(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null || !instance.RunCompleted) return;
            if (instance.ContainerSaveBlocked) return;
            if (!Hydration.CanPersistContent(instance)) return;

            string path = GetContainerEntryName(instance);
            if (path == null) return;

            Transform interiorTransform = instance.MasterInterior.transform;
            var containers = new List<Il2Cpp.Container>(instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Container>(true));
            foreach (var moved in instance.MovedContainers)
                if (moved != null && !containers.Contains(moved)) containers.Add(moved);
            var entries = new List<string>();

            // There can be several containers with the same name, so each gets an index.
            var nameCounter = new Dictionary<string, int>();

            foreach (var container in containers)
            {
                if (container == null) continue;

                string containerName = container.gameObject.name;

                // How many containers with this name have we seen?
                if (!nameCounter.ContainsKey(containerName)) nameCounter[containerName] = 0;
                int nameIndex = nameCounter[containerName]++;

                // The name+index key is kept for files written by older versions; the restore no longer matches on it, since enumeration order is not stable.
                string matchKey = $"{containerName}###{nameIndex}";

                string serialized = "";
                try
                {
                    serialized = container.Serialize();
                }
                catch (System.Exception exception)
                {
                    if (ModLogger.IsVerbose)
                        ModLogger.ErrorOnce($"[CONTAINER-SAVE] Serialize error: {matchKey}", exception);
                    continue;
                }

                if (string.IsNullOrEmpty(serialized)) continue;

                // Position in clone-local space - the identity the restore actually uses.
                Vector3 localPosition = interiorTransform.InverseTransformPoint(container.transform.position);

                // JSON-safe: escape the quotes and newlines inside the serialized data.
                string escapedData = serialized.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
                entries.Add($"{{\"key\":\"{SaveText.EscapeJson(matchKey)}\",\"n\":\"{SaveText.EscapeJson(SaveText.CleanGearName(containerName))}\"," +
                            $"\"px\":{localPosition.x:R},\"py\":{localPosition.y:R},\"pz\":{localPosition.z:R}," +
                            $"\"data\":\"{escapedData}\"}}");

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[CONTAINER-SAVE] Saved: {matchKey} dataLen={serialized.Length}");
            }

            entries.AddRange(instance.OrphanContainerEntries);
            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            ModServices.Saves.Write(path, json);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[CONTAINER-SAVE] {instance.Config.InteriorSceneBaseName}: {entries.Count} containers saved: {path}");
        }

        // Synchronous wrapper - see RestoreInactiveSceneGearItems for the rationale.
        private static void RestoreContainerData(SeamlessInteriorInstance instance)
        {
            var routine = RestoreContainerDataRoutine(instance, false);
            while (routine.MoveNext()) { }
        }

        // Tolerance for calling two container positions the same object; it only absorbs float round-tripping.
        internal const float CONTAINER_RESTORE_RADIUS = 0.25f;

        // Looser radius for the "same prefab, nearest one" fallback.
        private const float CONTAINER_RESTORE_NAME_RADIUS = 3.0f;

        internal static List<ContainerRecord> ParseContainerFile(string json)
        {
            var result = new List<ContainerRecord>();

            foreach (var element in SaveText.SplitJsonArray(json))
            {
                string data = ExtractEscapedField(element, "data");
                if (string.IsNullOrEmpty(data)) continue;

                var rec = new ContainerRecord();
                rec.data = data;
                rec.raw = element.Trim();
                rec.key = ExtractEscapedField(element, "key");
                rec.name = ExtractEscapedField(element, "n");

                // Files written before positions were recorded simply have no "px".
                rec.hasPosition = element.IndexOf("\"px\":", System.StringComparison.Ordinal) >= 0;
                if (rec.hasPosition)
                {
                    rec.position = new Vector3(
                        SaveText.ExtractFloat(element, "\"px\":"),
                        SaveText.ExtractFloat(element, "\"py\":"),
                        SaveText.ExtractFloat(element, "\"pz\":"));
                }

                result.Add(rec);
            }

            return result;
        }

        // Reads one escaped string field out of a JSON object, quote- and escape-aware.
        internal static string ExtractEscapedField(string element, string field)
        {
            string marker = "\"" + field + "\":\"";
            int index = element.IndexOf(marker, System.StringComparison.Ordinal);
            if (index < 0) return null;

            int start = index + marker.Length;
            int end = SaveText.FindClosingQuote(element, start);
            if (end < 0) return null;

            return SaveText.UnescapeJson(element.Substring(start, end - start));
        }

        public static IEnumerator RestoreContainerDataRoutine(SeamlessInteriorInstance instance, bool spread)
        {
            if (instance.MasterInterior == null) yield break;

            string path = GetContainerEntryName(instance);
            if (path == null || !ModServices.Saves.Exists(path))
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName} container save file not found, skipping.");
                yield break;
            }

            string containerText = ModServices.Saves.Read(path);
            var records = ParseContainerFile(containerText);
            instance.OrphanContainerEntries.Clear();
            if (records.Count == 0 && containerText.IndexOf("\"data\":\"", System.StringComparison.Ordinal) >= 0)
            {
                // Records are there but none parsed: keep the file instead of overwriting it.
                ModLogger.Warning($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName}: the container file could not be read, it is kept untouched.");
                SaveData.KeepUnreadableEntry(path);
                instance.ContainerSaveBlocked = true;
                yield break;
            }
            if (records.Count == 0)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName}: no container data in the file.");
                yield break;
            }

            DescribeContainers(instance, out Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Container> containers, out string[] keys, out string[] names, out Vector3[] positions, out bool[] claimed);

            MatchContainerRecords(records, containers, claimed, keys, positions, names, out int[] target, out int byPosition, out int byKey, out int byName, out int missed);

            int restoredCount = 0;
            double worstMilliseconds = 0; string worstKey = null; int worstItems = 0;

            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                int index = target[recordIndex];
                if (index < 0)
                {
                    missed++;
                    instance.OrphanContainerEntries.Add(records[recordIndex].raw);
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[CONTAINER-LOAD] NO MATCH: key='{records[recordIndex].key}' name='{records[recordIndex].name}' pos={records[recordIndex].position}");
                    continue;
                }

                try
                {
                    var loadedItems = new Il2CppSystem.Collections.Generic.List<Il2Cpp.GearItem>();
                    long startTimestamp = PerfProbe.Begin();
                    containers[index].Deserialize(records[recordIndex].data, loadedItems);
                    if (startTimestamp != 0)
                    {
                        double milliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        if (milliseconds > worstMilliseconds) { worstMilliseconds = milliseconds; worstKey = keys[index]; worstItems = loadedItems.Count; }
                    }
                    restoredCount++;

                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[CONTAINER-LOAD] RESTORED: {keys[index]} loadedItems={loadedItems.Count}");
                }
                catch (System.Exception exception)
                {
                        ModLogger.ErrorOnce($"[CONTAINER-LOAD] Deserialize error: {keys[index]}", exception);
                    instance.OrphanContainerEntries.Add(records[recordIndex].raw);
                }

                // Frame spreading (lazy hydration only): one container per frame, unconditionally, since deserializing one container cannot be split.
                if (spread)
                {
                    yield return null;
                    if (instance.MasterInterior == null) yield break;
                }
            }

            if (worstKey != null)
                ModLogger.Info($"[PERF-CONTAINER] {instance.Config.ResolvedInstanceId}: most expensive '{worstKey}' {worstItems} items, {worstMilliseconds:F1} ms");

            if (missed > 0 || ModLogger.IsVerbose)
            {
                ModLogger.Info($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName}: {restoredCount}/{records.Count} containers restored (position={byPosition}, old key={byKey}, name={byName}), {missed} did not match. The clone has {containers.Length} containers.");
            }
        }

        // The key, prefab name and room position of every container in the copy.
        private static void DescribeContainers(SeamlessInteriorInstance instance, out Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Container> containers, out string[] keys, out string[] names, out Vector3[] positions, out bool[] claimed)
        {
            // The clone's containers, described the same three ways the file describes them.
            Transform interiorTransform = instance.MasterInterior.transform;
            containers = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Container>(true);

            keys = new string[containers.Length];
            names = new string[containers.Length];
            positions = new Vector3[containers.Length];
            claimed = new bool[containers.Length];
            var nameCounter = new Dictionary<string, int>();

            for (int index = 0; index < containers.Length; index++)
            {
                var container = containers[index];
                if (container == null) continue;

                string containerName = container.gameObject.name;
                int nameIndex;
                if (!nameCounter.TryGetValue(containerName, out nameIndex)) nameIndex = 0;
                nameCounter[containerName] = nameIndex + 1;

                keys[index] = $"{containerName}###{nameIndex}";
                names[index] = SaveText.CleanGearName(containerName);
                positions[index] = interiorTransform.InverseTransformPoint(container.transform.position);
            }
        }

        // Assigns each saved record to a container: by position, then key, then name.
        private static void MatchContainerRecords(List<ContainerRecord> records, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Container> containers, bool[] claimed, string[] keys, Vector3[] positions, string[] names, out int[] target, out int byPosition, out int byKey, out int byName, out int missed)
        {
            // Assign every record to a container, strongest evidence first, so a weak
            // match can never steal a container a stronger one needs.
            target = new int[records.Count];
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++) target[recordIndex] = -1;

            byPosition = 0; byKey = 0; byName = 0; missed = 0;

            // 1) Exact position.
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                if (!records[recordIndex].hasPosition) continue;

                int best = -1;
                float bestSquaredDistance = CONTAINER_RESTORE_RADIUS * CONTAINER_RESTORE_RADIUS;
                for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                {
                    if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                    float squaredDistance = (positions[innerIndex] - records[recordIndex].position).sqrMagnitude;
                    if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; best = innerIndex; }
                }

                if (best >= 0) { target[recordIndex] = best; claimed[best] = true; byPosition++; }
            }

            // 2) The old name+index key, for files written before positions existed.
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                if (target[recordIndex] >= 0 || string.IsNullOrEmpty(records[recordIndex].key)) continue;

                for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                {
                    if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                    if (keys[innerIndex] != records[recordIndex].key) continue;
                    target[recordIndex] = innerIndex; claimed[innerIndex] = true; byKey++;
                    break;
                }
            }

            // 3) Same prefab, nearest one: better than losing the contents.
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                if (target[recordIndex] >= 0 || string.IsNullOrEmpty(records[recordIndex].name)) continue;

                int best = -1;
                float bestSquaredDistance = CONTAINER_RESTORE_NAME_RADIUS * CONTAINER_RESTORE_NAME_RADIUS;
                for (int innerIndex = 0; innerIndex < containers.Length; innerIndex++)
                {
                    if (claimed[innerIndex] || keys[innerIndex] == null) continue;
                    if (!string.Equals(names[innerIndex], records[recordIndex].name, System.StringComparison.Ordinal)) continue;

                    float squaredDistance = (positions[innerIndex] - records[recordIndex].position).sqrMagnitude;
                    if (squaredDistance < bestSquaredDistance) { bestSquaredDistance = squaredDistance; best = innerIndex; }
                }

                if (best >= 0) { target[recordIndex] = best; claimed[best] = true; byName++; }
            }
        }
    }
}
