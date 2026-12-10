using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Curing box contents and framed photos live in the scene save's own lists, keyed by guid,
    // and are handed out at scene load. A clone's box is rebuilt later, so it came back empty.
    internal static class DecorationState
    {
        // Extra JSON fields for one spawned-placeable record ("" when the object has no state).
        internal static string SerializeDecorationState(GameObject gameObject)
        {
            string extra = "";
            try
            {
                var curing = gameObject.GetComponent<CuringStorage>();
                if (curing != null)
                {
                    var state = curing.SerializeCuringStorage();
                    string serializedState = state != null ? Utils.SerializeObject(state) : null;
                    if (!string.IsNullOrEmpty(serializedState)) extra += $",\"cs\":\"{InteractiveState.EscapeJson(serializedState)}\"";
                }

                var photo = gameObject.GetComponent<FramedPhoto>();
                if (photo != null)
                {
                    var state = photo.Serialize();
                    string serializedState = state != null ? Utils.SerializeObject(state) : null;
                    if (!string.IsNullOrEmpty(serializedState)) extra += $",\"fp\":\"{InteractiveState.EscapeJson(serializedState)}\"";
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[DECOR-STATE] '{gameObject.name}' state could not be saved", exception);
            }
            return extra;
        }

        // Applies the "cs"/"fp" fields of a spawned-placeable record to the re-created object.
        internal static void RestoreDecorationState(GameObject gameObject, string element)
        {
            if (gameObject == null) return;
            ApplyCuringState(gameObject, ReadEscapedField(element, "\"cs\":\""));
            ApplyPhotoState(gameObject, ReadEscapedField(element, "\"fp\":\""));
        }

        internal static string ReadEscapedField(string element, string key)
        {
            int index = element.IndexOf(key, System.StringComparison.Ordinal);
            if (index < 0) return null;
            int start = index + key.Length;
            int end = InteractiveState.FindClosingQuote(element, start);
            if (end < 0) return null;
            return InteractiveState.UnescapeJson(element.Substring(start, end - start));
        }

        private static bool ApplyCuringState(GameObject gameObject, string serialized)
        {
            if (string.IsNullOrEmpty(serialized)) return false;
            var curing = gameObject.GetComponent<CuringStorage>();
            if (curing == null) return false;
            try
            {
                var state = Utils.DeserializeObject<CuringStorageState>(serialized);
                if (state == null) return false;

                // The record may carry an older guid; the live box's own guid wins.
                var current = curing.m_State;
                if (current != null && !string.IsNullOrEmpty(current.m_GUID)) state.m_GUID = current.m_GUID;

                curing.DeserializeCuringStorage(state);
                int count = state.m_CuringItems != null ? state.m_CuringItems.Count : 0;
                ModLogger.Info($"[DECOR-STATE] '{gameObject.name}' curing box restored ({count} items).");
                return true;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[DECOR-STATE] '{gameObject.name}' curing box could not be restored", exception);
                return false;
            }
        }

        private static bool ApplyPhotoState(GameObject gameObject, string serialized)
        {
            if (string.IsNullOrEmpty(serialized)) return false;
            var photo = gameObject.GetComponent<FramedPhoto>();
            if (photo == null) return false;
            try
            {
                var state = Utils.DeserializeObject<FramedPhotoState>(serialized);
                if (state == null) return false;

                var current = photo.m_State;
                if (current != null && !string.IsNullOrEmpty(current.m_GUID)) state.m_GUID = current.m_GUID;

                photo.Deserialize(state);
                return true;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[DECOR-STATE] '{gameObject.name}' photo could not be restored", exception);
                return false;
            }
        }

        // Pre-mod saves: the interior scene's own curing/photo lists, matched by guid to the
        // spawned objects RestoreSpawnedPlaceables just created.
        internal static int TranscodeDecorationStates(SeamlessInteriorInstance instance, SceneSaveGameFormat saveFormat)
        {
            if (instance?.MasterInterior == null || saveFormat == null) return 0;

            var byGuid = new System.Collections.Generic.Dictionary<string, GameObject>();
            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (!string.IsNullOrEmpty(placeable.m_Guid)) byGuid[placeable.m_Guid] = placeable.gameObject;
                var objectGuid = placeable.GetComponent<ObjectGuid>();
                string objectGuidText = SeamlessInteriorsMod.ModGuid(objectGuid);
                if (!string.IsNullOrEmpty(objectGuidText)) byGuid[objectGuidText] = placeable.gameObject;
            }

            int applied = 0;
            if (saveFormat.m_CuringStorageSerialized != null)
            {
                foreach (var state in saveFormat.m_CuringStorageSerialized)
                {
                    if (state == null || string.IsNullOrEmpty(state.m_GUID)) continue;
                    if (!byGuid.TryGetValue(state.m_GUID, out var gameObject)) continue;
                    if (ApplyCuringState(gameObject, Utils.SerializeObject(state))) applied++;
                }
            }
            if (saveFormat.m_FramedPhotoSerialized != null)
            {
                foreach (var state in saveFormat.m_FramedPhotoSerialized)
                {
                    if (state == null || string.IsNullOrEmpty(state.m_GUID)) continue;
                    if (!byGuid.TryGetValue(state.m_GUID, out var gameObject)) continue;
                    if (ApplyPhotoState(gameObject, Utils.SerializeObject(state))) applied++;
                }
            }
            return applied;
        }
    }
}
