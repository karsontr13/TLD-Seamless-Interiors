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
            if (currentId != null && InteriorRegistry.ActiveInteriors.TryGetValue(currentId, out current)) candidates.Add(current);
            candidates.AddRange(InteriorRegistry.ActiveInteriors.Values);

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
                        SaveStore.Write(PlayerLocalPositionEntry, System.FormattableString.Invariant($"{localPosition.x:R},{localPosition.y:R},{localPosition.z:R}"));
                        SaveStore.Write(PlayerLocalRotationEntry, System.FormattableString.Invariant($"{localRotation.x:R},{localRotation.y:R},{localRotation.z:R},{localRotation.w:R}"));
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
                SaveStore.Delete(PlayerLocalPositionEntry);
                SaveStore.Delete(PlayerLocalRotationEntry);
            }

            SaveStore.Write(PlayerInsideEntry, string.IsNullOrEmpty(insideInstanceId) ? PlayerOutsideValue : insideInstanceId);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[SAVE-STATE] Player save position: {(string.IsNullOrEmpty(insideInstanceId) ? "outside" : insideInstanceId)}");
        }

        public static void ClearSavedPlayerInsideState()
        {
            SaveStore.Write(PlayerInsideEntry, PlayerOutsideValue);
            SaveStore.Delete(PlayerLocalPositionEntry);
            SaveStore.Delete(PlayerLocalRotationEntry);
        }

        // The building the player saved in, or "" when they saved outside.
        public static string GetSavedPlayerInsideInstanceId()
        {
            string insideId = SaveStore.Read(PlayerInsideEntry);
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
                foreach (var config in SeamlessInteriorsMod.SupportedInteriors)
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

                string id = best.ResolvedInstanceId;
                s_SavePositionInParkedRoom = savePosition;
                s_SavePositionInParkedRoomId = id;
                if (savedInsideId == id) return savedInsideId;

                SaveStore.Write(PlayerInsideEntry, id);
                SaveStore.Delete(PlayerLocalPositionEntry);
                SaveStore.Delete(PlayerLocalRotationEntry);

                string was = string.IsNullOrEmpty(savedInsideId) ? "-" : savedInsideId;
                ModLogger.Warning($"[SAVE-POSITION] '{saveName}': the save file puts the player in {id}'s parked room (X {savePosition.x:F1}, Z {savePosition.z:F1}, {savePosition.y - best.FallbackPosition.y:F1} m over the building) but the mod's own record said '{(was == "-" ? "outside" : was)}'. The file wins: record repaired, the room will be built first and the player put back where the save had them.");
                return id;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[SAVE-POSITION] The save's position could not be checked", exception);
                return savedInsideId;
            }
        }

        public static bool HasSavedPlayerInsideState()
        {
            return SaveStore.Exists(PlayerInsideEntry);
        }

        public static Vector3? GetSavedPlayerLocalPosition(string instanceId = null)
        {
            if (instanceId != null && GetSavedPlayerInsideInstanceId() != instanceId) return null;

            string positionText = SaveStore.Read(PlayerLocalPositionEntry);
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

            string rotationText = SaveStore.Read(PlayerLocalRotationEntry);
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
                string copyPath = Path.Combine(ModPaths.DataDirectory(), fileName);
                File.WriteAllText(copyPath, SaveStore.Read(entryName) ?? "");
                ModLogger.Warning($"[SAVE-GUARD] Unreadable entry kept aside: {copyPath}");
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-GUARD] Could not back it up", exception); }
        }

        // Each building's data now lives in its own file, named after its instance id.
        internal static string GetPlaceableEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_placeables.json");
        }

        // Global save trigger (called from the Harmony patch).
        public static void SaveAllPlaceablePositions()
        {
            CarriedDecorations.SaveCarriedOrigins();
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                SavePlaceablePositions(instance);
            }
#if SI_MULTIPLAYER
            // Last, so the guids the buildings just gave to arrived pieces are the ones written.
            SharedIdMemory.SaveSharedGuidMemory();
