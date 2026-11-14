using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // PlayerPrefs keys of older versions, read once by the ModData import and cleared with deleted saves.
        private const string PLAYER_INSIDE_KEY_PREFIX = "SeamlessInteriors_PlayerInside_";
        private const string PLAYER_LOCALPOS_KEY_PREFIX = "SeamlessInteriors_PlayerLocalPos_";
        private const string PLAYER_LOCALROT_KEY_PREFIX = "SeamlessInteriors_PlayerLocalRot_";

        // Which building the player saved in, and where in it (local to the clone scene).
        private const string PlayerInsideEntry = "player_inside";
        private const string PlayerOutsideValue = "outside";
        private const string PlayerLocalPositionEntry = "player_local_position";
        private const string PlayerLocalRotationEntry = "player_local_rotation";

        public static void SavePlayerInsideState()
        {
            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) return;

            string insideInstanceId = "";
            bool localTransformWritten = false;

            // The player's own building first: parked boxes overlap (the farmhouse box holds its basement).
            var candidates = new List<SeamlessInteriorInstance>();
            SeamlessInteriorInstance current;
            string currentId = PlayerInteriorId;
            if (currentId != null && ActiveInteriors.TryGetValue(currentId, out current)) candidates.Add(current);
            candidates.AddRange(ActiveInteriors.Values);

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

                        if (s_DebugBounds)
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

            if (s_DebugBounds)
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

        // ─── THE SAVE FILE OUTRANKS THE RECORD ───
        //
        // The record above is a second copy of something the save file already says, kept in
        // PlayerPrefs under the save's NAME. The two can come apart: a save file put back from a
        // backup, a save carried to another computer, a slot name reused. When they did, the load
        // believed the record, built no room, and the player fell 40 m from where the save had
        // put them (owner, 2026-09-18, a restored save made in Camp Trailer E).
        //
        // For a PARKED building the file settles it alone (owner: "if the player is 40 meters
        // above, it's pretty obvious where they're supposed to be"). The position the save
        // carried is still in PlayerManager.m_SaveGamePosition when the region loads, and a spot
        // ParkOffset over a building is nowhere a player can walk to. Measured in LakeRegion the
        // same night: the highest ground within 12 m of any of the 15 buildings is 4.6 m over
        // its shell. THAT MEASUREMENT IS OWED FOR EVERY OTHER REGION before it is trusted there.
        //
        // This runs before the shell is bound, so it asks the building's config, not its meshes.
        // Run asks IsPositionInParkedRoom again, with the real box, before it moves the player.
        //
        // When the record disagrees it is REPAIRED here, so everything that reads it afterwards
        // (the priority load, the wind, the weather) sees a normal save made indoors. The local
        // position kept with the old record describes some other spot and is dropped; Run puts
        // the player back at the save's own position instead.
        private const float SAVE_OVER_BUILDING_SIDE = 12f;
        private const float SAVE_OVER_BUILDING_BELOW = 5f;
        private const float SAVE_OVER_BUILDING_ABOVE = 12f;
        private static Vector3? s_SavePositionInParkedRoom;
        private static string s_SavePositionInParkedRoomId;

        private static string RepairInsideRecordFromSavePosition(string sceneName, string savedInsideId)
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
                foreach (var config in SupportedInteriors)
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
                ModLogger.Warning($"[SAVE-POSITION] The save's position could not be checked: {exception.Message}");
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
        private static string GetInstanceEntryName(SeamlessInteriorInstance instance, string suffix)
        {
            return instance.Config.ResolvedInstanceId + suffix;
        }

        // An entry that could not be parsed is copied to a file before the next save replaces it.
        private static void KeepUnreadableEntry(string entryName)
        {
            try
            {
                string fileName = SaveGameSystem.m_CurrentSaveName + "_" + entryName + ".unreadable_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string copyPath = Path.Combine(ModPaths.DataDirectory(), fileName);
                File.WriteAllText(copyPath, SaveStore.Read(entryName) ?? "");
                ModLogger.Warning($"[SAVE-GUARD] Unreadable entry kept aside: {copyPath}");
            }
            catch (System.Exception exception) { ModLogger.Warning($"[SAVE-GUARD] Could not back it up: {exception.Message}"); }
        }

        // Each building's data now lives in its own file, named after its instance id.
        private static string GetPlaceableEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_placeables.json");
        }

        // Global save trigger (called from the Harmony patch).
        public static void SaveAllPlaceablePositions()
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                SavePlaceablePositions(instance);
            }
        }

        // Writes the positions of the placed objects (furniture, decorations) of one
        // building: the game's own save system cannot match them inside a clone.
        public static void SavePlaceablePositions(SeamlessInteriorInstance instance)
        {
            instance.MovedContainers.Clear();
            if (instance.MasterInterior == null || !instance.RunCompleted) return;
            if (!CanPersistContent(instance)) return;
            if (instance.PlaceableSaveBlocked) return;

            string path = GetPlaceableEntryName(instance);
            if (path == null) return;

            Transform interiorTransform = instance.MasterInterior.transform;

            var placeablesInInterior = InteriorScan.Placeables(instance.MasterInterior);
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
                Vector3 scl = placeable.transform.localScale;
                bool active = placeable.gameObject.activeSelf;

                entries.Add($"{{\"g\":\"{placeable.m_Guid}\",\"px\":{relativePosition.x:R},\"py\":{relativePosition.y:R},\"pz\":{relativePosition.z:R},\"rx\":{relativeRotation.x:R},\"ry\":{relativeRotation.y:R},\"rz\":{relativeRotation.z:R},\"rw\":{relativeRotation.w:R},\"sx\":{scl.x:R},\"sy\":{scl.y:R},\"sz\":{scl.z:R},\"a\":{(active ? "true" : "false")}}}");
                savedGuids.Add(placeable.m_Guid);
            }

            // Room furniture moved out of the room's hierarchy (customize mode), found by its guid.
            foreach (var movedPlaceable in movedByGuid.Values)
                AppendPlaceableEntry(movedPlaceable, interiorTransform, entries, savedGuids, instance.MovedContainers);

            // ─── Moved (non-child) placeables ───
            //
            // PERFORMANCE: there used to be three expensive things here, each repeated PER
            // BUILDING (15 times on Mystery Lake):
            //   1. a full scene scan via FindObjectsOfType
            //   2. toggling the clone scene with SetActive(true)/SetActive(false) - which
            //      sends OnEnable/OnDisable to thousands of components and rebuilds the
            //      physics broadphase; the main source of the save stall
            //   3. a ray test for every object
            //
            // Now: the scan is shared through SceneScan, the coarse AABB pre-filter drops
            // ~99% of the objects on the very first line, and SetActive only happens when
            // there REALLY is a borderline candidate (pending.Count > 0). In practice
            // buildings the player never visited produce no candidates at all.
            var allPlaceables = SceneScan.PlaceablesAll();
            int movedCount = 0;

            Bounds filter;
            bool hasFilter = TryGetWorldFilterBounds(instance, out filter);
            List<Il2CppTLD.Placement.Placeable> pending = null;

            foreach (var placeable in allPlaceables)
            {
                if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (savedGuids.Contains(placeable.m_Guid)) continue;

                Vector3 position = placeable.transform.position;
                StrayVerdict verdict = ClassifyStray(instance, hasFilter, filter, position, placeable.transform);
                if (verdict == StrayVerdict.Outside) continue;

                // NEVER touch objects on the player, in their hands, in their inventory or
                // under WorldView.
                if (IsPlayerOrInventory(placeable.transform)) continue;
                if (IsOnExteriorShell(placeable.transform)) continue;

                if (verdict == StrayVerdict.NeedsRaycast)
                {
                    // The ray test requires the clone scene to be OPEN; candidates are
                    // collected and processed together below.
                    if (pending == null) pending = new List<Il2CppTLD.Placement.Placeable>();
                    pending.Add(placeable);
                    continue;
                }

                AppendPlaceableEntry(placeable, interiorTransform, entries, savedGuids, instance.MovedContainers);
                movedCount++;
            }

            if (pending != null && pending.Count > 0)
            {
                bool wasActive = instance.MasterInterior.activeSelf;
                if (!wasActive) instance.MasterInterior.SetActive(true);

                foreach (var placeable in pending)
                {
                    if (placeable == null || placeable.gameObject == null) continue;
                    if (savedGuids.Contains(placeable.m_Guid)) continue;
                    if (!instance.IsPositionInsideRaycastOnly(placeable.transform.position, SeamlessInteriorInstance.ITEM_RAY_ORIGIN_LIFT)) continue;

                    AppendPlaceableEntry(placeable, interiorTransform, entries, savedGuids, instance.MovedContainers);
                    movedCount++;
                }

                if (!wasActive) instance.MasterInterior.SetActive(false);
            }

            // Tells the restore this file was written with stable guids (see StableGuids.cs).
            entries.Add($"{{\"g\":\"{StableGuidMarker}\"}}");

            // NOTE: this used to write "\\n" (backslash + n) instead of a real newline.
            // The parser ignores the separators, so old files still read fine.
            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            SaveStore.Write(path, json);

            // Furniture the player put down themselves needs more than a transform - it
            // has to be re-created from scratch on the next load. See SaveSpawnedPlaceables.
            SaveSpawnedPlaceables(instance);

            if (s_DebugBounds)
                ModLogger.Info($"[PLACEABLE-SAVE] {instance.Config.InteriorSceneBaseName}: {entries.Count} Placeables saved ({movedCount} moved): {path}");

            // Reported at normal level, because this is the number that turns "my things
            // by the door disappeared" into a fact. Anything counted here was standing
            // OUTSIDE the clone and has just been written into the building's save file -
            // if that is wrong, the object is about to be pulled indoors and lost to the
            // outside world.
            if (movedCount > 0)
                ModLogger.Info($"[PLACEABLE-SAVE] {instance.Config.ResolvedInstanceId}: {movedCount} objects from outside the clone were adopted.");
        }

        // ─────────────────────────────────────────────────────────────────
        // SPAWNED PLACEABLES (player-placed furniture and decorations)
        //
        // _placeables.json can only REPOSITION objects: it matches by guid against what
        // the clone already contains and switches off anything it does not recognise.
        // That is right for the scene template's own furniture, but a chair the player
        // crafted and put down does not exist in the template at all - once the clone is
        // rebuilt there is nothing for the position record to attach to.
        //
        // So spawned placeables get their own file, holding the game's full
        // PlaceableSaveData rather than just a transform, and hydration re-creates them
        // through the game's own Placeable.FindOrCreateAndDeserialize.
        //
        // Positions are stored in clone-local space, like everything else the mod
        // writes, so they survive the clone being rebuilt somewhere else.
        //
        // The file is rewritten from the clone on every save, so an item the player
        // picks up again simply stops being in it.
        // ─────────────────────────────────────────────────────────────────
        private static string GetSpawnedPlaceableEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_spawn_placeables.json");
        }

        // Cached: reading an IL2CPP static string property allocates a fresh managed
        // string every time, and this is asked once per placeable on every save.
        private static string s_SpawnedNameSuffix;

        private static string SpawnedNameSuffix()
        {
            if (s_SpawnedNameSuffix != null) return s_SpawnedNameSuffix;

            string suffix = null;
            try { suffix = Il2CppTLD.Placement.Placeable.SPAWNED_NAME_SUFFIX; }
            catch { }

            s_SpawnedNameSuffix = string.IsNullOrEmpty(suffix) ? " (PLACED)" : suffix;
            return s_SpawnedNameSuffix;
        }

        // Is this a placeable the player put down, rather than one the scene shipped with?
        //
        // The guid set is the reliable answer - the mod recorded it when it created the
        // object. The name suffix is only the fallback, for objects placed during normal
        // play that the mod has never had to re-create itself.
        public static bool IsSpawnedPlaceable(SeamlessInteriorInstance instance, Il2CppTLD.Placement.Placeable placeable)
        {
            if (placeable == null || placeable.gameObject == null) return false;

            if (instance != null && !string.IsNullOrEmpty(placeable.m_Guid)
                && instance.SpawnedPlaceableGuids.Contains(placeable.m_Guid))
                return true;

            return placeable.gameObject.name.IndexOf(SpawnedNameSuffix(), System.StringComparison.Ordinal) >= 0;
        }

        private static void SaveSpawnedPlaceables(SeamlessInteriorInstance instance)
        {
            string path = GetSpawnedPlaceableEntryName(instance);
            if (path == null) return;

            Transform interiorTransform = instance.MasterInterior.transform;
            var entries = new List<string>();

            // ONE RECORD PER OBJECT, KEYED BY WHAT IT IS AND WHERE IT STANDS.
            //
            // The guid alone is not enough: a copy created from an old record can come
            // back carrying a fresh guid, and then the same crate is written twice, three
            // times, twenty times - the file doubles on every load until the building is
            // full of stacked duplicates. Name plus position is what a duplicate actually
            // shares, so that is what is compared.
            var seen = new HashSet<string>();
            var all = InteriorScan.Placeables(instance.MasterInterior);
            var bestByGuid = BestPlaceablePerGuid(all);

            foreach (var placeable in all)
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (bestByGuid[placeable.m_Guid] != placeable) continue;
                if (!IsSpawnedPlaceable(instance, placeable)) continue;
                if (IsPlayerOrInventory(placeable.transform)) continue;

                Vector3 localPosition = interiorTransform.InverseTransformPoint(placeable.transform.position);
                string identity = $"{CleanGearName(placeable.gameObject.name)}_{localPosition.x:F2}_{localPosition.y:F2}_{localPosition.z:F2}";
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
                    string extra = SerializeDecorationState(placeable.gameObject);
                    entries.Add($"{{\"g\":\"{EscapeJson(placeable.m_Guid)}\",\"d\":\"{EscapeJson(serialized)}\"{extra}}}");
                }
                catch (System.Exception exception)
                {
                    if (s_DebugBounds)
                        ModLogger.Warning($"[SPAWN-PLACEABLE-SAVE] '{placeable.gameObject.name}' could not be saved: {exception.Message}");
                }
            }

            entries.AddRange(instance.OrphanSpawnEntries);
            SaveStore.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");

            if (s_DebugBounds)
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
        private static void RememberRoomPlaceableGuids(SeamlessInteriorInstance instance, IEnumerable<Il2CppTLD.Placement.Placeable> roomPlaceables)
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
            bool hasRoomArea = TryGetWorldFilterBounds(instance, out roomArea);

            foreach (var placeable in SceneScan.PlaceablesAll())
            {
                if (placeable == null || placeable.gameObject == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (!instance.RoomPlaceableGuids.Contains(placeable.m_Guid)) continue;
                if (placeable.transform.IsChildOf(roomTransform)) continue;
                if (!placeable.gameObject.activeInHierarchy) continue;
                if (hasRoomArea && !roomArea.Contains(placeable.transform.position)) continue;
                if (IsPlayerOrInventory(placeable.transform)) continue;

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

        // Re-creates the player-placed furniture. Idempotent: FindOrCreateAndDeserialize
        // matches on the guid, so an object the game already respawned is repositioned
        // rather than duplicated.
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
            catch { yield break; }

            var elements = SplitJsonArray(json);
            if (elements.Count == 0) yield break;

            Transform interiorTransform = instance.MasterInterior.transform;
            int applied = 0;
            int carried = 0;
            var failedNames = new List<string>();

            // A file written before the de-duplication above can still hold the same
            // object many times over. Applying every copy would re-create the pile, so
            // duplicates are dropped on the way in as well.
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
                int dataEnd = FindClosingQuote(element, dataStart);
                if (dataEnd < 0) continue;

                string serialized = UnescapeJson(element.Substring(dataStart, dataEnd - dataStart));
                if (string.IsNullOrEmpty(serialized)) continue;

                // Recorded whatever the outcome: this guid names one of the player's own
                // objects, and everything downstream has to treat it as such even if this
                // particular attempt to re-create it failed.
                instance.SpawnedPlaceableGuids.Add(guid);

                // IT IS IN THE BACKPACK NOW.
                //
                // This file was written at the last save, so it still describes the
                // decoration standing where the player had put it. They have since picked
                // it up, and handing that record to FindOrCreateAndDeserialize builds a
                // real, switched-on object for a guid the game knows is on the player -
                // which the placement registry then parks on the player, visible, moving
                // with them, until the next save rewrites this file.
                // (see SeamlessInteriorsMod.CarriedDecorations.cs)
                //
                // Nothing to restore and nothing to repair: the object belongs to the
                // backpack until the player puts it down again.
                if (IsCarriedDecoration(guid))
                {
                    carried++;
                    continue;
                }

                // Newtonsoft omits a false bool, so "no m_ActiveSelf field" means the
                // player had switched this decoration off and it must stay off.
                if (serialized.IndexOf("\"m_ActiveSelf\":true", System.StringComparison.Ordinal) >= 0)
                    instance.SpawnedShouldBeActive.Add(guid);

                var created = ApplySpawnedPlaceable(interiorTransform, guid, serialized, out bool onPlayer);
                if (created != null)
                {
                    applied++;
                    RestoreDecorationState(created, element);
                }
                else
                {
                    failedNames.Add(ExtractSpawnedPlaceableName(serialized) ?? guid);
                    // Not re-created this time: the record stays in the file for the next load.
                    if (!onPlayer) instance.OrphanSpawnEntries.Add(element.Trim());
                }
            }

            if (applied > 0) SceneScan.InvalidateVolatile();

            // Logged unconditionally: this is the player's own furniture and decorations,
            // and a silent shortfall here is indistinguishable from "my things vanished".
            // The carried count is part of that: those objects are not missing, they are
            // in the backpack, and saying so is what tells the two apart.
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

            done?.Invoke(applied);
        }

        // ─────────────────────────────────────────────────────────────────
        // REPAIRING THE PLAYER'S OWN OBJECTS
        //
        // The clone's contents are the mod's business, but the game's scene restore also
        // has opinions about anything the placement system has ever seen, and it acts on
        // them AFTER the mod has finished rebuilding the interior. The result was a
        // building that came out perfect and then lost 174 of the player's decorations
        // to the reload that followed.
        //
        // ApplySpawnedPlaceable now unregisters these objects so the game stops tracking
        // them, but that only helps from the next save onwards - a save already carrying
        // those records will still act on them. So the state is also checked back:
        // anything the mod's own file says should be standing, that is found switched
        // off, is switched back on.
        //
        // Only objects the file marks active are touched, so a decoration the player
        // deliberately switched off stays off.
        // ─────────────────────────────────────────────────────────────────
        // EVERY renderer off, not just one of them.
        //
        // "Any renderer disabled" looks like the same question but is not: an object with
        // LOD levels always has all but one of them switched off, which is how LOD works.
        // Treating that as damage made the repair pass claim to fix several hundred
        // perfectly healthy objects on every tick - and force every LOD level on at once.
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

                // Picked up since the file was written. "Should be active" describes where
                // it stood in the building, not what to do with something in the backpack -
                // switching it on here is how a carried decoration ends up standing in the
                // world. (see SeamlessInteriorsMod.CarriedDecorations.cs)
                if (IsCarriedDecoration(placeable)) continue;

                // SWITCHED ON IS NOT THE SAME AS VISIBLE.
                //
                // Before the object was adopted into the clone it looked like outdoor
                // scenery poking into the building, so the hide pass turned its renderers
                // AND its colliders off as well as deactivating it. Turning the object
                // back on without those leaves it solid and interactive but completely
                // invisible - which is exactly how this looked from inside the game.
                bool wasOff = !placeable.gameObject.activeSelf;
                bool dark = interiorOpen && IsFullyHidden(placeable.gameObject);

                if (!wasOff && !dark) continue;

                if (wasOff) placeable.gameObject.SetActive(true);
                if (interiorOpen) SetObjectVisualState(placeable.gameObject, true);

                // Whoever switched it off is tracking it; stop them doing it again.
                placeable.m_Invalidated = true;
                try { Il2CppTLD.Placement.PlaceableManager.Remove(placeable); } catch { }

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

        // Shared by the normal restore and the pre-mod import: takes a PlaceableSaveData
        // whose position is in CLONE-LOCAL space, moves it into the clone's world space
        // and hands it to the game.
        private static GameObject ApplySpawnedPlaceable(Transform interiorTransform, string guid, string serializedLocal, out bool onPlayer)
        {
            onPlayer = false;
            try
            {
                var data = Il2Cpp.Utils.DeserializeObject<Il2CppTLD.Placement.PlaceableSaveData>(serializedLocal);
                if (data == null) return null;

                data.m_Position = interiorTransform.TransformPoint(data.m_Position);
                data.m_Rotation = interiorTransform.rotation * data.m_Rotation;

                Il2CppTLD.Placement.Placeable placeable;
                IsCreatingClonePlaceable = true;
                try { placeable = Il2CppTLD.Placement.Placeable.FindOrCreateAndDeserialize(guid, data); }
                finally { IsCreatingClonePlaceable = false; }

                if (placeable == null || placeable.gameObject == null) return null;

                // Was this object out in the world a moment ago? Then the mod has just
                // taken something that belonged to the region, and that is worth saying
                // out loud - it is exactly how the player's furniture goes missing from
                // outside the building.
                if (!placeable.transform.IsChildOf(interiorTransform) && !IsUnderPlacementRoot(placeable.transform))
                {
                    ModLogger.Info($"[SPAWN-PLACEABLE] '{placeable.gameObject.name}' was taken from outside the clone (parent='{(placeable.transform.parent != null ? placeable.transform.parent.name : "ROOT")}').");
                }

                // NARROW ON PURPOSE: only refuse an object the player is actually holding.
                //
                // The general IsPlayerOrInventory test also treats anything sitting in
                // DontDestroyOnLoad as the player's - and a placeable the game has just
                // created starts life exactly there, under the placement category root.
                // Using that test here refused to adopt the very objects this function
                // had just restored.
                if (PlayerRefs.IsPlayerRoot(placeable.transform.root)) { onPlayer = true; return null; }

                // Under the clone, so it hides and shows with the building.
                if (!placeable.transform.IsChildOf(interiorTransform))
                    placeable.transform.SetParent(interiorTransform, true);

                // TAKE IT BACK OFF THE GAME'S BOOKS.
                //
                // FindOrCreateAndDeserialize builds the object outside the clone, so by
                // the time PlaceableManager.Add runs the mod's own guard cannot tell it
                // belongs to a clone - and the game adopts it. From then on the object is
                // in the REGION's placement list, and the game's scene restore applies
                // that list AFTER the mod has finished rebuilding the interior, switching
                // objects off according to records the mod knows nothing about.
                //
                // Measured: a building came out correct (0 of the player's objects off),
                // then a save and reload left 174 of them switched off.
                //
                // The clone's contents belong to the mod's own save files, so the object
                // is unregistered and invalidated - the same treatment the clone's
                // template placeables get in InvalidateInteriorPlaceables.
                placeable.m_Invalidated = true;
                try { Il2CppTLD.Placement.PlaceableManager.Remove(placeable); } catch { }

                return placeable.gameObject;
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
                    ModLogger.Warning($"[SPAWN-PLACEABLE] '{guid}' could not be applied: {exception.Message}");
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
            Vector3 scl = placeable.transform.localScale;
            bool active = placeable.gameObject.activeSelf;

            entries.Add($"{{\"g\":\"{placeable.m_Guid}\",\"px\":{relativePosition.x:R},\"py\":{relativePosition.y:R},\"pz\":{relativePosition.z:R},\"rx\":{relativeRotation.x:R},\"ry\":{relativeRotation.y:R},\"rz\":{relativeRotation.z:R},\"rw\":{relativeRotation.w:R},\"sx\":{scl.x:R},\"sy\":{scl.y:R},\"sz\":{scl.z:R},\"a\":{(active ? "true" : "false")}}}");
            savedGuids.Add(placeable.m_Guid);

            // A moved trunk sits under the game's placement root; its contents are saved with the building's.
            if (movedContainers != null)
                foreach (var container in placeable.GetComponentsInChildren<Il2Cpp.Container>(true))
                    if (container != null) movedContainers.Add(container);

            if (s_DebugBounds)
                ModLogger.Info($"[PLACEABLE-SAVE] MOVED object: guid={placeable.m_Guid} parent={placeable.transform.parent?.name ?? "ROOT"} relPos={relativePosition}");
        }

        // Applies the saved placeable positions back onto the freshly built clone.
        // (static: also called from the hydration coroutine, which is not tied to the
        //  MelonMod instance.)
        private static void RestorePlaceablePositions(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            string path = GetPlaceableEntryName(instance);
            if (path == null || !SaveStore.Exists(path))
            {
                if (s_DebugBounds)
                    ModLogger.Info($"[PLACEABLE-LOAD] {instance.Config.InteriorSceneBaseName} save file not found, skipping.");
                return;
            }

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

            // Files from before stable guids hold the old random ones: those objects are kept, not switched off.
            bool stableFile = guidToPlacement.Remove(StableGuidMarker);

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

            foreach (var placeable in placeables)
            {
                if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;

                if (!guidToPlacement.ContainsKey(placeable.m_Guid))
                {
                    // Carried over from this building into another one whose room was restored first.
                    if (s_UnclaimedMoves.TryGetValue(placeable.m_Guid, out var claim) && claim.Key != instance && claim.Key.MasterInterior != null)
                    {
                        s_UnclaimedMoves.Remove(placeable.m_Guid);
                        MoveIntoInstance(claim.Key, placeable, claim.Value);
                        continue;
                    }

                    // A SPAWNED OBJECT IS NEVER SWITCHED OFF HERE.
                    //
                    // The rule below is about the scene TEMPLATE's own furniture: the
                    // template always brings it back, so a piece missing from the record
                    // means the player took it and the copy has to go.
                    //
                    // Objects the player PUT here are the opposite case. The template
                    // knows nothing about them; they exist only because
                    // RestoreSpawnedPlaceables just created them from
                    // _spawn_placeables.json, which runs immediately before this. If its
                    // guid has not made it into _placeables.json - the two files are
                    // written by different passes and a freshly created object can carry
                    // a guid the other pass never saw - this would switch off the thing
                    // that was just correctly restored.
                    //
                    // That is what made flags, signs and looted containers disappear on
                    // the first reload while crafted furniture survived.
                    if (IsSpawnedPlaceable(instance, placeable))
                    {
                        protectedSpawned++;
                        continue;
                    }

                    if (!stableFile && HasStableGuid(placeable))
                    {
                        protectedUnstable++;
                        continue;
                    }

                    // CRITICAL: an object missing from the save file was taken into the
                    // player's inventory through the safehouse feature, or destroyed. The
                    // Addressables template respawns it, so leaving it in the scene would
                    // both DUPLICATE the inventory copy and create double records / errors
                    // while saving. Switch it off.
                    placeable.gameObject.SetActive(false);
                    continue;
                }

                // IN THE BACKPACK SINCE THE FILE WAS WRITTEN.
                //
                // The record says where this decoration stood, because that is where it
                // stood at the last save - the player has picked it up since. Putting it
                // back would stand a second copy of something they are carrying in the
                // building, and the placement registry, which knows the guid is on the
                // player, then takes that copy and parks it on them: visible, at their
                // feet, moving with them until the next save.
                //
                // Same answer as the "missing from the file" branch above, for the same
                // reason: the building must not hold what the backpack holds.
                // (see SeamlessInteriorsMod.CarriedDecorations.cs)
                if (IsCarriedDecoration(placeable))
                {
                    placeable.gameObject.SetActive(false);
                    carriedHidden++;

                    // DEALT WITH - and the "moved objects" pass below must be told so.
                    //
                    // That pass looks scene-wide for guids this loop did not restore, and
                    // a guid left off this list would send it back to this very object,
                    // which is a child of the clone - the one kind of placeable its
                    // IsPlayerOrInventory test asks the placement registry about directly.
                    // The registry has been told to forget the clone's objects, and asking
                    // it about one anyway is what took the process down.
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
                    if (s_DebugBounds)
                        ModLogger.Info($"[PLACEABLE-LOAD] CHANGED guid={placeable.m_Guid} dist={distance:F3} newWorldPos={targetWorldPosition}");
                }
            }

            // MOVED objects: placeables that were inside the bounds at save time but are not
            // children of the clone (e.g. furniture the player carried around). These have
            // to be searched for scene-wide.
            if (restoredGuids.Count < guidToPlacement.Count)
            {
                var allPlaceables = SceneScan.PlaceablesAll();
                foreach (var placeable in allPlaceables)
                {
                    if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                    if (restoredGuids.Contains(placeable.m_Guid)) continue;
                    if (!guidToPlacement.ContainsKey(placeable.m_Guid)) continue;

                    // NEVER touch objects on the player, in their hands or in their inventory.
                    if (IsPlayerOrInventory(placeable.transform)) continue;

                    // Files written before shells were excluded may still claim shell decorations.
                    if (IsOnExteriorShell(placeable.transform)) continue;

                    var entry = guidToPlacement[placeable.m_Guid];

                    Vector3 targetWorldPosition = interiorTransform.TransformPoint(entry.position);
                    Quaternion targetWorldRotation = interiorTransform.rotation * entry.rotation;

                    Vector3 oldWorldPosition = placeable.transform.position;
                    float distance = Vector3.Distance(oldWorldPosition, targetWorldPosition);

                    // Still a child of the building it was taken from: it must follow this one's visibility now.
                    if (!placeable.transform.IsChildOf(interiorTransform) && IsUnderAnyMasterInterior(placeable.transform))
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
                        if (s_DebugBounds)
                            ModLogger.Info($"[PLACEABLE-LOAD] MOVED-RESTORED guid={placeable.m_Guid} dist={distance:F3} newWorldPos={targetWorldPosition}");
                    }
                }
            }

            // Not found anywhere: it may sit in a building whose room is not built yet (taken from there, put down here).
            foreach (var pair in guidToPlacement)
                if (!restoredGuids.Contains(pair.Key))
                    s_UnclaimedMoves[pair.Key] = new KeyValuePair<SeamlessInteriorInstance, PlaceableEntry>(instance, pair.Value);

            if (protectedUnstable > 0)
                ModLogger.Info($"[PLACEABLE-LOAD] {instance.Config.ResolvedInstanceId}: {protectedUnstable} objects whose guid did not match an older save were kept switched on.");

            if (s_DebugBounds || protectedSpawned > 0 || carriedHidden > 0)
                ModLogger.Info($"[PLACEABLE-LOAD] {instance.Config.InteriorSceneBaseName}: {restoredCount}/{guidToPlacement.Count} Placeables restored ({changedCount} changed, {protectedSpawned} placed objects protected from being disabled, {carriedHidden} objects hidden because they are in the player's backpack).");
        }

        // Records of objects another building's room should hold, not found when that room was restored.
        private static readonly Dictionary<string, KeyValuePair<SeamlessInteriorInstance, PlaceableEntry>> s_UnclaimedMoves =
            new Dictionary<string, KeyValuePair<SeamlessInteriorInstance, PlaceableEntry>>();

        // A room just built holds objects that another, already restored room is waiting for: hand them over now,
        // not when this room's content is loaded (which waits until the player comes near).
        internal static void ClaimWaitingMoves(SeamlessInteriorInstance instance)
        {
            if (s_UnclaimedMoves.Count == 0 || instance == null || instance.MasterInterior == null) return;
            foreach (var placeable in InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (!s_UnclaimedMoves.TryGetValue(placeable.m_Guid, out var claim)) continue;
                if (claim.Key == instance || claim.Key.MasterInterior == null) continue;
                s_UnclaimedMoves.Remove(placeable.m_Guid);
                MoveIntoInstance(claim.Key, placeable, claim.Value);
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

            if (entry.active && target.MasterInterior.activeSelf)
            {
                SetObjectVisualState(placeable.gameObject, true);
                target.BoxSectorsSynced = false;
                SyncBoxSectors(target);
            }

            ModLogger.Info($"[PLACEABLE-LOAD] {target.Config.ResolvedInstanceId}: '{placeable.gameObject.name}' was taken from another building and put down here; moved over.");
        }

        private class PlaceableEntry
        {
            public string guid;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 scale;
            public bool active;
        }

        // Minimal reader for one placeable record. The mod writes these files itself, so a
        // full JSON library is not worth pulling in.
        private static PlaceableEntry ParseEntry(string block)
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
            catch { return null; }
        }

        private static string ExtractString(string source, string prefix, string suffix)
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
        private static float ExtractFloat(string source, string prefix)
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

        private void RestoreSceneSaveData(SeamlessInteriorInstance instance)
        {
            string currentSaveName = SaveGameSystem.m_CurrentSaveName;
            if (!string.IsNullOrEmpty(currentSaveName))
            {
                if (!string.IsNullOrEmpty(FireManagerStealerPatch.s_StolenFireData))
                {
                    RequestFireRestore();
                }
                // LoadSceneDataAdditive was removed.
                // Gear/Container/Placeable data is now managed entirely through JSON.
                // LoadSceneDataAdditive spawned extra gear from the game's own save data and
                // duplicated it against the JSON restore.
                // Fire data is handled separately by FireManagerStealerPatch.
            }
        }

        // ─── FIRES IN CLONE SCENES, ACROSS A SAVE/LOAD ───
        //
        // Only ONE restore may ever be in flight. Run() calls RequestFireRestore once per
        // building, and the stolen blob is a single shared payload that the restore
        // CONSUMES - so a second coroutine would find nothing and a first one running too
        // early would eat it before the rest of the region exists.
        private static bool s_FireRestorePending = false;

        // Cap on the wait below. A little longer than TryBatchUpdateEnvironment's own 30
        // second cap, so on a stalled load the fires are still restored into whatever did
        // get built instead of never being restored at all.
        private const float FIRE_RESTORE_MAXIMUM_WAIT = 35f;

        public static void RequestFireRestore()
        {
            if (s_FireRestorePending) return;

            s_FireRestorePending = true;
            MelonCoroutines.Start(DelayedFireRestore());
        }

        // Re-applies the fire data we stole, looping over every active clone.
        public static IEnumerator DelayedFireRestore()
        {
            // ─── WAIT FOR EVERY BUILDING, NOT FOR THREE FRAMES ───
            //
            // THE BUG THIS FIXES: this used to wait three frames and then consume the blob.
            // Run() is a per-building coroutine and cloning a region takes the better part
            // of ten seconds, so three frames after the FIRST building's RestoreSceneSaveData
            // only that one building existed. Its fires were registered and restored; the
            // blob was then cleared, and every building cloned after it - all fourteen of
            // them - got no fire data at all. Their stoves came back from the scene template
            // cold.
            //
            // In play that read as "I lit the stove in the camp office, saved and loaded
            // inside another building, and the camp office fire was out". It was never about
            // WHICH building the player saved in: the building that happened to be cloned
            // first kept its fire (the one the player saved inside is cloned first, which is
            // why the fire in front of them always looked fine) and every other one lost it.
            //
            // Waiting costs nothing the player can see: the screen is held black until every
            // instance is ready anyway - that is exactly what TryBatchUpdateEnvironment
            // releases - so this finishes inside the same load.
            float waited = 0f;
            while (waited < FIRE_RESTORE_MAXIMUM_WAIT)
            {
                if (AreAllInstancesReady() && !IsAnyCloningActive()) break;

                yield return new WaitForSeconds(0.25f);
                waited += 0.25f;
            }

            // A couple of frames on top, so the last building's fire objects have finished
            // waking up.
            yield return null;
            yield return null;

            if (!string.IsNullOrEmpty(FireManagerStealerPatch.s_StolenFireData))
            {
                string blob = FireManagerStealerPatch.s_StolenFireData;
                int registered = RegisterCloneFiresWithManager();

                yield return null;
                yield return null;

                if (s_DebugBounds)
                    ModLogger.Info($"[FIRE-RESTORE] Waited {waited:F2}s, {registered} clone fire objects registered with FireManager, applying fire data.");

                // Diagnostics (verbose only, see SeamlessInteriorsMod.FireDiagnostics.cs).
                DumpFireBlob(blob, "load");
                DumpFireState("before-load");

                // ─── NO SECOND FireManager.Deserialize ───
                //
                // This used to replay the whole blob through FireManager.Deserialize, on the
                // grounds that the game's own pass had run before the clones existed. Two
                // measurements retired that idea.
                //
                // 1. IT NEVER DID THE JOB. One load, three clone fires, one blob:
                //
                //      kayit-ani       CampOffice 'Fire' yaniyor=True durum=FullBurn  (saved fine)
                //      yukleme-oncesi  CampOffice 'Fire' elapsed=0.0  durum=Off
                //      yukleme-sonrasi CampOffice 'Fire' elapsed=0.0  durum=Off       <- untouched
                //      yukleme-oncesi  SafeHouseA 'Fire' elapsed=0.0
                //      yukleme-sonrasi SafeHouseA 'Fire' elapsed=115.8                <- updated
                //
                //    The only difference: the player had saved inside SafeHouseA, so its clone
                //    was active and every other clone was SetActive(false). Deserialize walks
                //    straight past a fire in a switched-off hierarchy - and here every building
                //    the player is not standing in is switched off. So the replay reached, at
                //    most, the one building that did not need it, and the fire in the building
                //    they came from went out every single time.
                //
                //    (The save was never at fault: the blob carries FullBurn, the elapsed
                //    seconds and the remaining life, exactly as it should.)
                //
                // 2. IT IS A WHOLE-WORLD REBUILD RUN A SECOND TIME. The game has already
                //    applied this same blob during the load. Deserialize creates a fresh fire
                //    for any record it cannot match, and a re-created fire does not carry the
                //    guid the record was written with - so the next save has two records where
                //    it had one. A save in this playthrough is already carrying four live
                //    fires stacked on each of four stove positions.
                //
                // What replaces it is below: the same per-fire restore the game itself uses,
                // applied to exactly the fires this mod owns, matched by guid, creating
                // nothing. PruneDuplicateFires then clears up what the old replay left behind.
                RestoreCloneFireStates(blob);
                PruneDuplicateFires();

                FireManagerStealerPatch.s_StolenFireData = "";

                // The same fires, straight after. Compared with the dump above this says
                // whether the restore actually reached them.
                DumpFireState("after-load");

                // A pruned duplicate is a destroyed object, so the "keep the closed clones
                // ticking" lists may be holding a reference to one.
                // (see SeamlessInteriorsMod.FrozenTime.cs)
                InvalidateClosedInteriorTimeCaches();
            }

            s_FireRestorePending = false;
        }

        // ─── FIRES STACKED ON TOP OF EACH OTHER ───
        //
        // Two fires cannot share a spot: a stove has one, a campfire occupies the ground it
        // stands on. So several Fire objects within a few centimetres of each other are
        // copies, and every one of them is written into the save on every write. A save in
        // this playthrough was carrying four on each of four stove positions - sixteen
        // records where there should have been four.
        //
        // WHAT IS SAFE TO REMOVE, AND NOTHING ELSE:
        //   * never a burning fire - whatever else is true, the player is using it;
        //   * never a fire inside a clone - those are this mod's own, and the whole fire
        //     restore above depends on them;
        //   * never the keeper, which is chosen to be the most "real" of the group.
        // Anything left is an unlit, unowned copy sitting inside another fire.
        private const float DUPLICATE_FIRE_RADIUS = 0.05f;

        private static int PruneDuplicateFires()
        {
            var managerFires = RealFires();
            if (managerFires == null || managerFires.Count < 2) return 0;

            var live = new List<Il2Cpp.Fire>(managerFires.Count);
            try
            {
                foreach (var fire in managerFires)
                    if (fire != null && fire.gameObject != null) live.Add(fire);
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[FIRE-DEDUP] The fire list could not be read: {exception.Message}");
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

                    if (IsFireStillAlive(dup)) continue;                       // in use
                    if (FindInstanceOwning(dup.transform) != null) continue;   // clone's own

                    string name = "?", parent = "ROOT";
                    try { name = dup.gameObject.name; } catch { }
                    try { if (dup.transform.parent != null) parent = dup.transform.parent.name; } catch { }

                    try
                    {
                        Il2Cpp.FireManager.RemoveFire(dup);
                        UnityEngine.Object.Destroy(dup.gameObject);
                        removed++;

                        ModLogger.Info($"[FIRE-DEDUP] Duplicate fire deleted: '{name}' parent={parent} pos=({anchor.x:F2},{anchor.y:F2},{anchor.z:F2})");
                    }
                    catch (System.Exception exception)
                    {
                        ModLogger.Warning($"[FIRE-DEDUP] '{name}' could not be deleted: {exception.Message}");
                    }
                }
            }

            if (removed > 0)
                ModLogger.Info($"[FIRE-DEDUP] {removed} overlapping duplicate fires cleaned up, {RealFires().Count} fires left in FireManager.");

            return removed;
        }

        // The most "real" member of a stack: one that is alight beats everything, then one
        // the mod owns, then one actually attached to a stove or a campfire, then anything
        // with a parent at all. A tie keeps the first, which is the oldest.
        private static int ChooseFireToKeep(List<Il2Cpp.Fire> group)
        {
            int best = 0;
            int bestScore = -1;

            for (int index = 0; index < group.Count; index++)
            {
                Il2Cpp.Fire fire = group[index];
                if (fire == null || fire.gameObject == null) continue;

                int score = 0;
                try { if (IsFireStillAlive(fire)) score += 8; } catch { }
                try { if (FindInstanceOwning(fire.transform) != null) score += 4; } catch { }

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
                catch { }

                if (score > bestScore) { bestScore = score; best = index; }
            }

            return best;
        }

        // ─── APPLYING THE SAVED FIRE STATE TO A CLOSED BUILDING'S FIRES ───
        //
        // What FireManager.Deserialize will not do for a switched-off clone, done here by
        // hand: the blob is split back into its per-fire records, each record is matched to
        // a clone fire by the guid the game itself wrote, and Fire.Deserialize - the game's
        // own per-fire restore, the same one FireManager would have called - is applied.
        //
        // Only fires the save says should be BURNING are touched, and only when they are
        // not. A fresh clone starts every fire Off, so that is the only direction the error
        // can go, and leaving everything else alone keeps this out of the way of whatever
        // the game did manage to restore.
        // With 'only' set, just that building: a pre-mod save's fire guids repeat in every
        // copy of the same template.
        private static int RestoreCloneFireStates(string blob, SeamlessInteriorInstance only = null)
        {
            if (string.IsNullOrEmpty(blob)) return 0;

            Dictionary<string, string> burning;
            try { burning = ParseBurningFireRecords(blob); }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[FIRE-RESTORE] Fire records could not be parsed: {exception.Message}");
                return 0;
            }

            if (burning.Count == 0) return 0;

            // Which fires actually need putting back, and which buildings they are in.
            var work = new List<KeyValuePair<Il2Cpp.Fire, string>>();
            var toOpen = new List<GameObject>();

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;
                if (only != null && instance != only) continue;

                bool needsThisOne = false;

                foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
                {
                    if (fire == null || fire.gameObject == null) continue;

                    string key = GetFireKey(fire);
                    if (string.IsNullOrEmpty(key)) continue;

                    string record;
                    if (!burning.TryGetValue(key, out record)) continue;

                    bool alreadyLit = false;
                    try { alreadyLit = fire.IsBurning(); } catch { }
                    if (alreadyLit) continue;

                    work.Add(new KeyValuePair<Il2Cpp.Fire, string>(fire, record));
                    needsThisOne = true;
                }

                // Only buildings that have something to put back are opened, and only for
                // the few statements below.
                if (needsThisOne && !instance.MasterInterior.activeSelf)
                    toOpen.Add(instance.MasterInterior);
            }

            if (work.Count == 0) return 0;

            int restored = 0;

            // NO yield, NO coroutine, NOTHING that can end the frame between these two
            // loops. A clone opened here must be shut again before Unity draws anything,
            // or the player sees the inside of a building they are standing outside of.
            // (The same one-frame open/close trick SaveInactiveSceneGearItems uses.)
            foreach (var gameObject in toOpen)
                if (gameObject != null) gameObject.SetActive(true);

            try
            {
                foreach (var entry in work)
                {
                    Il2Cpp.Fire fire = entry.Key;
                    if (fire == null || fire.gameObject == null) continue;

                    // THE CLONE OWNS THE POSITION, THE SAVE OWNS THE STATE.
                    //
                    // The record carries the world position the fire had in the PREVIOUS
                    // session, and a clone is re-aligned to its shell on every load - on the
                    // camp office the two are already a quarter of a metre apart. Letting the
                    // record move the fire would walk it out of its stove over a few loads,
                    // so the transform is put back exactly where the clone had it.
                    Vector3 position = fire.transform.position;
                    Quaternion rotation = fire.transform.rotation;

                    try
                    {
                        fire.Deserialize(entry.Value);
                        restored++;
                    }
                    catch (System.Exception exception)
                    {
                        ModLogger.Warning($"[FIRE-RESTORE] The state of '{fire.gameObject.name}' could not be applied: {exception.Message}");
                        continue;
                    }

                    fire.transform.position = position;
                    fire.transform.rotation = rotation;

                    if (s_DebugBounds)
                    {
                        bool lit = false; float life = 0f;
                        try { lit = fire.IsBurning(); } catch { }
                        try { life = fire.GetRemainingLifeTimeSeconds(); } catch { }

                        ModLogger.Info($"[FIRE-RESTORE] '{fire.gameObject.name}' relit: burning={lit} remainingLife={life:F1}s pos=({position.x:F2},{position.y:F2},{position.z:F2})");
                    }
                }
            }
            finally
            {
                foreach (var gameObject in toOpen)
                    if (gameObject != null) gameObject.SetActive(false);
            }

            ModLogger.Info($"[FIRE-RESTORE] {restored} fires in closed buildings restored ({toOpen.Count} buildings were opened for one frame to do it).");

            return restored;
        }

        // How a fire is addressed in the save. The game writes ObjectGuid's value as the
        // record's m_Guid, and on a clone that value lives in PDID rather than m_Guid -
        // both are accepted so neither spelling can miss.
        internal static string GetFireKey(Il2Cpp.Fire fire)
        {
            try
            {
                var objectGuid = fire.GetComponent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) objectGuid = fire.GetComponentInParent<Il2Cpp.ObjectGuid>();
                if (objectGuid == null) return null;

                string modGuid = ModGuid(objectGuid);
                if (!string.IsNullOrEmpty(modGuid)) return modGuid;
                return objectGuid.PDID;
            }
            catch { return null; }
        }

        private const string FIRE_REC_PAYLOAD = "\"m_SearializedFire\":\"";
        private const string FIRE_REC_GUID = "\",\"m_Guid\":\"";

        // The blob is one record after another, each laid out as
        //   "m_SearializedFire":"<escaped per-fire json>","m_Guid":"<guid>"
        // and the separator cannot occur inside the payload (there it is escaped), so the
        // pair can be lifted out without a JSON parser.
        private static Dictionary<string, string> ParseBurningFireRecords(string blob)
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

        // FireManager only knows the fires that were registered with it, and that list is
        // the ONLY thing FireManager.Serialize walks. A clone fire missing from it is
        // invisible twice over: it cannot be matched when the saved data is applied, and it
        // is not written into the next save at all - so it would be gone after the save
        // AFTER this one, even if it looked fine now.
        public static int RegisterCloneFiresWithManager()
        {
            int added = 0;

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;

                // includeInactive: a closed clone is switched off, and its stove still has
                // to be in the list.
                var allFires = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true);
                foreach (var fire in allFires)
                    if (fire != null && !RealFires().Contains(fire)) { Il2Cpp.FireManager.AddFire(fire); added++; }

                var allWoodStoves = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.WoodStove>(true);
                foreach (var woodStove in allWoodStoves)
                    if (woodStove != null && !RealWoodStoves().Contains(woodStove)) { Il2Cpp.FireManager.AddWoodStove(woodStove); added++; }

                var allCampfires = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Campfire>(true);
                foreach (var campfire in allCampfires)
                    if (campfire != null && !RealCampfires().Contains(campfire)) { Il2Cpp.FireManager.AddCampfire(campfire); added++; }
            }

            return added;
        }

        // Fire.Serialize reads m_HeatSource unchecked, and only Fire.Awake sets it; a fire in a clone
        // never switched on throws and the whole region's fire data is lost from the save (player log 2026-10-25).
        public static void PrepareFiresForSave()
        {
            var fires = RealFires();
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
        private static void DisableInteriorContainerSerialization(GameObject interiorRoot)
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
        private static string GetInactiveSceneGearEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_inactive_scene_gear.json");
        }

        public static void SaveAllInactiveSceneGearItems()
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                SaveInactiveSceneGearItems(instance);
            }
        }

        private static bool IsInsideContainer(Transform transform, Transform stopAt)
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

        private static bool IsHierarchyActiveUpTo(Transform transform, Transform stopAt)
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
            if (!IsGearSaveFilterEnabled) return true;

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
            string guid = ModGuid(guidComponent);
            bool active = gear.gameObject.activeSelf;

            Vector3 relativePosition = interiorTransform.InverseTransformPoint(gear.transform.position);
            Quaternion relativeRotation = Quaternion.Inverse(interiorTransform.rotation) * gear.transform.rotation;
            Vector3 scl = gear.transform.localScale;

            string serialized = null;
            try
            {
                serialized = gear.SerializeToString();
            }
            catch (System.Exception exception)
            {
                if (s_DebugBounds)
                    ModLogger.Warning($"[GEAR-SAVE] SerializeToString error: {gearName} - {exception.Message}");
            }

            string entry = $"{{\"name\":\"{gearName}\",\"guid\":\"{guid}\",\"px\":{relativePosition.x:R},\"py\":{relativePosition.y:R},\"pz\":{relativePosition.z:R},\"rx\":{relativeRotation.x:R},\"ry\":{relativeRotation.y:R},\"rz\":{relativeRotation.z:R},\"rw\":{relativeRotation.w:R},\"sx\":{scl.x:R},\"sy\":{scl.y:R},\"sz\":{scl.z:R},\"a\":{(active ? "true" : "false")}";

            if (!string.IsNullOrEmpty(serialized))
                entry += $",\"s\":\"{EscapeJson(serialized)}\"";

            return entry + "}";
        }

        public static void SaveInactiveSceneGearItems(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null || !instance.RunCompleted) return;
            if (!CanPersistContent(instance)) return;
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

            // ─── Gear inside the bounds but not a child (dropped items, items on a stove) ───
            //
            // PERFORMANCE: see the same pattern in SavePlaceablePositions. The scene scan is
            // shared across all buildings, the coarse AABB pre-filter drops almost every
            // object on the first line, and the clone scene is only SetActive-toggled when
            // there really is a borderline candidate.
            int extraCount = 0;
            Transform masterTransform = instance.MasterInterior.transform;

            Bounds filter;
            bool hasFilter = TryGetWorldFilterBounds(instance, out filter);
            List<Il2Cpp.GearItem> pending = null;

            var allSceneGear = SceneScan.GearAll();
            foreach (var gear in allSceneGear)
            {
                if (gear == null || gear.gameObject == null) continue;

                Vector3 position = gear.transform.position;
                StrayVerdict verdict = ClassifyStray(instance, hasFilter, filter, position, gear.transform);
                if (verdict == StrayVerdict.Outside) continue;

                if (gear.transform.IsChildOf(masterTransform)) continue; // already saved above
                if (IsPlayerOrInventory(gear.transform)) continue; // in the player's hands
                if (IsOnExteriorShell(gear.transform)) continue; // outdoor scenery

                // Only items truly standing in the world (see ShouldPersistGear).
                // A disabled item was picked up, is in a container, or was eliminated.
                //
                // NOTE: only items inside THIS building are counted - otherwise the disabled
                // items of the other 14 clones in the scene were counted too and the log
                // showed a meaningless figure like ~900 for every building.
                if (IsGearSaveFilterEnabled && !gear.gameObject.activeInHierarchy)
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

            entries.AddRange(instance.OrphanGearEntries);
            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            SaveStore.Write(path, json);

            // Reported at normal level - see the same note in SavePlaceablePositions.
            // These items were lying OUTSIDE the clone and have just been written into
            // this building's file; on the next load they will be destroyed from the
            // world and respawned inside the building.
            if (extraCount > 0)
                ModLogger.Info($"[GEAR-SAVE] {instance.Config.ResolvedInstanceId}: {extraCount} items from outside the clone were adopted.");

            // Saved = items standing in the world. Skipped = container contents, items the
            // player took and eliminated loot candidates (see ShouldPersistGear).
            if (s_DebugBounds)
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

        private static bool AppendGearEntry(Il2Cpp.GearItem gear, Transform interiorTransform,
                                            List<string> entries, HashSet<string> savedPositions)
        {
            string positionKey = BuildGearPositionKey(gear, interiorTransform);
            if (!savedPositions.Add(positionKey)) return false; // de-duplication

            entries.Add(BuildGearEntryJson(gear, interiorTransform));

            if (s_DebugBounds)
                ModLogger.Info($"[GEAR-SAVE] EXTRA object: {gear.gameObject.name} parent={gear.transform.parent?.name ?? "ROOT"} posKey={positionKey}");

            return true;
        }

        // ─── Restoring saved gear (for items lost across a game restart) ───
        private class GearSaveEntry
        {
            public string name;
            public string guid;
            public Vector3 position;
            public Quaternion rotation;
            public Vector3 scale;
            public bool active = true;
            // The output of the game's own GearItem.SerializeToString(). Older save files
            // do not have this field; it then stays null and only the transform is
            // restored (the old behaviour).
            public string serialized;
        }

        // Marks the start of a record in the gear save file.
        // Since the quotes inside the escaped "s" data appear as \", this sequence can
        // NEVER occur inside a data body - it can safely be used to find record boundaries.
        private const string GEAR_ENTRY_MARKER = "{\"name\":\"";

        private static List<GearSaveEntry> ParseGearFile(string json)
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
                    int stateEnd = FindClosingQuote(json, stateStart);
                    if (stateEnd < 0) break;

                    head = json.Substring(start + 1, stateIndex - start - 1);
                    serialized = UnescapeJson(json.Substring(stateStart, stateEnd - stateStart));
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
            catch { return null; }
        }

        // Prefab names Addressables could not resolve. Retrying a miss costs a full
        // synchronous load attempt and always fails again, so each dead name is only
        // ever paid for once per session.
        private static readonly HashSet<string> s_MissingGearPrefabs = new HashSet<string>();

        // Prefab names already requested this session, so a second building holding the
        // same items does not queue them again.
        private static readonly HashSet<string> s_WarmedGearPrefabs = new HashSet<string>();

        // Strips "(Clone)" and any " (2)" suffix to get the Addressables key.
        private static string CleanGearPrefabName(string raw)
        {
            string cleanName = raw.Replace("(Clone)", "").Trim();
            int parenIndex = cleanName.LastIndexOf(" (");
            if (parenIndex > 0 && cleanName.EndsWith(")"))
                cleanName = cleanName.Substring(0, parenIndex).Trim();
            return cleanName;
        }

        // Asks Addressables for every distinct prefab this restore will need, all at
        // once and without blocking, then waits for them together. See the call site for
        // why this matters so much.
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

        // Synchronous wrapper, kept so every existing call site behaves exactly as
        // before. Draining the enumerator ignores its yields, so the whole restore
        // still finishes inside one frame.
        public static void RestoreInactiveSceneGearItems(SeamlessInteriorInstance instance)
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
                if (s_DebugBounds)
                    ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName} gear save file not found, skipping.");
                yield break;
            }

            string fileText = SaveStore.Read(path);
            var savedEntries = ParseGearFile(fileText);

            if (savedEntries.Count == 0)
            {
                // AN EMPTY FILE IS MEANINGFUL, NOT A REASON TO BAIL OUT.
                //
                // It means the player stripped this building bare. The clone was just
                // rebuilt from the scene template, so it is standing there full of raw
                // template loot; returning here would hand that loot straight back and
                // the emptied house would refill itself on every load. The cleanup below
                // has to run so the template loot is cleared - the spawn loop then simply
                // has nothing to spawn. (The same reasoning is spelled out further down
                // for the ghost-record case.)
                //
                // GUARD: a file that clearly HAS records but parsed to none is corrupt,
                // not empty. Wiping the building's contents on a parse failure would be
                // unrecoverable, so that case keeps the old bail-out.
                if (fileText.IndexOf(GEAR_ENTRY_MARKER, System.StringComparison.Ordinal) >= 0)
                {
                    ModLogger.Warning($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: the gear file could not be read (a save appears to exist but could not be parsed), the items are being left alone.");
                    KeepUnreadableEntry(path);
                    instance.GearSaveBlocked = true;
                    yield break;
                }

                if (s_DebugBounds)
                    ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName} has no saved gear, the template loot will be cleared.");
            }

            Transform interiorTransform = instance.MasterInterior.transform;

            // Every record starts as an orphan; it is taken off the list once it stands in the clone.
            instance.OrphanGearEntries.Clear();
            foreach (var gearSaveEntry in savedEntries)
                if (gearSaveEntry != null && (gearSaveEntry.active || !IsGearSaveFilterEnabled)) instance.OrphanGearEntries.Add(GearRecordJson(gearSaveEntry));

            // BACKWARDS COMPATIBILITY / CLEANUP: old save files also hold container
            // contents, items the player took and eliminated loot candidates, as "disabled"
            // (a:false). Those were respawned into the scene on every load and grew the file
            // forever. Disabled records are now skipped - container contents come back
            // through RestoreContainerData anyway.
            int ghostCount = IsGearSaveFilterEnabled
                ? savedEntries.RemoveAll(gearSaveEntry => gearSaveEntry != null && !gearSaveEntry.active)
                : 0;
            if (ghostCount > 0)
                ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: {ghostCount} disabled (ghost) records skipped - container contents/taken items/filtered-out loot.");

            // NOTE: the cleanup below MUST run even when savedEntries ends up empty -
            // otherwise the raw loot from the scene template stays in place.

            // Delete every existing GearItem in the clone scene before restoring
            // (de-duplication). DestroyImmediate is used because Destroy is deferred and
            // would clash with the gear spawned in the same frame.
            //
            // CONTAINER CONTENTS ARE LEFT ALONE: RestoreContainerData owns them
            // (Container.Deserialize overwrites the existing contents). Deleting them here
            // would lose the contents entirely whenever a container does not match the save.
            var existingGear = InteriorScan.Gear(instance.MasterInterior);
            int deletedCount = 0;
            foreach (var gear in existingGear)
            {
                if (gear == null || gear.gameObject == null) continue;
                if (IsGearSaveFilterEnabled && IsInsideContainer(gear.transform, interiorTransform)) continue;

                UnityEngine.Object.DestroyImmediate(gear.gameObject);
                deletedCount++;
            }

            // Loose gear in the room is never destroyed here: what this save did not record, the game's
            // own save brought back. Exact copies of recorded items are removed by identity after the
            // restore (PurgeLeakedCloneGearDuplicates).

            // DestroyImmediate changed the hierarchy INSTANTLY: the shared scan cache now
            // holds dead references and has to be refreshed.
            SceneScan.InvalidateVolatile();

            if (s_DebugBounds)
                ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: {deletedCount} existing gear items deleted (duplicate prevention).");

            // ─── WARM THE ASSET CACHE FIRST ───
            //
            // Spawning an item loads its prefab through Addressables SYNCHRONOUSLY. Cold,
            // that costs tens of milliseconds each; warm, well under one. Measured on a
            // real save: the same 736 items took 48.7 seconds on the first load and 1.5
            // seconds on the second, purely because of this.
            //
            // A building holds many copies of few prefabs, so asking for the DISTINCT
            // names up front - asynchronously, all at once, while the frames keep
            // running - turns almost all of those cold loads into warm ones.
            //
            // The handles are intentionally not released: the items about to be spawned
            // reference these very assets, and the game keeps gear prefabs loaded for the
            // session anyway.
            if (spread)
            {
                IEnumerator warm = WarmGearPrefabs(savedEntries);
                while (warm.MoveNext()) yield return warm.Current;
                if (instance.MasterInterior == null) yield break;
            }

            int restoredCount = 0;
            int failedCount = 0;
            int statefulCount = 0;
            var unspawned = new List<string>();

            foreach (var entry in savedEntries)
            {
                // Frame spreading: only active when the caller asked for it (the lazy
                // hydration path). The synchronous wrapper drains this enumerator, so
                // these yields cost nothing there.
                //
                // Budget rather than a fixed count: spawn cost per item varies by two
                // orders of magnitude depending on whether Addressables has the asset
                // warm (see FrameBudget).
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
                    ModLogger.Warning($"[GEAR-RESTORE] '{entry.name}' could not be created: {exception.Message}");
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

            ModLogger.Info($"[GEAR-RESTORE] {instance.Config.InteriorSceneBaseName}: {restoredCount} gear items restored ({statefulCount} with state data), {failedCount} could not be created and were kept in the save (total records: {savedEntries.Count})");
        }

        // One saved loose item back into the clone; null when it could not be created.
        private static GameObject SpawnGearRecord(SeamlessInteriorInstance instance, GearSaveEntry entry, Transform interiorTransform, ref bool stateful)
        {
            // Strip "(Clone)" and the trailing numbers from the name to get the
            // Addressables key. Shared with the warm-up above so both ask for
            // exactly the same key - a mismatch there would warm the wrong asset and
            // leave every spawn cold.
            string cleanName = CleanGearPrefabName(entry.name);

            GameObject spawned = null;

            // 1) PREFERRED: the game's own "spawn + deserialize" path.
            //    It also restores the item's internal state (condition, decay,
            //    liquid/food state and the CookingPotItem data). A plain Instantiate
            //    resets the item to its prefab defaults and, for instance, the water
            //    boiling in the pot on the stove disappears.
            if (!string.IsNullOrEmpty(entry.serialized))
            {
                try
                {
                    var gearItem = Il2Cpp.GearItem.InstantiateAndDeserializeGearItem(
                        cleanName,
                        entry.serialized,
                        instance.MasterInterior.transform,
                        false,   // applyPositioningFix: the position is set by us below
                        false);  // instantiatedInContainer: not inside a container

                    if (gearItem != null) spawned = gearItem.gameObject;
                }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[GEAR-RESTORE] Stateful spawn failed ({cleanName}): {exception.Message} - falling back to a plain spawn.");
                    spawned = null;
                }

                if (spawned != null) stateful = true;
            }

            // 2) FALLBACK: the old path - prefab + transform only.
            //    Used when the record has no "s" field (an old file) or the
            //    deserializing spawn failed.
            if (spawned == null)
            {
                GameObject prefab = null;

                // A name Addressables has already failed on is not retried. Each miss
                // costs a full synchronous WaitForCompletion, and the same handful of
                // dead prefab names recurs in every building and on every load.
                if (!s_MissingGearPrefabs.Contains(cleanName))
                {
                    try
                    {
                        var handle = UnityEngine.AddressableAssets.Addressables.LoadAssetAsync<GameObject>(cleanName);
                        handle.WaitForCompletion();
                        if (handle.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded && handle.Result != null)
                            prefab = handle.Result;
                    }
                    catch { }

                    if (prefab == null) s_MissingGearPrefabs.Add(cleanName);
                }

                if (prefab == null)
                {
                    if (s_DebugBounds)
                        ModLogger.Info($"[GEAR-RESTORE] PREFAB NOT FOUND: {cleanName} (original: {entry.name})");
                    return null;
                }

                spawned = UnityEngine.Object.Instantiate(prefab);

                // The record says this item is standing here, so the prefab's spawn
                // chance must not get a say once the building opens (see
                // PreRollGearSpawnChance). The stateful path above carries the flag in
                // its serialized data.
                var spawnedGear = spawned.GetComponent<Il2Cpp.GearItem>();
                if (spawnedGear != null) spawnedGear.m_RolledSpawnChance = true;
            }

            // The stored position is clone-local, so convert it to world space.
            Vector3 worldPosition = interiorTransform.TransformPoint(entry.position);
            Quaternion worldRotation = interiorTransform.rotation * entry.rotation;

            // Saved after it fell through the room (see FreezeGearPhysics): put back at the door.
            Bounds room;
            Vector3 entryPoint;
            bool relocated = false;
            if (TryGetWorldFilterBounds(instance, out room) && worldPosition.y < room.min.y - 10f && TryGetRoomEntryPoint(instance, out entryPoint))
            {
                ModLogger.Info($"[GEAR-RESTORE] {instance.Config.ResolvedInstanceId}: '{entry.name}' was saved after falling under the room (y {worldPosition.y:F0}); put back by the door.");
                worldPosition = entryPoint;
                relocated = true;
            }

            if (spawned.transform.parent != instance.MasterInterior.transform)
                spawned.transform.SetParent(instance.MasterInterior.transform, true);

            spawned.transform.position = worldPosition;
            spawned.transform.rotation = worldRotation;

            // A zero scale means the record has none - leave what the game's own
            // deserialize produced. Items attached to a place point on a shelf or a
            // workbench inherit that anchor's scale, and overwriting it with 1 makes
            // them balloon. (Records the mod writes itself always carry a real scale.)
            if (entry.scale.sqrMagnitude > 1e-8f)
                spawned.transform.localScale = entry.scale;

            spawned.SetActive(entry.active);
            FreezeGearPhysics(spawned.GetComponent<Il2Cpp.GearItem>());
            // The entry point stands at head height: lowered onto the floor now, or once its colliders are on.
            if (relocated && !TrySettleOnRoomFloor(instance, spawned)) instance.GearToSettle.Add(spawned);

            // The GUID has to be restored too, otherwise the item is seen as a new
            // object on the next save.
            if (!string.IsNullOrEmpty(entry.guid))
            {
                var guidComponent = spawned.GetComponent<Il2Cpp.ObjectGuid>();
                if (guidComponent == null) guidComponent = spawned.AddComponent<Il2Cpp.ObjectGuid>();
                SetModGuid(guidComponent, entry.guid);
            }

            if (s_DebugBounds)
                ModLogger.Info($"[GEAR-RESTORE] SPAWNED: {entry.name} worldPos={worldPosition} stateful={(!string.IsNullOrEmpty(entry.serialized))}");
            return spawned;
        }

        // Onto the highest surface of the room under the item; false while the room has no live collider there.
        internal static bool TrySettleOnRoomFloor(SeamlessInteriorInstance instance, GameObject gameObject)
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
            if (doors != null && doors.Count > 0 && doors[0] != null) point = ParkedInteriorPoint(instance, doors[0].EntryPosition);
            else if (instance.Config.EntrySpawnPosition != Vector3.zero) point = ParkedInteriorPoint(instance, instance.Config.EntrySpawnPosition);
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
                entry += $",\"s\":\"{EscapeJson(gearSaveEntry.serialized)}\"";
            return entry + "}";
        }

        // ─── Saving/loading the container data of a clone scene ───
        private static string GetContainerEntryName(SeamlessInteriorInstance instance)
        {
            return GetInstanceEntryName(instance, "_containers.json");
        }

        public static void SaveAllContainerData()
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                SaveContainerData(instance);
            }
        }

        public static void SaveContainerData(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null || !instance.RunCompleted) return;
            if (instance.ContainerSaveBlocked) return;
            if (!CanPersistContent(instance)) return;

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

                // The name+index key is kept so files written by older versions of the mod
                // still load, but it is NO LONGER what the restore matches on. See the
                // note above RestoreContainerDataRoutine: enumeration order is not stable
                // once the player can put their own containers in the building.
                string matchKey = $"{containerName}###{nameIndex}";

                string serialized = "";
                try
                {
                    serialized = container.Serialize();
                }
                catch (System.Exception exception)
                {
                    if (s_DebugBounds)
                        ModLogger.Warning($"[CONTAINER-SAVE] Serialize error: {matchKey} - {exception.Message}");
                    continue;
                }

                if (string.IsNullOrEmpty(serialized)) continue;

                // Position in clone-local space - the identity the restore actually uses.
                Vector3 localPosition = interiorTransform.InverseTransformPoint(container.transform.position);

                // JSON-safe: escape the quotes and newlines inside the serialized data.
                string escapedData = serialized.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
                entries.Add($"{{\"key\":\"{EscapeJson(matchKey)}\",\"n\":\"{EscapeJson(CleanGearName(containerName))}\"," +
                            $"\"px\":{localPosition.x:R},\"py\":{localPosition.y:R},\"pz\":{localPosition.z:R}," +
                            $"\"data\":\"{escapedData}\"}}");

                if (s_DebugBounds)
                    ModLogger.Info($"[CONTAINER-SAVE] Saved: {matchKey} dataLen={serialized.Length}");
            }

            entries.AddRange(instance.OrphanContainerEntries);
            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            SaveStore.Write(path, json);

            if (s_DebugBounds)
                ModLogger.Info($"[CONTAINER-SAVE] {instance.Config.InteriorSceneBaseName}: {entries.Count} containers saved: {path}");
        }

        // Synchronous wrapper - see RestoreInactiveSceneGearItems for the rationale.
        public static void RestoreContainerData(SeamlessInteriorInstance instance)
        {
            var routine = RestoreContainerDataRoutine(instance, false);
            while (routine.MoveNext()) { }
        }

        // ─────────────────────────────────────────────────────────────────
        // MATCHING A SAVED CONTAINER TO A CONTAINER IN THE CLONE
        //
        // This used to be keyed on "<name>###<index>", where the index counted equal
        // names in GetComponentsInChildren order. That works only while the set of
        // containers is fixed - and it is not. A player's base is full of containers
        // THEY put there: crates, lockers, suitcases, and the drawers built into placed
        // furniture. Those are created by the restore itself, and some of them the game
        // respawns from its own save first, so the order they appear in the hierarchy
        // differs from one load to the next.
        //
        // When the order shifts, every index past the shift points at the wrong
        // container and the contents are poured into the wrong box or dropped entirely.
        // On a real save this emptied almost an entire building on the first reload.
        //
        // Position is the stable identity - it is what the game's own lookup uses
        // (ContainerManager.FindContainerByPosition), and the pre-mod import matched 59
        // of 59 containers on it while matching 0 on guid. So position comes first,
        // name+nearest second, and the old key only as a fallback for files written
        // before this change.
        // ─────────────────────────────────────────────────────────────────
        private class ContainerRecord
        {
            public string key;
            public string name;
            public Vector3 position;
            public bool hasPosition;
            public string data;
            public string raw;   // the record as written, for carrying it forward unmatched
        }

        // Tolerance for calling two container positions the same object. The clone is an
        // exact copy of the scene and the furniture is put back before this runs, so this
        // only has to absorb float round-tripping.
        private const float CONTAINER_RESTORE_RADIUS = 0.25f;

        // Looser radius for the "same prefab, nearest one" fallback.
        private const float CONTAINER_RESTORE_NAME_RADIUS = 3.0f;

        private static List<ContainerRecord> ParseContainerFile(string json)
        {
            var result = new List<ContainerRecord>();

            foreach (var element in SplitJsonArray(json))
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
        private static string ExtractEscapedField(string element, string field)
        {
            string marker = "\"" + field + "\":\"";
            int index = element.IndexOf(marker, System.StringComparison.Ordinal);
            if (index < 0) return null;

            int start = index + marker.Length;
            int end = FindClosingQuote(element, start);
            if (end < 0) return null;

            return UnescapeJson(element.Substring(start, end - start));
        }

        public static IEnumerator RestoreContainerDataRoutine(SeamlessInteriorInstance instance, bool spread)
        {
            if (instance.MasterInterior == null) yield break;

            string path = GetContainerEntryName(instance);
            if (path == null || !SaveStore.Exists(path))
            {
                if (s_DebugBounds)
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
                if (s_DebugBounds)
                    ModLogger.Info($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName}: no container data in the file.");
                yield break;
            }

            // The clone's containers, described the same three ways the file describes them.
            Transform interiorTransform = instance.MasterInterior.transform;
            var containers = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Container>(true);

            var keys = new string[containers.Length];
            var names = new string[containers.Length];
            var positions = new Vector3[containers.Length];
            var claimed = new bool[containers.Length];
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
                names[index] = CleanGearName(containerName);
                positions[index] = interiorTransform.InverseTransformPoint(container.transform.position);
            }

            // Assign every record to a container, strongest evidence first, so a weak
            // match can never steal a container a stronger one needs.
            var target = new int[records.Count];
            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++) target[recordIndex] = -1;

            int byPosition = 0, byKey = 0, byName = 0, missed = 0;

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

            // 3) Same prefab, nearest one. A container that moved slightly is far better
            //    served by putting its contents in the same kind of box a metre away than
            //    by losing them.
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

            int restoredCount = 0;
            double worstMilliseconds = 0; string worstKey = null; int worstItems = 0;

            for (int recordIndex = 0; recordIndex < records.Count; recordIndex++)
            {
                int index = target[recordIndex];
                if (index < 0)
                {
                    missed++;
                    instance.OrphanContainerEntries.Add(records[recordIndex].raw);
                    if (s_DebugBounds)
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

                    if (s_DebugBounds)
                        ModLogger.Info($"[CONTAINER-LOAD] RESTORED: {keys[index]} loadedItems={loadedItems.Count}");
                }
                catch (System.Exception exception)
                {
                        ModLogger.Warning($"[CONTAINER-LOAD] Deserialize error: {keys[index]} - {exception.Message}");
                    instance.OrphanContainerEntries.Add(records[recordIndex].raw);
                }

                // Frame spreading (lazy hydration path only).
                //
                // ONE CONTAINER PER FRAME, UNCONDITIONALLY. Deserializing a container
                // spawns everything inside it in a single call that cannot be split, and
                // a well used base has containers holding a couple of hundred items -
                // over 200KB of save data for one of them. Asking the frame budget
                // afterwards is too late: the frame is already gone.
                if (spread)
                {
                    yield return null;
                    if (instance.MasterInterior == null) yield break;
                }
            }

            if (worstKey != null)
                ModLogger.Info($"[PERF-CONTAINER] {instance.Config.ResolvedInstanceId}: most expensive '{worstKey}' {worstItems} items, {worstMilliseconds:F1} ms");

            if (missed > 0 || s_DebugBounds)
            {
                ModLogger.Info($"[CONTAINER-LOAD] {instance.Config.InteriorSceneBaseName}: {restoredCount}/{records.Count} containers restored (position={byPosition}, old key={byKey}, name={byName}), {missed} did not match. The clone has {containers.Length} containers.");
            }
        }

        // Helper: decides whether a non-child item (dropped on the floor, placed on a table)
        // is inside the clone scene.
        //
        // FIX: only a raycast used to be used, with its origin lifted 2.5m. For items on a
        // table or shelf that origin ends up above the ceiling, the ceiling ray is missed
        // and the item looked like it was "outside" - which is why those items were not
        // hidden when the player went out and appeared to float in mid-air.
        //
        // The purely geometric volume test now comes FIRST (it needs no raycast and no
        // collider and is unaffected by height), with the raycast as a backup.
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

                    // INSIDE THE VOLUME IS NOT ENOUGH.
                    //
                    // The volume is an axis-aligned box around a building that is not
                    // axis aligned, so it reaches past the walls. Meat left by the door,
                    // a bed against the outside wall, a rock cache by the corner - all of
                    // them sit inside the box while being unmistakably outdoors, and
                    // claiming them meant they were pulled into the clone and vanished
                    // from the world the moment the player walked away.
                    //
                    // A ROOF ALONE DOES NOT SETTLE IT either: the clone carries the
                    // building's own roof, and its eaves hang out past the walls, so
                    // something standing against the wall does have clone geometry
                    // overhead. What it does NOT have is clone FLOOR underneath - it is
                    // standing on the region's terrain.
                    //
                    // So both are required. The old objection to the floor test was the
                    // 2.5m ray origin, which cleared low ceilings; at the 0.15m item lift
                    // an object on a table still finds the floor, because the ray passes
                    // through gear and placeables on its way down.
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
