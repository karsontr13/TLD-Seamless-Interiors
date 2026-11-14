using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─────────────────────────────────────────────────────────────────
        // CLONE SCENE INTERACTION STATE (BreakDown / Harvestable / Smashable / OpenClose / Lock)
        //
        // PROBLEM: all of these components are written into the game's GLOBAL save data
        // and matched back on load via FindByPosition / FindByGuid. Neither works for a
        // clone scene:
        //   - Position: the clone was moved by AlignWithExteriorShell, so it is not at
        //     the original scene coordinates.
        //   - Guid: guids are regenerated for the clone.
        // Result: a broken chair/crate, a harvested plant or an opened door all revert
        // after a save/load.
        //
        // FIX: same pattern as the container data - a separate JSON per instance,
        // written through the game's own Serialize()/Deserialize() methods.
        // ─────────────────────────────────────────────────────────────────

        private static string GetInteractiveStateEntryName(SeamlessInteriorInstance instance)
        {
            // v2 = guid based key scheme. v1 files used order-dependent "#N" suffixes
            // and could apply a state to the wrong object; the file name was changed so
            // they are never read (old files are silently ignored).
            return GetInstanceEntryName(instance, "_interactive_v2.json");
        }

        private static string BuildStateKey(string typeTag, Transform interiorTransform, Component component, string serialized)
        {
            string guid = ExtractGuidFromSerialized(serialized);
            if (!string.IsNullOrEmpty(guid))
                return $"{typeTag}|g:{guid}";

            Vector3 localPosition = interiorTransform.InverseTransformPoint(component.transform.position);
            return $"{typeTag}|p:{component.gameObject.name}|{localPosition.x:F2},{localPosition.y:F2},{localPosition.z:F2}";
        }

        private static string ExtractGuidFromSerialized(string serialized)
        {
            if (string.IsNullOrEmpty(serialized)) return null;

            const string marker = "\"m_Guid\"";
            int index = serialized.IndexOf(marker);
            if (index < 0) return null;

            index = serialized.IndexOf(':', index + marker.Length);
            if (index < 0) return null;

            int openingQuote = serialized.IndexOf('"', index);
            if (openingQuote < 0) return null;
            int closingQuote = serialized.IndexOf('"', openingQuote + 1);
            if (closingQuote < 0) return null;

            string guid = serialized.Substring(openingQuote + 1, closingQuote - openingQuote - 1);
            return string.IsNullOrEmpty(guid) ? null : guid;
        }

        // Collects one component type and appends it to the entries list.
        private static int CollectStates<T>(SeamlessInteriorInstance instance, string typeTag,
                                            List<string> entries, HashSet<string> usedKeys)
            where T : Component
        {
            Transform interiorTransform = instance.MasterInterior.transform;
            var components = instance.MasterInterior.GetComponentsInChildren<T>(true);
            int count = 0;

            foreach (var component in components)
            {
                if (component == null || component.gameObject == null) continue;

                string serialized;
                try
                {
                    // In Il2Cpp, Serialize() is not on a shared interface but declared
                    // separately on each type, hence the per-type wrapper below rather
                    // than a dynamic call.
                    serialized = SerializeComponent(component, typeTag);
                }
                catch (System.Exception exception)
                {
                    if (s_DebugBounds)
                        ModLogger.Warning($"[STATE-SAVE] Serialize error: {typeTag} '{component.gameObject.name}' - {exception.Message}");
                    continue;
                }

                if (string.IsNullOrEmpty(serialized)) continue;

                string uniqueKey = BuildStateKey(typeTag, interiorTransform, component, serialized);

                // On a clash (same name + position on the guid-less fallback path) SKIP
                // the entry. The old "#N" suffix depended on ordering and could apply a
                // state to the wrong object. Not writing an ambiguous entry is better
                // than writing a wrong one.
                if (!usedKeys.Add(uniqueKey))
                {
                    if (s_DebugBounds)
                        ModLogger.Warning($"[STATE-SAVE] SKIPPED (ambiguous identity): {uniqueKey}");
                    continue;
                }

                string escapedKey = EscapeJson(uniqueKey);
                string escapedData = EscapeJson(serialized);
                entries.Add($"{{\"k\":\"{escapedKey}\",\"d\":\"{escapedData}\"}}");
                count++;
            }

            return count;
        }

        // Type tags. CollectStates/ApplyStates already know which type they scan;
        // passing the tag down lets the cast happen exactly ONCE.
        private const string TAG_BREAKDOWN = "BD";
        private const string TAG_HARVESTABLE = "HV";
        private const string TAG_SMASHABLE = "SM";
        private const string TAG_OPENCLOSE = "OC";
        private const string TAG_LOCK = "LK";
        private const string TAG_BROKENDECO = "BR";
        // Toilet tanks: the game's WaterSourceManager matches them before the clone exists, so they refilled.
        private const string TAG_WATERSOURCE = "WS";

        // A repairable decoration (kitchen cabinet doors) has no Serialize of its own: the game keeps
        // its state in a scene-wide list by guid, which a clone never gets. Written in the same shape.
        private static string SerializeBrokenDecoration(Il2Cpp.BrokenDecorationInteraction brokenDecorationInteraction)
        {
            string id = null;
            var objectGuid = brokenDecorationInteraction.GetComponent<Il2Cpp.ObjectGuid>();
            if (objectGuid != null) id = !string.IsNullOrEmpty(ModGuid(objectGuid)) ? ModGuid(objectGuid) : objectGuid.PDID;
            return string.IsNullOrEmpty(id)
                ? $"{{\"m_State\":\"{brokenDecorationInteraction.m_State}\"}}"
                : $"{{\"m_Guid\":\"{id}\",\"m_State\":\"{brokenDecorationInteraction.m_State}\"}}";
        }

        private static void DeserializeBrokenDecoration(Il2Cpp.BrokenDecorationInteraction brokenDecorationInteraction, string data)
        {
            var state = data.Contains("\"Repaired\"")
                ? Il2Cpp.BrokenDecorationState.Repaired
                : Il2Cpp.BrokenDecorationState.Broken;
            if (brokenDecorationInteraction.m_State != state) brokenDecorationInteraction.UpdateState(state);
        }

        private static string SerializeComponent(Component component, string typeTag)
        {
            switch (typeTag)
            {
                case TAG_BREAKDOWN:
                    {
                        var breakDown = component.TryCast<Il2Cpp.BreakDown>();
                        return (breakDown != null) ? breakDown.Serialize() : null;
                    }
                case TAG_HARVESTABLE:
                    {
                        var harvestable = component.TryCast<Il2Cpp.Harvestable>();
                        return (harvestable != null) ? harvestable.Serialize() : null;
                    }
                case TAG_SMASHABLE:
                    {
                        var smashableItem = component.TryCast<Il2Cpp.SmashableItem>();
                        return (smashableItem != null) ? smashableItem.Serialize() : null;
                    }
                case TAG_OPENCLOSE:
                    {
                        var openClose = component.TryCast<Il2Cpp.OpenClose>();
                        return (openClose != null) ? openClose.Serialize() : null;
                    }
                case TAG_LOCK:
                    {
                        var lockComponent = component.TryCast<Il2Cpp.Lock>();
                        return (lockComponent != null) ? lockComponent.Serialize() : null;
                    }
                case TAG_BROKENDECO:
                    {
                        var brokenDecorationInteraction = component.TryCast<Il2Cpp.BrokenDecorationInteraction>();
                        return (brokenDecorationInteraction != null) ? SerializeBrokenDecoration(brokenDecorationInteraction) : null;
                    }
                case TAG_WATERSOURCE:
                    {
                        var waterSource = component.TryCast<Il2Cpp.WaterSource>();
                        return (waterSource != null) ? waterSource.Serialize() : null;
                    }
            }
            return null;
        }

        // Mirror of SerializeComponent, used on the restore path.
        private static void DeserializeComponent(Component component, string typeTag, string data)
        {
            switch (typeTag)
            {
                case TAG_BREAKDOWN:
                    {
                        var breakDown = component.TryCast<Il2Cpp.BreakDown>();
                        if (breakDown == null) return;
                        breakDown.Deserialize(data);
                        // The game's post-load re-break sticks nearby objects to the ground by their pivot
                        // (a shelf around a broken drawer sank 1.2 m); SI restores those positions itself.
                        breakDown.m_PostLoadBreakdown = false;
                        return;
                    }
                case TAG_HARVESTABLE:
                    {
                        var harvestable = component.TryCast<Il2Cpp.Harvestable>();
                        if (harvestable != null) harvestable.Deserialize(data);
                        return;
                    }
                case TAG_SMASHABLE:
                    {
                        var smashableItem = component.TryCast<Il2Cpp.SmashableItem>();
                        if (smashableItem != null) smashableItem.Deserialize(data);
                        return;
                    }
                case TAG_OPENCLOSE:
                    {
                        var openClose = component.TryCast<Il2Cpp.OpenClose>();
                        if (openClose != null) openClose.Deserialize(data);
                        return;
                    }
                case TAG_LOCK:
                    {
                        var lockComponent = component.TryCast<Il2Cpp.Lock>();
                        if (lockComponent != null) lockComponent.Deserialize(data);
                        return;
                    }
                case TAG_BROKENDECO:
                    {
                        var brokenDecorationInteraction = component.TryCast<Il2Cpp.BrokenDecorationInteraction>();
                        if (brokenDecorationInteraction != null) DeserializeBrokenDecoration(brokenDecorationInteraction, data);
                        return;
                    }
                case TAG_WATERSOURCE:
                    {
                        var waterSource = component.TryCast<Il2Cpp.WaterSource>();
                        if (waterSource != null) waterSource.Deserialize(data);
                        return;
                    }
            }
        }

        // The serialized payloads are stored as JSON strings, so they have to be escaped.
        private static string EscapeJson(string text)
        {
            return text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
        }

        private static string UnescapeJson(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            var builder = new System.Text.StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (character != '\\' || index + 1 >= text.Length)
                {
                    builder.Append(character);
                    continue;
                }

                char next = text[++index];
                switch (next)
                {
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    // EscapeJson produces no other escapes; anything unexpected is kept
                    // verbatim so no data is lost.
                    default: builder.Append('\\').Append(next); break;
                }
            }
            return builder.ToString();
        }

        public static void SaveAllInteractiveStates()
        {
            foreach (var instance in ActiveInteriors.Values)
                SaveInteractiveState(instance);
        }

        public static void SaveInteractiveState(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null || !instance.RunCompleted) return;
            if (!CanPersistContent(instance)) return;

            string path = GetInteractiveStateEntryName(instance);
            if (path == null) return;

            var entries = new List<string>();
            // Shared across all five passes so a key can never be claimed twice.
            var usedKeys = new HashSet<string>();

            int breakDownCount = CollectStates<Il2Cpp.BreakDown>(instance, TAG_BREAKDOWN, entries, usedKeys);
            int harvestableCount = CollectStates<Il2Cpp.Harvestable>(instance, TAG_HARVESTABLE, entries, usedKeys);
            int smashableCount = CollectStates<Il2Cpp.SmashableItem>(instance, TAG_SMASHABLE, entries, usedKeys);
            int openCloserCount = CollectStates<Il2Cpp.OpenClose>(instance, TAG_OPENCLOSE, entries, usedKeys);
            int lockCount = CollectStates<Il2Cpp.Lock>(instance, TAG_LOCK, entries, usedKeys);
            CollectStates<Il2Cpp.BrokenDecorationInteraction>(instance, TAG_BROKENDECO, entries, usedKeys);
            CollectStates<Il2Cpp.WaterSource>(instance, TAG_WATERSOURCE, entries, usedKeys);

            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            SaveStore.Write(path, json);

            if (s_DebugBounds)
                ModLogger.Info($"[STATE-SAVE] {instance.Config.ResolvedInstanceId}: BreakDown={breakDownCount} Harvestable={harvestableCount} Smashable={smashableCount} OpenClose={openCloserCount} Lock={lockCount} ({entries.Count} total)");
        }

        public static void RestoreInteractiveState(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            string path = GetInteractiveStateEntryName(instance);
            if (path == null || !SaveStore.Exists(path))
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[STATE-LOAD] {instance.Config.ResolvedInstanceId} has no state file, skipping.");
                return;
            }

            var keyToData = ParseStateFile(SaveStore.Read(path));
            if (keyToData.Count == 0)
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[STATE-LOAD] {instance.Config.ResolvedInstanceId}: no state data in the file.");
                return;
            }

            int restored = 0, missed = 0;
            var usedKeys = new HashSet<string>();

            restored += ApplyStates<Il2Cpp.BreakDown>(instance, TAG_BREAKDOWN, keyToData, usedKeys, ref missed);
            restored += ApplyStates<Il2Cpp.Harvestable>(instance, TAG_HARVESTABLE, keyToData, usedKeys, ref missed);
            restored += ApplyStates<Il2Cpp.SmashableItem>(instance, TAG_SMASHABLE, keyToData, usedKeys, ref missed);
            restored += ApplyStates<Il2Cpp.OpenClose>(instance, TAG_OPENCLOSE, keyToData, usedKeys, ref missed);
            restored += ApplyStates<Il2Cpp.Lock>(instance, TAG_LOCK, keyToData, usedKeys, ref missed);
            restored += ApplyStates<Il2Cpp.BrokenDecorationInteraction>(instance, TAG_BROKENDECO, keyToData, usedKeys, ref missed);
            restored += ApplyStates<Il2Cpp.WaterSource>(instance, TAG_WATERSOURCE, keyToData, usedKeys, ref missed);

            ModLogger.Info($"[STATE-LOAD] {instance.Config.ResolvedInstanceId}: {restored}/{keyToData.Count} states restored ({missed} did not match).");
        }

        private static int ApplyStates<T>(SeamlessInteriorInstance instance, string typeTag,
                                          Dictionary<string, string> keyToData, HashSet<string> usedKeys,
                                          ref int missed)
            where T : Component
        {
            Transform interiorTransform = instance.MasterInterior.transform;
            var components = instance.MasterInterior.GetComponentsInChildren<T>(true);
            int restored = 0;

            foreach (var component in components)
            {
                if (component == null || component.gameObject == null) continue;

                // Building the key requires serializing the current state (the guid is
                // read from it). The value is used for identity only.
                string currentSerialized;
                try { currentSerialized = SerializeComponent(component, typeTag); }
                catch { continue; }

                string uniqueKey = BuildStateKey(typeTag, interiorTransform, component, currentSerialized);

                // The same key twice means the identity is ambiguous: leave it alone.
                if (!usedKeys.Add(uniqueKey))
                {
                    if (s_DebugBounds)
                        ModLogger.Warning($"[STATE-LOAD] SKIPPED (ambiguous identity): {uniqueKey}");
                    continue;
                }

                if (!keyToData.TryGetValue(uniqueKey, out string data))
                {
                    missed++;
                    if (s_DebugBounds)
                        ModLogger.Info($"[STATE-LOAD] NO MATCH: {uniqueKey}");
                    continue;
                }

                try
                {
                    DeserializeComponent(component, typeTag, data);
                    restored++;
                }
                catch (System.Exception exception)
                {
                    if (s_DebugBounds)
                        ModLogger.Warning($"[STATE-LOAD] Deserialize error: {uniqueKey} - {exception.Message}");
                }
            }

            return restored;
        }

        // Minimal reader for the {"k":...,"d":...} entry list. A real JSON parser is not
        // worth pulling in for a file this mod writes itself.
        private static Dictionary<string, string> ParseStateFile(string json)
        {
            var result = new Dictionary<string, string>();
            int index = 0;

            while (index < json.Length)
            {
                int keyIndex = json.IndexOf("\"k\":\"", index);
                if (keyIndex < 0) break;
                int keyStart = keyIndex + 5;
                int keyEnd = FindClosingQuote(json, keyStart);
                if (keyEnd < 0) break;
                string key = UnescapeJson(json.Substring(keyStart, keyEnd - keyStart));

                int dataIndex = json.IndexOf("\"d\":\"", keyEnd);
                if (dataIndex < 0) break;
                int dataStart = dataIndex + 5;
                int dataEnd = FindClosingQuote(json, dataStart);
                if (dataEnd < 0) break;
                string data = UnescapeJson(json.Substring(dataStart, dataEnd - dataStart));

                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(data))
                    result[key] = data;

                index = dataEnd + 1;
            }

            return result;
        }

        // Finds the closing quote, skipping escaped quotes (an odd number of preceding
        // backslashes means the quote itself is escaped).
        private static int FindClosingQuote(string text, int start)
        {
            int index = start;
            while (index < text.Length)
            {
                index = text.IndexOf('"', index);
                if (index < 0) return -1;

                int backslashes = 0;
                int backslashIndex = index - 1;
                while (backslashIndex >= start && text[backslashIndex] == '\\') { backslashes++; backslashIndex--; }

                if (backslashes % 2 == 0) return index;
                index++;
            }
            return -1;
        }
    }
}