#endif
        }

        // Writes the positions of the placed objects (furniture, decorations) of one
        // building: the game's own save system cannot match them inside a clone.
        private static void SavePlaceablePositions(SeamlessInteriorInstance instance)
        {
            instance.MovedContainers.Clear();
            if (instance.MasterInterior == null || !instance.RunCompleted) return;
            if (!Hydration.CanPersistContent(instance)) return;
            if (instance.PlaceableSaveBlocked) return;

            string path = GetPlaceableEntryName(instance);
            if (path == null) return;

            Transform interiorTransform = instance.MasterInterior.transform;

            var placeablesInInterior = InteriorScan.Placeables(instance.MasterInterior);
            RememberOwnPlaceableGuids(instance);
            BindArrivedChildren(instance, placeablesInInterior);
            var entries = new List<string>();
            var savedGuids = new HashSet<string>();
            var bestByGuid = BestPlaceablePerGuid(placeablesInInterior);
            RememberRoomPlaceableGuids(instance, placeablesInInterior);
            var movedByGuid = FindMovedRoomPlaceables(instance);

            // Positions are stored relative to the clone, so they survive the clone being
            // rebuilt somewhere else.
            foreach (var placeable in placeablesInInterior)
            {
                if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (bestByGuid[placeable.m_Guid] != placeable) continue;
                if (movedByGuid.ContainsKey(placeable.m_Guid)) continue;

                Vector3 relativePosition = interiorTransform.InverseTransformPoint(placeable.transform.position);
                Quaternion relativeRotation = Quaternion.Inverse(interiorTransform.rotation) * placeable.transform.rotation;
                Vector3 localScale = placeable.transform.localScale;
                bool active = placeable.gameObject.activeSelf;

                entries.Add($"{{\"g\":\"{placeable.m_Guid}\",\"px\":{relativePosition.x:R},\"py\":{relativePosition.y:R},\"pz\":{relativePosition.z:R},\"rx\":{relativeRotation.x:R},\"ry\":{relativeRotation.y:R},\"rz\":{relativeRotation.z:R},\"rw\":{relativeRotation.w:R},\"sx\":{localScale.x:R},\"sy\":{localScale.y:R},\"sz\":{localScale.z:R},\"a\":{(active ? "true" : "false")}}}");
                savedGuids.Add(placeable.m_Guid);
            }

            // Room furniture moved out of the room's hierarchy (customize mode), found by its guid.
            foreach (var movedPlaceable in movedByGuid.Values)
                AppendPlaceableEntry(movedPlaceable, interiorTransform, entries, savedGuids, instance.MovedContainers);

            AppendStrayPlaceables(instance, savedGuids, interiorTransform, entries, out int movedCount, out List<Il2CppTLD.Placement.Placeable> strays);

            // Furniture this room is still waiting for stays on record until its source building is built.
            foreach (var waiting in instance.WaitingMoves)
                if (!savedGuids.Contains(waiting.Key)) entries.Add(PlaceableRecordJson(waiting.Value));

            // Tells the restore this file was written with stable guids (see StableGuids.cs).
            entries.Add($"{{\"g\":\"{SeamlessInteriorsMod.StableGuidMarker}\"}}");

            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            SaveStore.Write(path, json);

            // Furniture the player put down themselves needs more than a transform - it
            // has to be re-created from scratch on the next load. See SaveSpawnedPlaceables.
            SaveSpawnedPlaceables(instance, strays);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[PLACEABLE-SAVE] {instance.Config.InteriorSceneBaseName}: {entries.Count} Placeables saved ({movedCount} moved): {path}");

            // Reported at normal level: anything counted was standing outside the clone and has just been written into the building's save file.
            if (movedCount > 0)
                ModLogger.Info($"[PLACEABLE-SAVE] {instance.Config.ResolvedInstanceId}: {movedCount} objects from outside the clone were adopted.");
        }

        // Adds the furniture inside the building that is not a child of the room.
        private static void AppendStrayPlaceables(SeamlessInteriorInstance instance, HashSet<string> savedGuids, Transform interiorTransform, List<string> entries, out int movedCount, out List<Il2CppTLD.Placement.Placeable> strays)
        {
            // Moved (non-child) placeables: the scan is shared through SceneScan, a coarse bounds pre-filter drops most objects, and SetActive happens only when a borderline candidate exists.
            var allPlaceables = SceneScan.PlaceablesAll();
            movedCount = 0;

            Bounds filter;
            bool hasFilter = SeamlessInteriorsMod.TryGetWorldFilterBounds(instance, out filter);
            List<Il2CppTLD.Placement.Placeable> pending = null;
            strays = new List<Il2CppTLD.Placement.Placeable>();

            foreach (var placeable in allPlaceables)
            {
                if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (savedGuids.Contains(placeable.m_Guid) && !IsArrivedTwin(instance, placeable)) continue;

                Vector3 position = placeable.transform.position;
                StrayVerdict verdict = SeamlessInteriorsMod.ClassifyStray(instance, hasFilter, filter, position, placeable.transform);
                if (verdict == StrayVerdict.Outside) continue;

                // NEVER touch objects on the player, in their hands, in their inventory or
                // under WorldView.
                if (SeamlessInteriorsMod.IsPlayerOrInventory(placeable.transform)) continue;
                if (Spawning.IsOnExteriorShell(placeable.transform)) continue;

                if (verdict == StrayVerdict.NeedsRaycast)
                {
                    // The ray test requires the clone scene to be OPEN; candidates are
                    // collected and processed together below.
                    if (pending == null) pending = new List<Il2CppTLD.Placement.Placeable>();
                    pending.Add(placeable);
                    continue;
                }

                BindForeignPlaceable(instance, placeable);
                if (savedGuids.Contains(placeable.m_Guid)) continue;
                AppendPlaceableEntry(placeable, interiorTransform, entries, savedGuids, instance.MovedContainers);
                strays.Add(placeable);
                movedCount++;
            }

            if (pending != null && pending.Count > 0)
            {
                bool wasActive = instance.MasterInterior.activeSelf;
                if (!wasActive) instance.MasterInterior.SetActive(true);

                foreach (var placeable in pending)
                {
                    if (placeable == null || placeable.gameObject == null) continue;
                    if (savedGuids.Contains(placeable.m_Guid) && !IsArrivedTwin(instance, placeable)) continue;
                    if (!instance.IsPositionInsideRaycastOnly(placeable.transform.position, SeamlessInteriorInstance.ITEM_RAY_ORIGIN_LIFT)) continue;

                    BindForeignPlaceable(instance, placeable);
                    if (savedGuids.Contains(placeable.m_Guid)) continue;
                    AppendPlaceableEntry(placeable, interiorTransform, entries, savedGuids, instance.MovedContainers);
                    strays.Add(placeable);
                    movedCount++;
                }

                if (!wasActive) instance.MasterInterior.SetActive(false);
            }
        }

        // Spawned placeables (player-placed furniture and decorations) get their own file with the game's full PlaceableSaveData in clone-local space, re-created through Placeable.FindOrCreateAndDeserialize and rewritten on every save.
        internal static string GetSpawnedPlaceableEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_spawn_placeables.json");
        }

        // Cached: reading an IL2CPP static string property allocates a fresh managed
        // string every time, and this is asked once per placeable on every save.
        private static string s_SpawnedNameSuffix;

        internal static string SpawnedNameSuffix()
        {
            if (s_SpawnedNameSuffix != null) return s_SpawnedNameSuffix;

            string suffix = null;
            try { suffix = Il2CppTLD.Placement.Placeable.SPAWNED_NAME_SUFFIX; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] Reading Placeable.SPAWNED_NAME_SUFFIX failed", exception); }

            s_SpawnedNameSuffix = string.IsNullOrEmpty(suffix) ? " (PLACED)" : suffix;
            return s_SpawnedNameSuffix;
        }

        internal static void RememberOwnPlaceableObjects(SeamlessInteriorInstance instance)
        {
            instance.OwnPlaceableObjects.Clear();
            instance.OwnPlaceableGuids.Clear();
            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
                if (placeable != null) instance.OwnPlaceableObjects.Add(placeable.GetInstanceID());
        }

        // The game gives the furniture its guids after the room is first switched on, so they are read before a record is compared with them.
        private static void RememberOwnPlaceableGuids(SeamlessInteriorInstance instance)
        {
            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
                if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid) && IsRoomsOwnObject(instance, placeable))
                    instance.OwnPlaceableGuids.Add(placeable.m_Guid);
        }

        // A guid some house was built with: another piece carrying it would be taken for that house's own.
        private static bool IsHouseFurnitureGuid(string guid)
        {
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
                if (instance != null && instance.OwnPlaceableGuids.Contains(guid)) return true;
            foreach (string baseName in Environment.s_PristineTemplates.Keys)
                if (OnDemandBuild.TemplateHoldsPlaceable(baseName, guid)) return true;
            return false;
        }

        // A piece put down in a room can become its child straight away, where the pass over strays never sees it.
        private static void BindArrivedChildren(SeamlessInteriorInstance instance, IEnumerable<Il2CppTLD.Placement.Placeable> roomPlaceables)
        {
            foreach (var placeable in roomPlaceables)
            {
                if (placeable == null || placeable.gameObject == null || !placeable.gameObject.activeSelf) continue;
                if (string.IsNullOrEmpty(placeable.m_Guid) || IsRoomsOwnObject(instance, placeable)) continue;
                if (IsHouseFurnitureGuid(placeable.m_Guid)) BindForeignPlaceable(instance, placeable);
            }
        }

        internal static bool IsRoomsOwnObject(SeamlessInteriorInstance instance, Il2CppTLD.Placement.Placeable placeable)
        {
            return instance.OwnPlaceableObjects.Contains(placeable.GetInstanceID());
        }

        // A piece from a house of the same type standing outside the room's hierarchy under a guid the room already holds.
        private static bool IsArrivedTwin(SeamlessInteriorInstance instance, Il2CppTLD.Placement.Placeable placeable)
        {
            return !IsRoomsOwnObject(instance, placeable) && placeable.gameObject.activeInHierarchy
                && !InteriorRegistry.IsUnderAnyMasterInterior(placeable.transform) && !IsUnderPristineTemplate(placeable.transform);
        }

        // Furniture brought in from elsewhere becomes this room's own object, saved in full and rebuilt without its source.
        // It gets a new guid, since the game hands back the existing object for a guid the source building still holds.
        internal static void BindForeignPlaceable(SeamlessInteriorInstance instance, Il2CppTLD.Placement.Placeable placeable)
        {
            if (placeable == null || placeable.gameObject == null || string.IsNullOrEmpty(placeable.m_Guid)) return;
            // The room's own furniture, moved out of its hierarchy, keeps its identity.
            if (IsRoomsOwnObject(instance, placeable)) return;

            bool hasSuffix = placeable.gameObject.name.IndexOf(SpawnedNameSuffix(), System.StringComparison.Ordinal) >= 0;
            if (!hasSuffix || IsHouseFurnitureGuid(placeable.m_Guid))
            {
                var objectGuid = placeable.GetComponent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) return;

                string oldGuid = placeable.m_Guid;
                string newGuid = System.Guid.NewGuid().ToString();
#if SI_MULTIPLAYER
                string sharedGuid = MultiplayerCompat.IsInstalled ? SharedWorld.SharedGuidOf(placeable.gameObject) : null;
#endif
                try
                {
                    Il2CppTLD.Placement.PlaceableManager.Remove(placeable);
                    Il2CppTLD.PDID.PdidTable.RuntimeAddOrReplace(objectGuid, newGuid);
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[BIND] {instance.Config.ResolvedInstanceId}: '{placeable.gameObject.name}' could not be given its own guid", exception);
                    return;
                }
                placeable.m_Guid = newGuid;
#if SI_MULTIPLAYER
                SharedIdMemory.KeepSharedGuid(placeable.gameObject, newGuid, sharedGuid);
#endif
                if (!hasSuffix) placeable.gameObject.name += SpawnedNameSuffix();
                ModLogger.Info($"[BIND] {instance.Config.ResolvedInstanceId}: '{placeable.gameObject.name}' now belongs to this building ({oldGuid} -> {newGuid}).");
            }

            instance.SpawnedPlaceableGuids.Add(placeable.m_Guid);
            if (placeable.gameObject.activeSelf) instance.SpawnedShouldBeActive.Add(placeable.m_Guid);
        }

        // Is this a placeable the player put down? The guid set is the reliable answer; the name suffix is only the fallback.
        public static bool IsSpawnedPlaceable(SeamlessInteriorInstance instance, Il2CppTLD.Placement.Placeable placeable)
        {
            if (placeable == null || placeable.gameObject == null) return false;

            if (instance != null && !string.IsNullOrEmpty(placeable.m_Guid)
                && instance.SpawnedPlaceableGuids.Contains(placeable.m_Guid))
                return true;

            return placeable.gameObject.name.IndexOf(SpawnedNameSuffix(), System.StringComparison.Ordinal) >= 0;
        }

        private static void SaveSpawnedPlaceables(SeamlessInteriorInstance instance, List<Il2CppTLD.Placement.Placeable> strays)
        {
            string path = GetSpawnedPlaceableEntryName(instance);
            if (path == null) return;

            Transform interiorTransform = instance.MasterInterior.transform;
            var entries = new List<string>();

            // One record per object, keyed by name and position, since a copy created from an old record can come back with a fresh guid and the file would otherwise double on every load.
            var seen = new HashSet<string>();
            var all = new List<Il2CppTLD.Placement.Placeable>(InteriorScan.Placeables(instance.MasterInterior));
            // What stands in the room but outside its hierarchy is saved in full too.
            all.AddRange(strays);
            var bestByGuid = BestPlaceablePerGuid(all);

            foreach (var placeable in all)
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (bestByGuid[placeable.m_Guid] != placeable) continue;
                if (!IsSpawnedPlaceable(instance, placeable)) continue;
                if (SeamlessInteriorsMod.IsPlayerOrInventory(placeable.transform)) continue;

                Vector3 localPosition = interiorTransform.InverseTransformPoint(placeable.transform.position);
                string identity = $"{Spawning.CleanGearName(placeable.gameObject.name)}_{localPosition.x:F2}_{localPosition.y:F2}_{localPosition.z:F2}";
                if (!seen.Add(identity)) continue;

                try
                {
                    var data = placeable.Serialize();
                    if (data == null) continue;

                    // World -> clone-local, so the record still means the same spot after
                    // the clone is rebuilt and re-aligned.
                    data.m_Position = interiorTransform.InverseTransformPoint(data.m_Position);
                    data.m_Rotation = Quaternion.Inverse(interiorTransform.rotation) * data.m_Rotation;

                    string serialized = Il2Cpp.Utils.SerializeObject(data);
                    if (string.IsNullOrEmpty(serialized)) continue;

                    // Curing box / framed photo contents travel with the record.
                    string extra = DecorationState.SerializeDecorationState(placeable.gameObject);
                    entries.Add($"{{\"g\":\"{InteractiveState.EscapeJson(placeable.m_Guid)}\",\"d\":\"{InteractiveState.EscapeJson(serialized)}\"{extra}}}");
                }
                catch (System.Exception exception)
                {
                    if (ModLogger.IsVerbose)
                        ModLogger.ErrorOnce($"[SPAWN-PLACEABLE-SAVE] '{placeable.gameObject.name}' could not be saved", exception);
                }
            }

            entries.AddRange(instance.OrphanSpawnEntries);
            SaveStore.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[SPAWN-PLACEABLE-SAVE] {instance.Config.ResolvedInstanceId}: {entries.Count} placed objects saved.");
        }

        // A template decoration taken out and put back elsewhere exists twice with one guid: the
        // switched-off template copy and the placed one. Only one may be saved, the one standing.
        private static Dictionary<string, Il2CppTLD.Placement.Placeable> BestPlaceablePerGuid(
            IEnumerable<Il2CppTLD.Placement.Placeable> placeables)
        {
            var best = new Dictionary<string, Il2CppTLD.Placement.Placeable>();
            foreach (var placeable in placeables)
            {
                if (placeable == null || placeable.gameObject == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                Il2CppTLD.Placement.Placeable current;
                if (!best.TryGetValue(placeable.m_Guid, out current) || PlaceableRank(placeable) > PlaceableRank(current)) best[placeable.m_Guid] = placeable;
            }
            return best;
        }

        // Adds the guids of the furniture standing in the room now to the room's list.
        internal static void RememberRoomPlaceableGuids(SeamlessInteriorInstance instance, IEnumerable<Il2CppTLD.Placement.Placeable> roomPlaceables)
        {
            foreach (var placeable in roomPlaceables)
                if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid)) instance.RoomPlaceableGuids.Add(placeable.m_Guid);
        }

        // Room furniture that customize mode moved out of the room's hierarchy, found by its guid.
        private static Dictionary<string, Il2CppTLD.Placement.Placeable> FindMovedRoomPlaceables(SeamlessInteriorInstance instance)
        {
            var movedByGuid = new Dictionary<string, Il2CppTLD.Placement.Placeable>();
            Transform roomTransform = instance.MasterInterior.transform;
            Bounds roomArea;
            bool hasRoomArea = SeamlessInteriorsMod.TryGetWorldFilterBounds(instance, out roomArea);

            foreach (var placeable in SceneScan.PlaceablesAll())
            {
                if (placeable == null || placeable.gameObject == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (!instance.RoomPlaceableGuids.Contains(placeable.m_Guid) || !IsRoomsOwnObject(instance, placeable)) continue;
                if (placeable.transform.IsChildOf(roomTransform)) continue;
                if (!placeable.gameObject.activeInHierarchy) continue;
                if (hasRoomArea && !roomArea.Contains(placeable.transform.position)) continue;
                if (SeamlessInteriorsMod.IsPlayerOrInventory(placeable.transform)) continue;

                movedByGuid[placeable.m_Guid] = placeable;
            }
            return movedByGuid;
        }

        private static int PlaceableRank(Il2CppTLD.Placement.Placeable placeable)
        {
            int rank = 0;
            if (placeable.gameObject.activeSelf) rank += 2;
            if (placeable.gameObject.name.IndexOf(SpawnedNameSuffix(), System.StringComparison.Ordinal) >= 0) rank += 1;
            return rank;
        }

        // Re-creates the player-placed furniture; idempotent, since FindOrCreateAndDeserialize matches on the guid.
        public static int RestoreSpawnedPlaceables(SeamlessInteriorInstance instance)
        {
            int applied = 0;
            IEnumerator routine = RestoreSpawnedPlaceablesRoutine(instance, false, count => applied = count);
            while (routine.MoveNext()) { }
            return applied;
        }

        // Spread: one object at a time within the frame budget. A full base has hundreds, and
        // creating them in one go held a frame for 926 ms, measured at Camp Office.
        public static IEnumerator RestoreSpawnedPlaceablesRoutine(SeamlessInteriorInstance instance, bool spread, System.Action<int> done)
        {
            done?.Invoke(0);
            if (instance == null || instance.MasterInterior == null) yield break;

            string path = GetSpawnedPlaceableEntryName(instance);
            if (path == null || !SaveStore.Exists(path)) yield break;

            string json;
            try { json = SaveStore.Read(path); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] RestoreSpawnedPlaceablesRoutine failed", exception); yield break; }

            var elements = LegacyImport.SplitJsonArray(json);
            if (elements.Count == 0) yield break;

            RememberOwnPlaceableGuids(instance);
            Transform interiorTransform = instance.MasterInterior.transform;
            int applied = 0;
            int carried = 0;
            var failedNames = new List<string>();

            // A file written before the de-duplication can still hold the same object many times, so duplicates are dropped on the way in as well.
            var seenGuids = new HashSet<string>();
            instance.OrphanSpawnEntries.Clear();

            foreach (var element in elements)
            {
                if (spread && FrameBudget.Exceeded())
                {
                    yield return null;
                    if (instance.MasterInterior == null) yield break;
                }

                string guid = ExtractString(element, "\"g\":\"", "\"");
                if (string.IsNullOrEmpty(guid)) continue;
                if (!seenGuids.Add(guid)) continue;

                int dataIndex = element.IndexOf("\"d\":\"", System.StringComparison.Ordinal);
                if (dataIndex < 0) continue;
                int dataStart = dataIndex + 5;
                int dataEnd = InteractiveState.FindClosingQuote(element, dataStart);
                if (dataEnd < 0) continue;

                string serialized = InteractiveState.UnescapeJson(element.Substring(dataStart, dataEnd - dataStart));
                if (string.IsNullOrEmpty(serialized)) continue;

                // Recorded whatever the outcome: this guid names one of the player's own objects, even if re-creating it failed.
                instance.SpawnedPlaceableGuids.Add(guid);

                // It is in the backpack now: the record still describes the decoration standing where it was put, so it is not restored (see CarriedDecorations.cs).
                if (CarriedDecorations.IsCarriedDecoration(guid))
                {
                    carried++;
                    continue;
                }

                // The game hands back the existing object for a guid, a kept template's included, so such a record never asks by a house's guid.
                // The room's own piece is placed by its position record; another house's piece is rebuilt under a new guid.
                if (instance.OwnPlaceableGuids.Contains(guid)) continue;
                if (IsHouseFurnitureGuid(guid))
                {
                    instance.ReplacedPlacedGuids.Add(guid);
                    guid = System.Guid.NewGuid().ToString();
                    instance.SpawnedPlaceableGuids.Add(guid);
                }

                // Newtonsoft omits a false bool, so "no m_ActiveSelf field" means the
                // player had switched this decoration off and it must stay off.
                if (serialized.IndexOf("\"m_ActiveSelf\":true", System.StringComparison.Ordinal) >= 0)
                    instance.SpawnedShouldBeActive.Add(guid);

                var created = ApplySpawnedPlaceable(interiorTransform, guid, serialized, out bool onPlayer);
                if (created != null)
                {
                    applied++;
                    DecorationState.RestoreDecorationState(created, element);
                }
                else
                {
                    failedNames.Add(ExtractSpawnedPlaceableName(serialized) ?? guid);
                    // Not re-created this time: the record stays in the file for the next load.
                    if (!onPlayer) instance.OrphanSpawnEntries.Add(element.Trim());
                }
            }

            if (applied > 0) SceneScan.InvalidateVolatile();

            ReportSpawnedPlaceableRestore(instance, applied, elements, carried, failedNames);

            done?.Invoke(applied);
        }

        // Logs how many placed decorations came back and which did not.
        private static void ReportSpawnedPlaceableRestore(SeamlessInteriorInstance instance, int applied, List<string> elements, int carried, List<string> failedNames)
        {
            // Logged unconditionally, since a silent shortfall of the player's furniture looks like vanished items; the carried count tells the two apart.
            ModLogger.Info($"[SPAWN-PLACEABLE-LOAD] {instance.Config.ResolvedInstanceId}: {applied}/{elements.Count} placed objects restored{(carried > 0 ? $" ({carried} in the player's backpack, skipped)." : ".")}");

            if (failedNames.Count > 0)
            {
                int shown = 0;
                foreach (var failedName in failedNames)
                {
                    if (shown++ >= 10) break;
                    ModLogger.Warning($"[SPAWN-PLACEABLE-LOAD] COULD NOT CREATE: '{failedName}'");
                }
                ModLogger.Warning($"[SPAWN-PLACEABLE-LOAD] {instance.Config.ResolvedInstanceId}: {failedNames.Count} objects in total could not be restored.");
            }
        }

        // Repairing the player's own objects: anything the file says should be standing but is found switched off is switched back on, and "hidden" means every renderer off, since LOD objects always have all but one off.
        private static bool IsFullyHidden(GameObject gameObject)
        {
            bool any = false;
            foreach (var renderer in InteriorScan.Renderers(gameObject))
            {
                if (renderer == null) continue;
                any = true;
                if (renderer.enabled) return false;
            }
            return any;
        }

        public static int RepairSpawnedPlaceables(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return 0;
            if (instance.SpawnedShouldBeActive.Count == 0) return 0;

            int repaired = 0;
            bool interiorOpen = instance.MasterInterior.activeSelf;

            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (!instance.SpawnedShouldBeActive.Contains(placeable.m_Guid)) continue;
                if (PlayerRefs.IsPlayerRoot(placeable.transform.root)) continue;

                // Picked up since the file was written: "should be active" describes where it stood, so a carried decoration is skipped (see CarriedDecorations.cs).
                if (CarriedDecorations.IsCarriedOutOfRoom(instance, placeable)) continue;

                // Switched on is not the same as visible: the hide pass also turned the renderers and colliders off, so they are turned back on too.
                bool wasOff = !placeable.gameObject.activeSelf;
                bool dark = interiorOpen && IsFullyHidden(placeable.gameObject);

                if (!wasOff && !dark) continue;

                if (wasOff) placeable.gameObject.SetActive(true);
                if (interiorOpen) Spawning.SetObjectVisualState(placeable.gameObject, true);

                // Whoever switched it off is tracking it; stop them doing it again.
                placeable.m_Invalidated = true;
                RemoveFromPlaceableManager(placeable);

                repaired++;
            }

            if (repaired > 0)
                ModLogger.Info($"[SPAWN-PLACEABLE-REPAIR] {instance.Config.ResolvedInstanceId}: {repaired} placed objects had been disabled/hidden from outside, re-enabled.");

            return repaired;
        }

        // Pulls the object's name out of a stored PlaceableSaveData, for log messages.
        private static string ExtractSpawnedPlaceableName(string serialized)
        {
            return ExtractEscapedField(serialized, "m_Name");
        }

        // True only while the mod is inside Placeable.FindOrCreateAndDeserialize for one
        // of the clone's own objects. See PreventPlaceableAutoRegisterPatch.
        public static bool IsCreatingClonePlaceable { get; private set; }

        // The game's own find-or-create, flagged so the mod's patches know the object is a clone's.
        private static Il2CppTLD.Placement.Placeable FindOrCreateClonePlaceable(string guid, Il2CppTLD.Placement.PlaceableSaveData data)
        {
            IsCreatingClonePlaceable = true;
            try { return Il2CppTLD.Placement.Placeable.FindOrCreateAndDeserialize(guid, data); }
            finally { IsCreatingClonePlaceable = false; }
        }

        private static void RemoveFromPlaceableManager(Il2CppTLD.Placement.Placeable placeable)
        {
            try { Il2CppTLD.Placement.PlaceableManager.Remove(placeable); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] Il2CppTLD.Placement.PlaceableManager.Remove failed", exception); }
        }

        // Shared by the normal restore and the pre-mod import: takes a PlaceableSaveData whose position is in clone-local space, moves it into the clone's world space and hands it to the game.
        private static GameObject ApplySpawnedPlaceable(Transform interiorTransform, string guid, string serializedLocal, out bool onPlayer)
        {
            onPlayer = false;
            try
            {
                var data = Il2Cpp.Utils.DeserializeObject<Il2CppTLD.Placement.PlaceableSaveData>(serializedLocal);
                if (data == null) return null;

                data.m_Position = interiorTransform.TransformPoint(data.m_Position);
                data.m_Rotation = interiorTransform.rotation * data.m_Rotation;

                Il2CppTLD.Placement.Placeable placeable = FindOrCreateClonePlaceable(guid, data);

                if (placeable == null || placeable.gameObject == null) return null;

                // Was this object out in the world a moment ago? Then the mod has just taken something that belonged to the region, which is logged.
                if (!placeable.transform.IsChildOf(interiorTransform) && !SeamlessInteriorsMod.IsUnderPlacementRoot(placeable.transform))
                {
                    ModLogger.Info($"[SPAWN-PLACEABLE] '{placeable.gameObject.name}' was taken from outside the clone (parent='{(placeable.transform.parent != null ? placeable.transform.parent.name : "ROOT")}').");
                }

                // Narrow on purpose: only refuse an object the player is actually holding, since the general inventory test also treats DontDestroyOnLoad as the player's.
                if (PlayerRefs.IsPlayerRoot(placeable.transform.root)) { onPlayer = true; return null; }

                // Under the clone, so it hides and shows with the building.
                if (!placeable.transform.IsChildOf(interiorTransform))
                    placeable.transform.SetParent(interiorTransform, true);

                // Take it back off the game's books: the object is unregistered and invalidated like the clone's template placeables, so the game's scene restore does not switch it off from its own records.
                placeable.m_Invalidated = true;
                try { Il2CppTLD.Placement.PlaceableManager.Remove(placeable); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] Il2CppTLD.Placement.PlaceableManager.Remove failed", exception); }

                return placeable.gameObject;
            }
            catch (System.Exception exception)
            {
                if (ModLogger.IsVerbose)
                    ModLogger.ErrorOnce($"[SPAWN-PLACEABLE] '{guid}' could not be applied", exception);
                return null;
            }
        }

        // Shared writer for the "moved placeable" paths above.
        private static void AppendPlaceableEntry(Il2CppTLD.Placement.Placeable placeable, Transform interiorTransform,
                                                 List<string> entries, HashSet<string> savedGuids,
                                                 List<Il2Cpp.Container> movedContainers = null)
        {
            Vector3 relativePosition = interiorTransform.InverseTransformPoint(placeable.transform.position);
            Quaternion relativeRotation = Quaternion.Inverse(interiorTransform.rotation) * placeable.transform.rotation;
            Vector3 localScale = placeable.transform.localScale;
            bool active = placeable.gameObject.activeSelf;

            entries.Add($"{{\"g\":\"{placeable.m_Guid}\",\"px\":{relativePosition.x:R},\"py\":{relativePosition.y:R},\"pz\":{relativePosition.z:R},\"rx\":{relativeRotation.x:R},\"ry\":{relativeRotation.y:R},\"rz\":{relativeRotation.z:R},\"rw\":{relativeRotation.w:R},\"sx\":{localScale.x:R},\"sy\":{localScale.y:R},\"sz\":{localScale.z:R},\"a\":{(active ? "true" : "false")}}}");
            savedGuids.Add(placeable.m_Guid);

            // A moved trunk sits under the game's placement root; its contents are saved with the building's.
            if (movedContainers != null)
                foreach (var container in placeable.GetComponentsInChildren<Il2Cpp.Container>(true))
                    if (container != null) movedContainers.Add(container);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[PLACEABLE-SAVE] MOVED object: guid={placeable.m_Guid} parent={placeable.transform.parent?.name ?? "ROOT"} relPos={relativePosition}");
        }

        // A parsed record back in the file's own format.
        private static string PlaceableRecordJson(PlaceableEntry entry)
        {
            Vector3 position = entry.position;
            Quaternion rotation = entry.rotation;
            Vector3 scale = entry.scale;
            return $"{{\"g\":\"{entry.guid}\",\"px\":{position.x:R},\"py\":{position.y:R},\"pz\":{position.z:R},\"rx\":{rotation.x:R},\"ry\":{rotation.y:R},\"rz\":{rotation.z:R},\"rw\":{rotation.w:R},\"sx\":{scale.x:R},\"sy\":{scale.y:R},\"sz\":{scale.z:R},\"a\":{(entry.active ? "true" : "false")}}}";
        }

        // Applies the saved placeable positions back onto the freshly built clone (static, since the hydration coroutine also calls it).
        internal static void RestorePlaceablePositions(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;
            instance.WaitingMoves.Clear();
            RememberOwnPlaceableGuids(instance);

            string path = GetPlaceableEntryName(instance);
            if (path == null || !SaveStore.Exists(path))
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[PLACEABLE-LOAD] {instance.Config.InteriorSceneBaseName} save file not found, skipping.");
                return;
            }

            Dictionary<string, PlaceableEntry> guidToPlacement = ReadPlaceableRecords(path);

            // Files from before stable guids hold the old random ones: those objects are kept, not switched off.
            bool stableFile = guidToPlacement.Remove(SeamlessInteriorsMod.StableGuidMarker);
            // Already standing, rebuilt from its placed record.
            foreach (string replaced in instance.ReplacedPlacedGuids) guidToPlacement.Remove(replaced);

            Transform interiorTransform = instance.MasterInterior.transform;
            var placeables = InteriorScan.Placeables(instance.MasterInterior);
            var bestByGuid = BestPlaceablePerGuid(placeables);
            RememberRoomPlaceableGuids(instance, placeables);
            int restoredCount = 0;
            int changedCount = 0;
            int protectedSpawned = 0;
            int protectedUnstable = 0;
            int carriedHidden = 0;
            var restoredGuids = new HashSet<string>();

            RestoreRoomPlaceables(placeables, guidToPlacement, instance, ref protectedSpawned, stableFile, ref protectedUnstable, ref carriedHidden, restoredGuids, bestByGuid, interiorTransform, ref restoredCount, ref changedCount);

            RestoreMovedPlaceables(instance, guidToPlacement, restoredGuids, interiorTransform, ref restoredCount, ref changedCount);

            // Not found anywhere: it may sit in a building whose room is not built yet (taken from there, put down here).
            foreach (var pair in guidToPlacement)
                if (!restoredGuids.Contains(pair.Key))
                    instance.WaitingMoves[pair.Key] = pair.Value;

            if (protectedUnstable > 0)
                ModLogger.Info($"[PLACEABLE-LOAD] {instance.Config.ResolvedInstanceId}: {protectedUnstable} objects whose guid did not match an older save were kept switched on.");

            if (ModLogger.IsVerbose || protectedSpawned > 0 || carriedHidden > 0)
                ModLogger.Info($"[PLACEABLE-LOAD] {instance.Config.InteriorSceneBaseName}: {restoredCount}/{guidToPlacement.Count} Placeables restored ({changedCount} changed, {protectedSpawned} placed objects protected from being disabled, {carriedHidden} objects hidden because they are in the player's backpack).");
        }

        // The saved placeable records of the entry, by guid.
        private static Dictionary<string, PlaceableEntry> ReadPlaceableRecords(string path)
        {
            string json = SaveStore.Read(path);
            var guidToPlacement = new Dictionary<string, PlaceableEntry>();
            int index = 0;
            while (index < json.Length)
            {
                int start = json.IndexOf('{', index);
                if (start < 0) break;
                int end = json.IndexOf('}', start);
                if (end < 0) break;

                string block = json.Substring(start + 1, end - start - 1);
                index = end + 1;

                var entry = ParseEntry(block);
                if (entry != null && !string.IsNullOrEmpty(entry.guid))
                    guidToPlacement[entry.guid] = entry;
            }
            return guidToPlacement;
        }

        // Places the room's own furniture and switches off what was taken away.
        private static void RestoreRoomPlaceables(Il2CppTLD.Placement.Placeable[] placeables, Dictionary<string, PlaceableEntry> guidToPlacement, SeamlessInteriorInstance instance, ref int protectedSpawned, bool stableFile, ref int protectedUnstable, ref int carriedHidden, HashSet<string> restoredGuids, Dictionary<string, Il2CppTLD.Placement.Placeable> bestByGuid, Transform interiorTransform, ref int restoredCount, ref int changedCount)
        {
            foreach (var placeable in placeables)
            {
                if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;

                if (!guidToPlacement.ContainsKey(placeable.m_Guid))
                {
                    // Carried over from this building into another one whose room was restored first.
                    if (TryHandOverWaitingMove(instance, placeable)) continue;

                    // A spawned object is never switched off here: the rule below is about the scene template's own furniture, and a spawned object may carry a guid the other file never saw.
                    if (IsSpawnedPlaceable(instance, placeable))
                    {
                        protectedSpawned++;
                        continue;
                    }

                    if (!stableFile && SeamlessInteriorsMod.HasStableGuid(placeable))
                    {
                        protectedUnstable++;
                        continue;
                    }

                    // An object missing from the save file was taken into the inventory or destroyed, so it is switched off to avoid duplicating the inventory copy.
                    placeable.gameObject.SetActive(false);
#if SI_MULTIPLAYER
                    SharedLoot.s_FurnitureTakenFromRooms.Add(placeable.gameObject.GetInstanceID());
#endif
                    continue;
                }

                // In the backpack since the file was written: restoring the record would stand a second copy in the building, so it is treated like the "missing from the file" branch (see CarriedDecorations.cs).
                if (CarriedDecorations.IsCarriedOutOfRoom(instance, placeable))
                {
                    placeable.gameObject.SetActive(false);
#if SI_MULTIPLAYER
                    SharedLoot.s_FurnitureTakenFromRooms.Add(placeable.gameObject.GetInstanceID());
#endif
                    carriedHidden++;

                    // Dealt with: the "moved objects" pass must be told, otherwise it would ask the placement registry about a clone placeable, which the registry has been told to forget.
                    restoredGuids.Add(placeable.m_Guid);
                    continue;
                }

                // A hidden twin with the same guid keeps its own state; the record belongs to one copy.
                if (bestByGuid[placeable.m_Guid] != placeable) continue;

                var entry = guidToPlacement[placeable.m_Guid];

                Vector3 targetWorldPosition = interiorTransform.TransformPoint(entry.position);
                Quaternion targetWorldRotation = interiorTransform.rotation * entry.rotation;

                Vector3 oldWorldPosition = placeable.transform.position;
                float distance = Vector3.Distance(oldWorldPosition, targetWorldPosition);

                placeable.transform.position = targetWorldPosition;
                placeable.transform.rotation = targetWorldRotation;
                // Zero means "no scale recorded" - never shrink an object to nothing.
                if (entry.scale.sqrMagnitude > 1e-8f) placeable.transform.localScale = entry.scale;
                placeable.gameObject.SetActive(entry.active);
                placeable.m_Invalidated = false;

                restoredCount++;
                restoredGuids.Add(placeable.m_Guid);
                if (distance > 0.05f)
                {
                    changedCount++;
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[PLACEABLE-LOAD] CHANGED guid={placeable.m_Guid} dist={distance:F3} newWorldPos={targetWorldPosition}");
                }
            }
        }

        // Brings back furniture recorded here that now sits outside the room.
        private static void RestoreMovedPlaceables(SeamlessInteriorInstance instance, Dictionary<string, PlaceableEntry> guidToPlacement, HashSet<string> restoredGuids, Transform interiorTransform, ref int restoredCount, ref int changedCount)
        {
            // Moved objects: placeables inside the bounds at save time that are not children of the clone (such as carried furniture) must be searched for scene-wide.
            if (HasRecordAnotherHouseCouldHold(instance, guidToPlacement, restoredGuids))
            {
                long searchStart = PerfProbe.Begin();
                var allPlaceables = SceneScan.PlaceablesAll();
                PerfProbe.Step("moved-furniture-scene-search", searchStart);
                foreach (var placeable in allPlaceables)
                {
                    if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                    if (restoredGuids.Contains(placeable.m_Guid)) continue;
                    if (!guidToPlacement.ContainsKey(placeable.m_Guid)) continue;

                    // NEVER touch objects on the player, in their hands or in their inventory.
                    if (SeamlessInteriorsMod.IsPlayerOrInventory(placeable.transform)) continue;

                    // A kept house template holds the same guids; its furniture is not the one that was moved.
                    if (IsUnderPristineTemplate(placeable.transform)) continue;

                    if (IsKeptByAnotherBuilding(instance, placeable, guidToPlacement[placeable.m_Guid])) continue;

                    // Files written before shells were excluded may still claim shell decorations.
                    if (Spawning.IsOnExteriorShell(placeable.transform)) continue;

                    var entry = guidToPlacement[placeable.m_Guid];

                    Vector3 targetWorldPosition = interiorTransform.TransformPoint(entry.position);
                    Quaternion targetWorldRotation = interiorTransform.rotation * entry.rotation;

                    Vector3 oldWorldPosition = placeable.transform.position;
                    float distance = Vector3.Distance(oldWorldPosition, targetWorldPosition);

                    // Still a child of the building it was taken from: it must follow this one's visibility now.
                    if (!placeable.transform.IsChildOf(interiorTransform) && InteriorRegistry.IsUnderAnyMasterInterior(placeable.transform))
                        placeable.transform.SetParent(interiorTransform, true);

                    placeable.transform.position = targetWorldPosition;
                    placeable.transform.rotation = targetWorldRotation;
                    // Zero means "no scale recorded" - never shrink an object to nothing.
                    if (entry.scale.sqrMagnitude > 1e-8f) placeable.transform.localScale = entry.scale;
                    placeable.gameObject.SetActive(entry.active);
                    placeable.m_Invalidated = false;

                    restoredCount++;
                    restoredGuids.Add(placeable.m_Guid);
                    if (distance > 0.05f)
                    {
                        changedCount++;
                        if (ModLogger.IsVerbose)
                            ModLogger.Info($"[PLACEABLE-LOAD] MOVED-RESTORED guid={placeable.m_Guid} dist={distance:F3} newWorldPos={targetWorldPosition}");
                    }
                }
            }
        }

        // The scene search takes nothing under a guid of this house's own type, so it runs only when another guid is still missing.
        private static bool HasRecordAnotherHouseCouldHold(SeamlessInteriorInstance instance, Dictionary<string, PlaceableEntry> records, HashSet<string> restoredGuids)
        {
            foreach (string guid in records.Keys)
                if (!restoredGuids.Contains(guid) && !IsOfOwnHouseType(instance, guid)) return true;
            return false;
        }

        // A hidden record never takes anything, and houses of one type share guids, so a building keeps what it still lists.
        private static bool IsKeptByAnotherBuilding(SeamlessInteriorInstance instance, Il2CppTLD.Placement.Placeable placeable, PlaceableEntry wanted)
        {
            if (IsOfOwnHouseType(instance, placeable.m_Guid)) return true;
            foreach (var other in InteriorRegistry.ActiveInteriors.Values)
            {
                if (other == null || other == instance || other.MasterInterior == null) continue;
                if (placeable.transform.IsChildOf(other.MasterInterior.transform))
                    return !wanted.active || StillStandsIn(other, placeable.m_Guid);
            }
            return false;
        }

        // Furniture of the room's own house type is never fetched from elsewhere: some of it gets its guid only after the records are read.
        internal static bool IsOfOwnHouseType(SeamlessInteriorInstance instance, string guid)
        {
            return OnDemandBuild.HouseTypeHoldsPlaceable(instance.Config.InteriorSceneBaseName, guid);
        }

        // A building with no saved file has had nothing taken from it.
        private static bool StillStandsIn(SeamlessInteriorInstance building, string guid)
        {
            string path = GetPlaceableEntryName(building);
            if (path == null || !SaveStore.Exists(path)) return true;

            string json = SaveStore.Read(path);
            int start = json.IndexOf("\"g\":\"" + guid + "\"", System.StringComparison.Ordinal);
            if (start < 0) return false;
            int end = json.IndexOf('}', start);
            return end > start && json.IndexOf("\"a\":true", start, end - start, System.StringComparison.Ordinal) >= 0;
        }

        private static bool IsUnderPristineTemplate(Transform candidate)
        {
            foreach (var template in Environment.s_PristineTemplates.Values)
                if (template != null && candidate.IsChildOf(template.transform)) return true;
            return false;
        }

        // A room just built holds objects that another, already restored room is waiting for: hand them over now,
        // not when this room's content is loaded (which waits until the player comes near).
        internal static void ClaimWaitingMoves(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null || !IsAnyRoomWaitingForMoves()) return;
            RememberOwnPlaceableGuids(instance);
            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
                if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid)) TryHandOverWaitingMove(instance, placeable);
        }

        // Gives an object of the source building to the room whose file is waiting for it.
        private static bool TryHandOverWaitingMove(SeamlessInteriorInstance source, Il2CppTLD.Placement.Placeable placeable)
        {
            foreach (var target in InteriorRegistry.ActiveInteriors.Values)
            {
                if (target == null || target == source || target.MasterInterior == null) continue;
                PlaceableEntry entry;
                if (!target.WaitingMoves.TryGetValue(placeable.m_Guid, out entry)) continue;
                if (!entry.active || IsOfOwnHouseType(target, placeable.m_Guid) || StillStandsIn(source, placeable.m_Guid)) continue;
                target.WaitingMoves.Remove(placeable.m_Guid);
                MoveIntoInstance(target, placeable, entry);
                return true;
            }
            return false;
        }

        private static bool IsAnyRoomWaitingForMoves()
        {
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
                if (instance != null && instance.WaitingMoves.Count > 0) return true;
            return false;
        }

        // The contents of a trunk that arrived after its room's containers were restored, from the records carried forward.
        private static void RestoreArrivedContainers(SeamlessInteriorInstance target, Il2CppTLD.Placement.Placeable placeable)
        {
            Transform roomTransform = target.MasterInterior.transform;
            foreach (var container in placeable.GetComponentsInChildren<Il2Cpp.Container>(true))
            {
                if (container == null) continue;
                Vector3 localPosition = roomTransform.InverseTransformPoint(container.transform.position);
                for (int index = 0; index < target.OrphanContainerEntries.Count; index++)
                {
                    var records = ParseContainerFile("[" + target.OrphanContainerEntries[index] + "]");
                    if (records.Count != 1 || !records[0].hasPosition) continue;
                    if ((records[0].position - localPosition).sqrMagnitude > CONTAINER_RESTORE_RADIUS * CONTAINER_RESTORE_RADIUS) continue;

                    try
                    {
                        container.Deserialize(records[0].data, new Il2CppSystem.Collections.Generic.List<Il2Cpp.GearItem>());
                        target.OrphanContainerEntries.RemoveAt(index);
                    }
                    catch (System.Exception exception)
                    {
                        ModLogger.ErrorOnce($"[CONTAINER-LOAD] {target.Config.ResolvedInstanceId}: the contents of a moved '{container.gameObject.name}' could not be restored", exception);
                    }
                    break;
                }
            }
        }

        // The object was found late, inside the building it was taken from: it goes to the room it was put down in.
        private static void MoveIntoInstance(SeamlessInteriorInstance target, Il2CppTLD.Placement.Placeable placeable, PlaceableEntry entry)
        {
            Transform transform = target.MasterInterior.transform;
            placeable.transform.SetParent(transform, true);
            placeable.transform.position = transform.TransformPoint(entry.position);
            placeable.transform.rotation = transform.rotation * entry.rotation;
            if (entry.scale.sqrMagnitude > 1e-8f) placeable.transform.localScale = entry.scale;
            placeable.gameObject.SetActive(entry.active);
            placeable.m_Invalidated = false;
            BindForeignPlaceable(target, placeable);
            RestoreArrivedContainers(target, placeable);

            if (entry.active && target.MasterInterior.activeSelf)
            {
                Spawning.SetObjectVisualState(placeable.gameObject, true);
                target.BoxSectorsSynced = false;
                BoxSectors.SyncBoxSectors(target);
            }

            ModLogger.Info($"[PLACEABLE-LOAD] {target.Config.ResolvedInstanceId}: '{placeable.gameObject.name}' was taken from another building and put down here; moved over.");
        }

        // Minimal reader for one placeable record. The mod writes these files itself, so a
        // full JSON library is not worth pulling in.
        internal static PlaceableEntry ParseEntry(string block)
        {
            try
            {
                var placeableEntry = new PlaceableEntry();
                placeableEntry.guid = ExtractString(block, "\"g\":\"", "\"");
                placeableEntry.position = new Vector3(
                    ExtractFloat(block, "\"px\":"),
                    ExtractFloat(block, "\"py\":"),
                    ExtractFloat(block, "\"pz\":"));
                placeableEntry.rotation = new Quaternion(
                    ExtractFloat(block, "\"rx\":"),
                    ExtractFloat(block, "\"ry\":"),
                    ExtractFloat(block, "\"rz\":"),
                    ExtractFloat(block, "\"rw\":"));
                placeableEntry.scale = new Vector3(
                    ExtractFloat(block, "\"sx\":"),
                    ExtractFloat(block, "\"sy\":"),
                    ExtractFloat(block, "\"sz\":"));
                string activeText = ExtractString(block, "\"a\":", "}");
                if (activeText == null) activeText = ExtractString(block, "\"a\":", ",");
                placeableEntry.active = activeText != null && activeText.Trim().StartsWith("true");
                return placeableEntry;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] ParseEntry failed", exception); return null; }
        }

        internal static string ExtractString(string source, string prefix, string suffix)
        {
            int index = source.IndexOf(prefix);
            if (index < 0) return null;
            index += prefix.Length;
            int innerIndex = source.IndexOf(suffix, index);
            if (innerIndex < 0) return source.Substring(index).Trim();
            return source.Substring(index, innerIndex - index).Trim();
        }

        // Reads the number following prefix, accepting exponent notation (the ":R" format
        // can produce values like 1E-07).
        internal static float ExtractFloat(string source, string prefix)
        {
            int index = source.IndexOf(prefix);
            if (index < 0) return 0f;
            index += prefix.Length;
            int innerIndex = index;
            while (innerIndex < source.Length && (char.IsDigit(source[innerIndex]) || source[innerIndex] == '.' || source[innerIndex] == '-' || source[innerIndex] == 'E' || source[innerIndex] == 'e' || source[innerIndex] == '+'))
                innerIndex++;
            string otherValue = source.Substring(index, innerIndex - index);
            if (float.TryParse(otherValue, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float result))
                return result;
            return 0f;
        }

        internal static void RestoreSceneSaveData(SeamlessInteriorInstance instance)
        {
            string currentSaveName = SaveGameSystem.m_CurrentSaveName;
            if (!string.IsNullOrEmpty(currentSaveName))
            {
                // Always: a building with no saved fires is marked restored too, so its fire file starts being written.
                RequestFireRestore();
                // LoadSceneDataAdditive was removed: gear, container and placeable data now come entirely from JSON, and fire data is handled by FireManagerStealerPatch.
            }
        }

        // Fires in clone scenes across a save/load: only one restore may be in flight, because the shared blob is consumed by the restore.
        private static bool s_FireRestorePending = false;

        // Cap on the wait below, a little longer than TryBatchUpdateEnvironment's own 30 seconds, so a stalled load still restores the fires of what was built.
        private const float FIRE_RESTORE_MAXIMUM_WAIT = 35f;

        private static void RequestFireRestore()
        {
            if (s_FireRestorePending) return;

            s_FireRestorePending = true;
            MelonCoroutines.Start(DelayedFireRestore());
        }

        private const float FIRE_RESTORE_POLL_SECONDS = 0.25f;

        // Re-applies the saved fires: buildings near the player as soon as they are built, the far ones once the region is done.
        private static IEnumerator DelayedFireRestore()
        {
            // The game's records stay after the last pass: a building built later in the session falls back on them too.
            float waited = 0f;
            while (true)
            {
                bool regionBuilt = Safehouse.AreAllInstancesReady() && !Safehouse.IsAnyCloningActive();
                bool lastPass = regionBuilt || waited >= FIRE_RESTORE_MAXIMUM_WAIT;
                if (lastPass || HasNearbyBuildingAwaitingFires())
                {
                    // A couple of frames, so the newest building's fire objects have finished waking up.
                    yield return null;
                    yield return null;
                    yield return RestoreFiresOfBuiltBuildings(waited);
                }
                if (lastPass) break;

                yield return new WaitForSeconds(FIRE_RESTORE_POLL_SECONDS);
                waited += FIRE_RESTORE_POLL_SECONDS;
            }

            s_FireRestorePending = false;
        }

        // A built building near the player whose fires still carry the template's state instead of the saved one.
        private static bool HasNearbyBuildingAwaitingFires()
        {
            Vector3 playerPosition;
            if (!SeamlessInteriorsMod.TryGetPlacedPlayerPosition(out playerPosition)) return false;
            string region = VanillaView.ReadReal(() => GameManager.m_ActiveScene);
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.FiresRestored || !SeamlessInteriorsMod.IsBuiltForPlay(instance)) continue;
                if (!string.IsNullOrEmpty(region) && instance.Config.ExteriorSceneName != region) continue;
                if (instance.DistanceFrom(playerPosition) <= Safehouse.NEARBY_BUILDING_RANGE) return true;
            }
            return false;
        }

        private static IEnumerator RestoreFiresOfBuiltBuildings(float waited)
        {
            string blob = FireManagerStealerPatch.s_StolenFireData;
            int registered = RegisterCloneFiresWithManager();

            yield return null;
            yield return null;

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[FIRE-RESTORE] Waited {waited:F2}s, {registered} clone fire objects registered with FireManager, applying fire data.");

            // Diagnostics (verbose only, see SeamlessInteriorsMod.FireDiagnostics.cs).
            if (!string.IsNullOrEmpty(blob)) FireDiagnostics.DumpFireBlob(blob, "load");
            FireDiagnostics.DumpFireState("before-load");

            // No second FireManager.Deserialize: it skips fires in switched-off hierarchies and re-creates fires with new guids; instead the same per-fire restore is applied to the fires this mod owns, matched by guid, and PruneDuplicateFires clears old duplicates.
            if (RestoreAllCloneFireStates(blob) == 0) yield break;
            PruneDuplicateFires();

            // The same fires, straight after. Compared with the dump above this says
            // whether the restore actually reached them.
            FireDiagnostics.DumpFireState("after-load");

            // A pruned duplicate is a destroyed object, so the closed-clone time lists may hold a reference to one (see FrozenTime.cs).
            FrozenTime.InvalidateClosedInteriorTimeCaches();
        }

        // Every built building's fires, from its own fire file, else the region's kept records, else the game's save; each is then marked restored.
        // Returns how many buildings were handled.
        private static int RestoreAllCloneFireStates(string blob)
        {
            // Only the loaded region's buildings: a clone kept for another region has live fires of its own.
            string region = VanillaView.ReadReal(() => GameManager.m_ActiveScene);
            FireFiles.KeepRegionFireFallback(region, blob);

            Dictionary<string, string> blobRecords = FireFiles.ReadRegionFireFallback(region);
            if (blobRecords == null && !string.IsNullOrEmpty(blob))
            {
                try { blobRecords = ParseBurningFireRecords(blob); }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[FIRE-RESTORE] Fire records could not be parsed", exception); }
            }

            int restored = 0, fromFiles = 0, fromGameSave = 0, opened = 0, handled = 0;
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null || !SeamlessInteriorsMod.IsBuiltForPlay(instance)) continue;
                if (!string.IsNullOrEmpty(region) && instance.Config.ExteriorSceneName != region) continue;
                // Restored once per build: applied again later it would relight a fire put out since the save.
                if (instance.FiresRestored) continue;

                Dictionary<string, string> records = FireFiles.ReadBurningFireRecords(instance);
                if (records != null) fromFiles++;
                else if (blobRecords != null) { records = blobRecords; fromGameSave++; }

                if (records != null && records.Count > 0)
                {
                    bool openedNow;
                    restored += RestoreCloneFireStates(records, instance, out openedNow);
                    if (openedNow) opened++;
                }
                instance.FiresRestored = true;
                handled++;
            }

            if (handled > 0)
                ModLogger.Info($"[FIRE-RESTORE] {restored} fires in closed buildings restored ({opened} buildings were opened for one frame to do it; {fromFiles} buildings read their own fire file, {fromGameSave} the game's save).");
            return handled;
        }

        // Fires stacked on top of each other: fires within a few centimetres are copies, and only unlit, unowned copies that are not the keeper may be removed.
        private const float DUPLICATE_FIRE_RADIUS = 0.05f;

        private static int PruneDuplicateFires()
        {
            var managerFires = VanillaView.RealFires();
            if (managerFires == null || managerFires.Count < 2) return 0;

            var live = new List<Il2Cpp.Fire>(managerFires.Count);
            try
            {
                foreach (var fire in managerFires)
                    if (fire != null && fire.gameObject != null) live.Add(fire);
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[FIRE-DEDUP] The fire list could not be read", exception);
                return 0;
            }

            float squaredRadius = DUPLICATE_FIRE_RADIUS * DUPLICATE_FIRE_RADIUS;
            var claimed = new bool[live.Count];
            var group = new List<Il2Cpp.Fire>();
            int removed = 0;

            for (int index = 0; index < live.Count; index++)
            {
                if (claimed[index]) continue;
                claimed[index] = true;

                group.Clear();
                group.Add(live[index]);

                Vector3 anchor = live[index].transform.position;
                for (int innerIndex = index + 1; innerIndex < live.Count; innerIndex++)
                {
                    if (claimed[innerIndex]) continue;
                    if ((live[innerIndex].transform.position - anchor).sqrMagnitude > squaredRadius) continue;

                    claimed[innerIndex] = true;
                    group.Add(live[innerIndex]);
                }

                if (group.Count < 2) continue;

                int keeper = ChooseFireToKeep(group);

                for (int deepIndex = 0; deepIndex < group.Count; deepIndex++)
                {
                    if (deepIndex == keeper) continue;

                    Il2Cpp.Fire dup = group[deepIndex];
                    if (dup == null || dup.gameObject == null) continue;

                    if (FrozenTime.IsFireStillAlive(dup)) continue;                       // in use
                    if (InteriorRegistry.FindInstanceOwning(dup.transform) != null) continue;   // clone's own

                    string name = "?", parent = "ROOT";
                    try { name = dup.gameObject.name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] dup.gameObject.name failed", exception); }
                    try { if (dup.transform.parent != null) parent = dup.transform.parent.name; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] dup.transform.parent.name failed", exception); }

                    try
                    {
                        Il2Cpp.FireManager.RemoveFire(dup);
                        UnityEngine.Object.Destroy(dup.gameObject);
                        removed++;

                        ModLogger.Info($"[FIRE-DEDUP] Duplicate fire deleted: '{name}' parent={parent} pos=({anchor.x:F2},{anchor.y:F2},{anchor.z:F2})");
                    }
                    catch (System.Exception exception)
                    {
                        ModLogger.ErrorOnce($"[FIRE-DEDUP] '{name}' could not be deleted", exception);
                    }
                }
            }

            if (removed > 0)
                ModLogger.Info($"[FIRE-DEDUP] {removed} overlapping duplicate fires cleaned up, {VanillaView.RealFires().Count} fires left in FireManager.");

            return removed;
        }

        // The most "real" member of a stack: one that is alight, then one the mod owns, then one attached to a stove or campfire, then anything with a parent; a tie keeps the first.
        private static int ChooseFireToKeep(List<Il2Cpp.Fire> group)
        {
            int best = 0;
            int bestScore = -1;

            for (int index = 0; index < group.Count; index++)
            {
                Il2Cpp.Fire fire = group[index];
                if (fire == null || fire.gameObject == null) continue;

                int score = 0;
                try { if (FrozenTime.IsFireStillAlive(fire)) score += 8; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] IsFireStillAlive failed", exception); }
                try { if (InteriorRegistry.FindInstanceOwning(fire.transform) != null) score += 4; } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] FindInstanceOwning failed", exception); }

                try
                {
                    Transform transform = fire.transform.parent;
                    if (transform != null)
                    {
                        score += 1;
                        if (transform.GetComponentInParent<Il2Cpp.WoodStove>() != null
                            || transform.GetComponentInParent<Il2Cpp.Campfire>() != null) score += 2;
                    }
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] Scoring a fire failed", exception); }

                if (score > bestScore) { bestScore = score; best = index; }
            }

            return best;
        }

        // The same from a fire blob in the game's own format (a pre-mod save's region fires).
        internal static int RestoreCloneFireStates(string blob, SeamlessInteriorInstance instance)
        {
            if (string.IsNullOrEmpty(blob)) return 0;

            Dictionary<string, string> burning;
            try { burning = ParseBurningFireRecords(blob); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[FIRE-RESTORE] Fire records could not be parsed", exception);
                return 0;
            }

            bool opened;
            return RestoreCloneFireStates(burning, instance, out opened);
        }

        private static bool TryApplyFireRecord(Il2Cpp.Fire fire, string record)
        {
            try
            {
                fire.Deserialize(record);
                return true;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[FIRE-RESTORE] The state of '{fire.gameObject.name}' could not be applied", exception);
                return false;
            }
        }

        private static void LogRelitFire(Il2Cpp.Fire fire, Vector3 position)
        {
            bool lit = false; float life = 0f;
            try { lit = fire.IsBurning(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] fire.IsBurning failed", exception); }
            try { life = fire.GetRemainingLifeTimeSeconds(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] fire.GetRemainingLifeTimeSeconds failed", exception); }

            ModLogger.Info($"[FIRE-RESTORE] '{fire.gameObject.name}' relit: burning={lit} remainingLife={life:F1}s pos=({position.x:F2},{position.y:F2},{position.z:F2})");
        }

        // Applying the saved fire state to one building's fires: records are matched to clone fires by guid and the game's own per-fire Fire.Deserialize is applied, only to fires the save says should be burning and are not.
        private static int RestoreCloneFireStates(Dictionary<string, string> burning, SeamlessInteriorInstance instance, out bool opened)
        {
            opened = false;
            if (burning == null || burning.Count == 0 || instance == null || instance.MasterInterior == null) return 0;

            // Which fires actually need putting back.
            var work = new List<KeyValuePair<Il2Cpp.Fire, string>>();
            foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
            {
                if (fire == null || fire.gameObject == null) continue;

                string key = GetFireKey(fire);
                if (string.IsNullOrEmpty(key)) continue;

                string record;
                if (!burning.TryGetValue(key, out record)) continue;

                bool alreadyLit = false;
                try { alreadyLit = fire.IsBurning(); } catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] fire.IsBurning failed", exception); }
                if (alreadyLit) continue;

                work.Add(new KeyValuePair<Il2Cpp.Fire, string>(fire, record));
            }

            if (work.Count == 0) return 0;

            int restored = 0;

            // A closed building is opened only for the few statements below, with no yield before it is shut again, so Unity draws nothing of it.
            var toOpen = new List<GameObject>();
            if (!instance.MasterInterior.activeSelf) toOpen.Add(instance.MasterInterior);
            opened = toOpen.Count > 0;
            foreach (var gameObject in toOpen)
                if (gameObject != null) gameObject.SetActive(true);

            try
            {
                foreach (var entry in work)
                {
                    Il2Cpp.Fire fire = entry.Key;
                    if (fire == null || fire.gameObject == null) continue;

                    // The clone owns the position, the save owns the state: the fire's transform is put back where the clone had it.
                    Vector3 position = fire.transform.position;
                    Quaternion rotation = fire.transform.rotation;

                    if (!TryApplyFireRecord(fire, entry.Value)) continue;
                    restored++;

                    fire.transform.position = position;
                    fire.transform.rotation = rotation;

                    if (ModLogger.IsVerbose) LogRelitFire(fire, position);
                }
            }
            finally
            {
                foreach (var gameObject in toOpen)
                    if (gameObject != null) gameObject.SetActive(false);
            }

            return restored;
        }

        // How a fire is addressed in the save: the record's m_Guid, or PDID on a clone; both are accepted.
        internal static string GetFireKey(Il2Cpp.Fire fire)
        {
            try
            {
                var objectGuid = fire.GetComponent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) objectGuid = fire.GetComponentInParent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) return null;

                string modGuid = SeamlessInteriorsMod.ModGuid(objectGuid);
                if (!string.IsNullOrEmpty(modGuid)) return modGuid;
                return objectGuid.PDID;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] GetFireKey failed", exception); return null; }
        }

        internal const string FIRE_REC_PAYLOAD = "\"m_SearializedFire\":\"";
        internal const string FIRE_REC_GUID = "\",\"m_Guid\":\"";

        // The blob is one record after another ("m_SearializedFire":"<escaped json>","m_Guid":"<guid>") and the separator cannot occur inside the escaped payload, so pairs can be lifted out without a JSON parser.
        internal static Dictionary<string, string> ParseBurningFireRecords(string blob)
        {
            var result = new Dictionary<string, string>();

            int index = 0;
            while (true)
            {
                int start = blob.IndexOf(FIRE_REC_PAYLOAD, index, System.StringComparison.Ordinal);
                if (start < 0) break;
                start += FIRE_REC_PAYLOAD.Length;

                int end = blob.IndexOf(FIRE_REC_GUID, start, System.StringComparison.Ordinal);
                if (end < 0) break;

                int guidStart = end + FIRE_REC_GUID.Length;
                int guidEnd = blob.IndexOf('"', guidStart);
                if (guidEnd < 0) break;

                index = guidEnd + 1;

                string guid = blob.Substring(guidStart, guidEnd - guidStart);
                if (string.IsNullOrEmpty(guid)) continue;

                string payload = JsonUnescape(blob.Substring(start, end - start));
                if (!RecordSaysBurning(payload)) continue;

                result[guid] = payload;
            }

            return result;
        }

        // FireState: Off=0, Starting_*=1..5, FullBurn=6, Blownout=7. A record with no state
        // at all is a fire that was never lit - the scene template already has it that way.
        private static bool RecordSaysBurning(string payload)
        {
            string state = ExtractString(payload, "\"m_FireStateProxy\":\"", "\"");
            if (string.IsNullOrEmpty(state)) return false;

            return state != "Off" && state != "Blownout";
        }

        private static string JsonUnescape(string text)
        {
            if (text.IndexOf('\\') < 0) return text;

            var builder = new System.Text.StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (character != '\\' || index + 1 >= text.Length) { builder.Append(character); continue; }

                char next = text[++index];
                switch (next)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    default: builder.Append('\\').Append(next); break;
                }
            }
            return builder.ToString();
        }

        // FireManager only knows fires registered with it and Serialize walks only that list, so a clone fire missing from it would be absent from the next save.
        public static int RegisterCloneFiresWithManager()
        {
            int added = 0;

            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;

                // includeInactive: a closed clone is switched off, and its stove still has
                // to be in the list.
                var allFires = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true);
                foreach (var fire in allFires)
                    if (fire != null && !VanillaView.RealFires().Contains(fire)) { Il2Cpp.FireManager.AddFire(fire); added++; }

                var allWoodStoves = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.WoodStove>(true);
                foreach (var woodStove in allWoodStoves)
                    if (woodStove != null && !VanillaView.RealWoodStoves().Contains(woodStove)) { Il2Cpp.FireManager.AddWoodStove(woodStove); added++; }

                var allCampfires = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Campfire>(true);
                foreach (var campfire in allCampfires)
                    if (campfire != null && !VanillaView.RealCampfires().Contains(campfire)) { Il2Cpp.FireManager.AddCampfire(campfire); added++; }
            }

            return added;
        }

        // Fire.Serialize reads m_HeatSource unchecked, and only Fire.Awake sets it; a fire in a clone
        // never switched on throws and the whole region's fire data is lost from the save.
        public static void PrepareFiresForSave()
        {
            var fires = VanillaView.RealFires();
            if (fires == null) return;

            int woken = 0, dropped = 0;
            for (int index = fires.Count - 1; index >= 0; index--)
            {
                var fire = fires[index];
                if (fire != null && fire.m_HeatSource == null) { fire.m_HeatSource = fire.GetComponent<Il2Cpp.HeatSource>(); if (fire.m_HeatSource != null) woken++; }
                if (fire == null || fire.m_HeatSource == null) { fires.RemoveAt(index); dropped++; }
            }

            if (woken > 0 || dropped > 0)
                ModLogger.Info($"[FIRE-SAVE] Before the save: {woken} fires that never woke up were prepared, {dropped} invalid entries taken off the list.");
        }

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
            return GetInstanceEntryName(instance, "_inactive_scene_gear.json");
        }

        // Loose items outside the clone that a room file just recorded; the game's own save must not write them again.
        internal static readonly List<Il2Cpp.GearItem> s_GearAdoptedByRoomFile = new List<Il2Cpp.GearItem>();

        public static void SaveAllInactiveSceneGearItems()
        {
            s_GearAdoptedByRoomFile.Clear();
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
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
            string guid = SeamlessInteriorsMod.ModGuid(guidComponent);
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
                entry += $",\"s\":\"{InteractiveState.EscapeJson(serialized)}\"";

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
            var allGear = InteriorScan.Gear(instance.MasterInterior);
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
            SaveStore.Write(path, json);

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
            bool hasFilter = SeamlessInteriorsMod.TryGetWorldFilterBounds(instance, out filter);
            List<Il2Cpp.GearItem> pending = null;

            var allSceneGear = SceneScan.GearAll();
            foreach (var gear in allSceneGear)
            {
                if (gear == null || gear.gameObject == null) continue;

                Vector3 position = gear.transform.position;
                StrayVerdict verdict = SeamlessInteriorsMod.ClassifyStray(instance, hasFilter, filter, position, gear.transform);
                if (verdict == StrayVerdict.Outside) continue;

                if (gear.transform.IsChildOf(masterTransform)) continue; // already saved above
                if (SeamlessInteriorsMod.IsPlayerOrInventory(gear.transform)) continue; // in the player's hands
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
                    int stateEnd = InteractiveState.FindClosingQuote(json, stateStart);
                    if (stateEnd < 0) break;

                    head = json.Substring(start + 1, stateIndex - start - 1);
                    serialized = InteractiveState.UnescapeJson(json.Substring(stateStart, stateEnd - stateStart));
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
                gearSaveEntry.name = ExtractString(block, "\"name\":\"", "\"");
                gearSaveEntry.guid = ExtractString(block, "\"guid\":\"", "\"");
                gearSaveEntry.position = new Vector3(
                    ExtractFloat(block, "\"px\":"),
                    ExtractFloat(block, "\"py\":"),
                    ExtractFloat(block, "\"pz\":"));
                gearSaveEntry.rotation = new Quaternion(
                    ExtractFloat(block, "\"rx\":"),
                    ExtractFloat(block, "\"ry\":"),
                    ExtractFloat(block, "\"rz\":"),
                    ExtractFloat(block, "\"rw\":"));
                gearSaveEntry.scale = new Vector3(
                    ExtractFloat(block, "\"sx\":"),
                    ExtractFloat(block, "\"sy\":"),
                    ExtractFloat(block, "\"sz\":"));
                string activeText = ExtractString(block, "\"a\":", "}");
                if (activeText == null) activeText = ExtractString(block, "\"a\":", ",");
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

        // Strips "(Clone)" and any " (2)" suffix to get the Addressables key.
        internal static string CleanGearPrefabName(string raw)
        {
            string cleanName = raw.Replace("(Clone)", "").Trim();
            int parenIndex = cleanName.LastIndexOf(" (");
            if (parenIndex > 0 && cleanName.EndsWith(")"))
                cleanName = cleanName.Substring(0, parenIndex).Trim();
            return cleanName;
        }

        // Asks Addressables for every distinct prefab the restore will need, all at once and without blocking, then waits for them together.
        private static IEnumerator WarmGearPrefabs(List<GearSaveEntry> savedEntries)
        {
            var wanted = new List<string>();
            var seen = new HashSet<string>();

            foreach (var entry in savedEntries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.name)) continue;

                string clean = CleanGearPrefabName(entry.name);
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
            if (path == null || !SaveStore.Exists(path))
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName} gear save file not found, skipping.");
                yield break;
            }

            string fileText = SaveStore.Read(path);
            var savedEntries = ParseGearFile(fileText);

            if (savedEntries.Count == 0)
            {
                // An empty file is meaningful (the player stripped the building bare), so the template loot is cleared; a file that has records but parsed to none is corrupt and keeps the old bail-out.
                if (fileText.IndexOf(GEAR_ENTRY_MARKER, System.StringComparison.Ordinal) >= 0)
                {
                    ModLogger.Warning($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: the gear file could not be read (a save appears to exist but could not be parsed), the items are being left alone.");
                    KeepUnreadableEntry(path);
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
                if (spread && FrameBudget.Exceeded())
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
            var existingGear = InteriorScan.Gear(instance.MasterInterior);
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
            SceneScan.InvalidateVolatile();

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
            string cleanName = CleanGearPrefabName(entry.name);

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
            if (SeamlessInteriorsMod.TryGetWorldFilterBounds(instance, out room) && worldPosition.y < room.min.y - 10f && TryGetRoomEntryPoint(instance, out entryPoint))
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
                SeamlessInteriorsMod.SetModGuid(guidComponent, entry.guid);
            }
        }

        // Onto the highest surface of the room under the item; false while the room has no live collider there.
        private static bool TrySettleOnRoomFloor(SeamlessInteriorInstance instance, GameObject gameObject)
        {
            if (gameObject == null || instance.MasterInterior == null || !instance.MasterInterior.activeInHierarchy) return false;

            Transform masterTransform = instance.MasterInterior.transform;
            Vector3 position = gameObject.transform.position;
            int count = RayScan.Cast(position + Vector3.up * 0.5f, Vector3.down, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float floorY = float.MinValue;
            for (int index = 0; index < count; index++)
            {
                RaycastHit hit = RayScan.Get(index);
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
                entry += $",\"s\":\"{InteractiveState.EscapeJson(gearSaveEntry.serialized)}\"";
            return entry + "}";
        }

        // ─── Saving/loading the container data of a clone scene ───
        internal static string GetContainerEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_containers.json");
        }

        public static void SaveAllContainerData()
        {
            foreach (var instance in InteriorRegistry.ActiveInteriors.Values)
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
                entries.Add($"{{\"key\":\"{InteractiveState.EscapeJson(matchKey)}\",\"n\":\"{InteractiveState.EscapeJson(Spawning.CleanGearName(containerName))}\"," +
                            $"\"px\":{localPosition.x:R},\"py\":{localPosition.y:R},\"pz\":{localPosition.z:R}," +
                            $"\"data\":\"{escapedData}\"}}");

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[CONTAINER-SAVE] Saved: {matchKey} dataLen={serialized.Length}");
            }

            entries.AddRange(instance.OrphanContainerEntries);
            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            SaveStore.Write(path, json);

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

            foreach (var element in LegacyImport.SplitJsonArray(json))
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
                        ExtractFloat(element, "\"px\":"),
                        ExtractFloat(element, "\"py\":"),
                        ExtractFloat(element, "\"pz\":"));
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
            int end = InteractiveState.FindClosingQuote(element, start);
            if (end < 0) return null;

            return InteractiveState.UnescapeJson(element.Substring(start, end - start));
        }

        public static IEnumerator RestoreContainerDataRoutine(SeamlessInteriorInstance instance, bool spread)
        {
            if (instance.MasterInterior == null) yield break;

            string path = GetContainerEntryName(instance);
            if (path == null || !SaveStore.Exists(path))
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName} container save file not found, skipping.");
                yield break;
            }

            string containerText = SaveStore.Read(path);
            var records = ParseContainerFile(containerText);
            instance.OrphanContainerEntries.Clear();
            if (records.Count == 0 && containerText.IndexOf("\"data\":\"", System.StringComparison.Ordinal) >= 0)
            {
                // Records are there but none parsed: keep the file instead of overwriting it.
                ModLogger.Warning($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName}: the container file could not be read, it is kept untouched.");
                KeepUnreadableEntry(path);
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
                names[index] = Spawning.CleanGearName(containerName);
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
