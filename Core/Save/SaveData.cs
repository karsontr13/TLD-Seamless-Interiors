using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class SaveData
    {
        // PlayerPrefs keys of older versions, read once by the ModData import and cleared with deleted saves.
        internal const string PLAYER_INSIDE_KEY_PREFIX = "SeamlessInteriors_PlayerInside_";
        internal const string PLAYER_LOCALPOS_KEY_PREFIX = "SeamlessInteriors_PlayerLocalPos_";
        internal const string PLAYER_LOCALROT_KEY_PREFIX = "SeamlessInteriors_PlayerLocalRot_";

        // Which building the player saved in, and where in it (local to the clone scene).
        internal const string PlayerInsideEntry = "player_inside";
        internal const string PlayerOutsideValue = "outside";
        internal const string PlayerLocalPositionEntry = "player_local_position";
        internal const string PlayerLocalRotationEntry = "player_local_rotation";

        public static void SavePlayerInsideState()
        {
            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) return;

            string insideInstanceId = "";
            bool localTransformWritten = false;

            // The player's own building first: parked boxes overlap (the farmhouse box holds its basement).
            var candidates = new List<SeamlessInteriorInstance>();
            SeamlessInteriorInstance current;
            string currentId = PlayerLocation.PlayerInteriorId;
            if (currentId != null && ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(currentId, out current)) candidates.Add(current);
            candidates.AddRange(ModServices.InteriorRegistry.ActiveInteriors.Values);

            foreach (var instance in candidates)
            {
                if (!instance.RunCompleted) continue;
                if (instance.IsPositionInside(playerTransform.position))
                {
                    insideInstanceId = instance.Config.ResolvedInstanceId;

                    // Store the player's position relative to the clone scene.
                    if (instance.MasterInterior != null)
                    {
                        Vector3 localPosition = instance.MasterInterior.transform.InverseTransformPoint(playerTransform.position);
                        Quaternion localRotation = Quaternion.Inverse(instance.MasterInterior.transform.rotation) * playerTransform.rotation;

                        // ":R" keeps full float precision through the round trip.
                        ModServices.Saves.Write(PlayerLocalPositionEntry, System.FormattableString.Invariant($"{localPosition.x:R},{localPosition.y:R},{localPosition.z:R}"));
                        ModServices.Saves.Write(PlayerLocalRotationEntry, System.FormattableString.Invariant($"{localRotation.x:R},{localRotation.y:R},{localRotation.z:R},{localRotation.w:R}"));
                        localTransformWritten = true;

                        if (ModLogger.IsVerbose)
                            ModLogger.Info($"[SAVE-STATE] Player local position saved: {localPosition} rot: {localRotation.eulerAngles}");
                    }
                    break;
                }
            }

            // Saved outside: an old local position would teleport the player into a room on the next load.
            if (!localTransformWritten)
            {
                ModServices.Saves.Delete(PlayerLocalPositionEntry);
                ModServices.Saves.Delete(PlayerLocalRotationEntry);
            }

            ModServices.Saves.Write(PlayerInsideEntry, string.IsNullOrEmpty(insideInstanceId) ? PlayerOutsideValue : insideInstanceId);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[SAVE-STATE] Player save position: {(string.IsNullOrEmpty(insideInstanceId) ? "outside" : insideInstanceId)}");
        }

        public static void ClearSavedPlayerInsideState()
        {
            ModServices.Saves.Write(PlayerInsideEntry, PlayerOutsideValue);
            ModServices.Saves.Delete(PlayerLocalPositionEntry);
            ModServices.Saves.Delete(PlayerLocalRotationEntry);
        }

        // The building the player saved in, or "" when they saved outside.
        public static string GetSavedPlayerInsideInstanceId()
        {
            string insideId = ModServices.Saves.Read(PlayerInsideEntry);
            return insideId == null || insideId == PlayerOutsideValue ? "" : insideId;
        }

        // The save file outranks the record: for a parked building the position the save carried (PlayerManager.m_SaveGamePosition) settles it, and a disagreeing record is repaired before anything reads it.
        private const float SAVE_OVER_BUILDING_SIDE = 12f;
        private const float SAVE_OVER_BUILDING_BELOW = 5f;
        private const float SAVE_OVER_BUILDING_ABOVE = 12f;
        internal static Vector3? s_SavePositionInParkedRoom;
        internal static string s_SavePositionInParkedRoomId;

        internal static string RepairInsideRecordFromSavePosition(string sceneName, string savedInsideId)
        {
            s_SavePositionInParkedRoom = null;
            s_SavePositionInParkedRoomId = null;

            try
            {
                string saveName = SaveGameSystem.m_CurrentSaveName;
                var playerManager = GameManager.GetPlayerManagerComponent();
                if (string.IsNullOrEmpty(saveName) || playerManager == null) return savedInsideId;

                Vector3 savePosition = playerManager.m_SaveGamePosition;
                if (savePosition.sqrMagnitude < 1f) return savedInsideId;

                InteriorConfig best = null;
                float bestSide = float.MaxValue;
                foreach (var config in InteriorCatalog.SupportedInteriors)
                {
                    if (config.ExteriorSceneName != sceneName || !config.IsParked) continue;

                    Vector3 parked = config.FallbackPosition + config.ParkOffset;
                    float up = savePosition.y - parked.y;
                    if (up < -SAVE_OVER_BUILDING_BELOW || up > SAVE_OVER_BUILDING_ABOVE) continue;

                    float side = new Vector2(savePosition.x - parked.x, savePosition.z - parked.z).magnitude;
                    if (side > SAVE_OVER_BUILDING_SIDE || side >= bestSide) continue;

                    best = config;
                    bestSide = side;
                }

                if (best == null) return savedInsideId;

                string instanceId = best.ResolvedInstanceId;
                s_SavePositionInParkedRoom = savePosition;
                s_SavePositionInParkedRoomId = instanceId;
                if (savedInsideId == instanceId) return savedInsideId;

                ModServices.Saves.Write(PlayerInsideEntry, instanceId);
                ModServices.Saves.Delete(PlayerLocalPositionEntry);
                ModServices.Saves.Delete(PlayerLocalRotationEntry);

                string was = string.IsNullOrEmpty(savedInsideId) ? "-" : savedInsideId;
                ModLogger.Warning($"[SAVE-POSITION] '{saveName}': the save file puts the player in {instanceId}'s parked room (X {savePosition.x:F1}, Z {savePosition.z:F1}, {savePosition.y - best.FallbackPosition.y:F1} m over the building) but the mod's own record said '{(was == "-" ? "outside" : was)}'. The file wins: record repaired, the room will be built first and the player put back where the save had them.");
                return instanceId;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[SAVE-POSITION] The save's position could not be checked", exception);
                return savedInsideId;
            }
        }

        public static bool HasSavedPlayerInsideState()
        {
            return ModServices.Saves.Exists(PlayerInsideEntry);
        }

        public static Vector3? GetSavedPlayerLocalPosition(string instanceId = null)
        {
            if (instanceId != null && GetSavedPlayerInsideInstanceId() != instanceId) return null;

            string positionText = ModServices.Saves.Read(PlayerLocalPositionEntry);
            if (string.IsNullOrEmpty(positionText)) return null;

            string[] parts = positionText.Split(',');
            if (parts.Length != 3) return null;

            // InvariantCulture: the value must read back the same regardless of the
            // system's decimal separator.
            if (float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float positionX) &&
                float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float positionY) &&
                float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float positionZ))
            {
                return new Vector3(positionX, positionY, positionZ);
            }
            return null;
        }

        public static Quaternion? GetSavedPlayerLocalRotation(string instanceId = null)
        {
            if (instanceId != null && GetSavedPlayerInsideInstanceId() != instanceId) return null;

            string rotationText = ModServices.Saves.Read(PlayerLocalRotationEntry);
            if (string.IsNullOrEmpty(rotationText)) return null;

            string[] parts = rotationText.Split(',');
            if (parts.Length != 4) return null;

            if (float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rotationX) &&
                float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rotationY) &&
                float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rotationZ) &&
                float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rotationW))
            {
                return new Quaternion(rotationX, rotationY, rotationZ, rotationW);
            }
            return null;
        }

        // A building's ModData entry name, for example "CampOffice_placeables.json".
        internal static string GetInstanceEntryName(SeamlessInteriorInstance instance, string suffix)
        {
            return instance.Config.ResolvedInstanceId + suffix;
        }

        // An entry that could not be parsed is copied to a file before the next save replaces it.
        internal static void KeepUnreadableEntry(string entryName)
        {
            try
            {
                string fileName = SaveGameSystem.m_CurrentSaveName + "_" + entryName + ".unreadable_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string copyPath = Path.Combine(ModServices.ModPaths.DataDirectory(), fileName);
                File.WriteAllText(copyPath, ModServices.Saves.Read(entryName) ?? "");
                ModLogger.Warning($"[SAVE-GUARD] Unreadable entry kept aside: {copyPath}");
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-GUARD] Could not back it up", exception); }
        }

        // Decides whether a non-child item is inside the clone: the geometric volume test comes first (no ray or collider needed), with the raycast as a backup.
        public static bool IsPositionInsideFull(SeamlessInteriorInstance instance, Vector3 position)
        {
            if (instance == null || instance.MasterInterior == null) return false;

            // Nothing but the room is anywhere near a parked room's box. See IsPositionInParkedRoom.
            if (instance.Config != null && instance.Config.IsParked) return instance.IsPositionInParkedRoom(position, 0f);

            bool wasActive = instance.MasterInterior.activeSelf;
            if (!wasActive) instance.MasterInterior.SetActive(true);

            try
            {
                if (instance.InteriorTrigger != null)
                {
                    // Outside the volume: not this building's, and no ray is going to
                    // change that.
                    if (!instance.IsPositionInVolume(position, -0.7f)) return false;

                    // Inside the volume is not enough (the box reaches past the walls) and a roof alone does not settle it (eaves), so both a roof overhead and clone floor underneath are required.
                    return instance.IsPositionInsideRaycastOnly(position, SeamlessInteriorInstance.ITEM_RAY_ORIGIN_LIFT);
                }

                // No trigger to test against (a sub-interior with no volume built yet):
                // fall back to the full ray test.
                return instance.IsPositionInsideRaycastOnly(position, SeamlessInteriorInstance.ITEM_RAY_ORIGIN_LIFT);
            }
            finally
            {
                if (!wasActive) instance.MasterInterior.SetActive(false);
            }
        }
    }
}
