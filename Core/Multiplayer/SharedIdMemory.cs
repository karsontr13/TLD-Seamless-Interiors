#if SI_MULTIPLAYER
using Il2Cpp;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class SharedIdMemory
    {
        // An object that left the place its co-op id was worked out from cannot work it out again after a load,
        // so the save keeps the id with the object's own guid and the spot it stands on.

        private const string SharedGuidMemoryEntry = "coop_ids";
        private const char SHARED_GUID_MEMORY_SEPARATOR = '|';
        private const int SHARED_GUID_MEMORY_FIELDS = 5;

        // Houses of one type share guids, so a remembered id is given only to the object standing where it was saved.
        private const float REMEMBERED_SPOT_DISTANCE_METERS = 0.5f;

        private struct RememberedSharedGuid
        {
            internal Vector3 Position;
            internal string SharedGuid;
        }

        // Ids read from the save that no object has taken yet, by the object's own guid.
        private static readonly Dictionary<string, List<RememberedSharedGuid>> s_RememberedSharedGuids =
            new Dictionary<string, List<RememberedSharedGuid>>();
        private const int NOTHING_LOADED = -1;
        private static int s_SharedGuidMemoryGeneration = NOTHING_LOADED;

        // Read once per scene load: asking the save store costs too much to do for every id the co-op mod wants.
        private static void LoadSharedGuidMemory()
        {
            if (s_SharedGuidMemoryGeneration == SeamlessInteriorsMod.s_SceneGeneration || !SaveStore.Prepare()) return;
            s_SharedGuidMemoryGeneration = SeamlessInteriorsMod.s_SceneGeneration;
            s_RememberedSharedGuids.Clear();

            string text = SaveStore.Read(SharedGuidMemoryEntry);
            if (text == null) return;
            foreach (string line in text.Split('\n'))
            {
                string[] fields = line.Split(SHARED_GUID_MEMORY_SEPARATOR);
                if (fields.Length != SHARED_GUID_MEMORY_FIELDS) continue;
                float x, y, z;
                if (!TryReadCoordinate(fields[1], out x) || !TryReadCoordinate(fields[2], out y) || !TryReadCoordinate(fields[3], out z)) continue;

                List<RememberedSharedGuid> spots;
                if (!s_RememberedSharedGuids.TryGetValue(fields[0], out spots))
                    s_RememberedSharedGuids[fields[0]] = spots = new List<RememberedSharedGuid>();
                spots.Add(new RememberedSharedGuid { Position = new Vector3(x, y, z), SharedGuid = fields[4] });
            }
        }

        private static bool TryReadCoordinate(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        internal static bool TryTakeRememberedSharedGuid(GameObject gameObject, string ownGuid, out string sharedGuid)
        {
            sharedGuid = null;
            LoadSharedGuidMemory();
            List<RememberedSharedGuid> spots;
            if (!s_RememberedSharedGuids.TryGetValue(ownGuid, out spots)) return false;

            Vector3 position = gameObject.transform.position;
            for (int index = 0; index < spots.Count; index++)
            {
                if ((spots[index].Position - position).sqrMagnitude > REMEMBERED_SPOT_DISTANCE_METERS * REMEMBERED_SPOT_DISTANCE_METERS) continue;
                sharedGuid = spots[index].SharedGuid;
                spots.RemoveAt(index);
                if (spots.Count == 0) s_RememberedSharedGuids.Remove(ownGuid);
                return true;
            }
            return false;
        }

        // A building gives a piece that arrived from elsewhere a new guid; the other players keep knowing it by the same id.
        internal static void KeepSharedGuid(GameObject gameObject, string newOwnGuid, string sharedGuid)
        {
            if (string.IsNullOrEmpty(sharedGuid)) return;
            SharedWorld.s_SharedGuidEntries[gameObject.GetInstanceID()] = new SharedWorld.SharedGuidEntry { Owner = gameObject, OwnGuid = newOwnGuid, SharedGuid = sharedGuid };
            SharedWorld.s_SharedGuidObjects[sharedGuid] = gameObject;
        }

        // Written with every furniture save: the ids that could not be worked out again, then those still waiting for their object.
        internal static void SaveSharedGuidMemory()
        {
            if (!MultiplayerCompat.IsInstalled || !SaveStore.Prepare()) return;
            LoadSharedGuidMemory();

            var lines = new List<string>();
            var heldByObjects = new HashSet<string>();
            foreach (SharedWorld.SharedGuidEntry entry in SharedWorld.s_SharedGuidEntries.Values)
            {
                if (entry.Owner == null || ObjectGuid.MaybeGetGuidFromGameObject(entry.Owner) != entry.OwnGuid) continue;
                heldByObjects.Add(entry.SharedGuid);
                if (SharedWorld.WorkOutSharedGuid(entry.Owner, entry.OwnGuid) == entry.SharedGuid) continue;
                lines.Add(WriteSharedGuidMemoryLine(entry.OwnGuid, entry.Owner.transform.position, entry.SharedGuid));
            }

            foreach (var pair in s_RememberedSharedGuids)
                foreach (RememberedSharedGuid spot in pair.Value)
                    if (!heldByObjects.Contains(spot.SharedGuid))
                        lines.Add(WriteSharedGuidMemoryLine(pair.Key, spot.Position, spot.SharedGuid));

            SaveStore.Write(SharedGuidMemoryEntry, string.Join("\n", lines));
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[SHARED-ID] {lines.Count} co-op ids remembered with the save.");
        }

        private static string WriteSharedGuidMemoryLine(string ownGuid, Vector3 position, string sharedGuid)
        {
            return System.FormattableString.Invariant(
                $"{ownGuid}{SHARED_GUID_MEMORY_SEPARATOR}{position.x:F2}{SHARED_GUID_MEMORY_SEPARATOR}{position.y:F2}{SHARED_GUID_MEMORY_SEPARATOR}{position.z:F2}{SHARED_GUID_MEMORY_SEPARATOR}{sharedGuid}");
        }

        internal static void ForgetSharedGuidMemory()
        {
            s_RememberedSharedGuids.Clear();
            s_SharedGuidMemoryGeneration = NOTHING_LOADED;
        }
    }
}
#endif
