using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Saves and restores the furniture and decorations of a room.
    internal static class RoomPlaceableSave
    {
        // Each building's data now lives in its own file, named after its instance id.
        internal static string GetPlaceableEntryName(SeamlessInteriorInstance instance)
        {
            return SaveData.GetInstanceEntryName(instance, "_placeables.json");
        }

        // Global save trigger (called from the Harmony patch).
        public static void SaveAllPlaceablePositions()
        {
            CarriedDecorations.SaveCarriedOrigins();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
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

            var placeablesInInterior = ModServices.InteriorScan.Placeables(instance.MasterInterior);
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
            entries.Add($"{{\"g\":\"{StableGuids.StableGuidMarker}\"}}");

            string json = "[\n" + string.Join(",\n", entries) + "\n]";
            ModServices.Saves.Write(path, json);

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
            var allPlaceables = ModServices.SceneScan.PlaceablesAll();
            movedCount = 0;

            Bounds filter;
            bool hasFilter = InteriorQueries.TryGetWorldFilterBounds(instance, out filter);
            List<Il2CppTLD.Placement.Placeable> pending = null;
            strays = new List<Il2CppTLD.Placement.Placeable>();

            foreach (var placeable in allPlaceables)
            {
                if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (savedGuids.Contains(placeable.m_Guid) && !IsArrivedTwin(instance, placeable)) continue;

                Vector3 position = placeable.transform.position;
                StrayVerdict verdict = InteriorQueries.ClassifyStray(instance, hasFilter, filter, position, placeable.transform);
                if (verdict == StrayVerdict.Outside) continue;

                // NEVER touch objects on the player, in their hands, in their inventory or
                // under WorldView.
                if (InteriorQueries.IsPlayerOrInventory(placeable.transform)) continue;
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
            return SaveData.GetInstanceEntryName(instance, "_spawn_placeables.json");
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
            foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
                if (placeable != null) instance.OwnPlaceableObjects.Add(placeable.GetInstanceID());
        }

        // The game gives the furniture its guids after the room is first switched on, so they are read before a record is compared with them.
        private static void RememberOwnPlaceableGuids(SeamlessInteriorInstance instance)
        {
            foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
                if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid) && IsRoomsOwnObject(instance, placeable))
                    instance.OwnPlaceableGuids.Add(placeable.m_Guid);
        }

        // A guid some house was built with: another piece carrying it would be taken for that house's own.
        private static bool IsHouseFurnitureGuid(string guid)
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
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
                && !ModServices.InteriorRegistry.IsUnderAnyMasterInterior(placeable.transform) && !IsUnderPristineTemplate(placeable.transform);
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
            var all = new List<Il2CppTLD.Placement.Placeable>(ModServices.InteriorScan.Placeables(instance.MasterInterior));
            // What stands in the room but outside its hierarchy is saved in full too.
            all.AddRange(strays);
            var bestByGuid = BestPlaceablePerGuid(all);

            foreach (var placeable in all)
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (bestByGuid[placeable.m_Guid] != placeable) continue;
                if (!IsSpawnedPlaceable(instance, placeable)) continue;
                if (InteriorQueries.IsPlayerOrInventory(placeable.transform)) continue;

                Vector3 localPosition = interiorTransform.InverseTransformPoint(placeable.transform.position);
                string identity = $"{SaveText.CleanGearName(placeable.gameObject.name)}_{localPosition.x:F2}_{localPosition.y:F2}_{localPosition.z:F2}";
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
                    entries.Add($"{{\"g\":\"{SaveText.EscapeJson(placeable.m_Guid)}\",\"d\":\"{SaveText.EscapeJson(serialized)}\"{extra}}}");
                }
                catch (System.Exception exception)
                {
                    if (ModLogger.IsVerbose)
                        ModLogger.ErrorOnce($"[SPAWN-PLACEABLE-SAVE] '{placeable.gameObject.name}' could not be saved", exception);
                }
            }

            entries.AddRange(instance.OrphanSpawnEntries);
            ModServices.Saves.Write(path, "[\n" + string.Join(",\n", entries) + "\n]");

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
            bool hasRoomArea = InteriorQueries.TryGetWorldFilterBounds(instance, out roomArea);

            foreach (var placeable in ModServices.SceneScan.PlaceablesAll())
            {
                if (placeable == null || placeable.gameObject == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (!instance.RoomPlaceableGuids.Contains(placeable.m_Guid) || !IsRoomsOwnObject(instance, placeable)) continue;
                if (placeable.transform.IsChildOf(roomTransform)) continue;
                if (!placeable.gameObject.activeInHierarchy) continue;
                if (hasRoomArea && !roomArea.Contains(placeable.transform.position)) continue;
                if (InteriorQueries.IsPlayerOrInventory(placeable.transform)) continue;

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
            if (path == null || !ModServices.Saves.Exists(path)) yield break;

            string json;
            try { json = ModServices.Saves.Read(path); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] RestoreSpawnedPlaceablesRoutine failed", exception); yield break; }

            var elements = SaveText.SplitJsonArray(json);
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
                if (spread && ModServices.FrameBudget.Exceeded())
                {
                    yield return null;
                    if (instance.MasterInterior == null) yield break;
                }

                string guid = SaveText.ExtractString(element, "\"g\":\"", "\"");
                if (string.IsNullOrEmpty(guid)) continue;
                if (!seenGuids.Add(guid)) continue;

                int dataIndex = element.IndexOf("\"d\":\"", System.StringComparison.Ordinal);
                if (dataIndex < 0) continue;
                int dataStart = dataIndex + 5;
                int dataEnd = SaveText.FindClosingQuote(element, dataStart);
                if (dataEnd < 0) continue;

                string serialized = SaveText.UnescapeJson(element.Substring(dataStart, dataEnd - dataStart));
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

            if (applied > 0) ModServices.SceneScan.InvalidateVolatile();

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
            foreach (var renderer in ModServices.InteriorScan.Renderers(gameObject))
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

            foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (string.IsNullOrEmpty(placeable.m_Guid)) continue;
                if (!instance.SpawnedShouldBeActive.Contains(placeable.m_Guid)) continue;
                if (ModServices.PlayerRefs.IsPlayerRoot(placeable.transform.root)) continue;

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
            return RoomContainerSave.ExtractEscapedField(serialized, "m_Name");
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
                if (!placeable.transform.IsChildOf(interiorTransform) && !InteriorQueries.IsUnderPlacementRoot(placeable.transform))
                {
                    ModLogger.Info($"[SPAWN-PLACEABLE] '{placeable.gameObject.name}' was taken from outside the clone (parent='{(placeable.transform.parent != null ? placeable.transform.parent.name : "ROOT")}').");
                }

                // Narrow on purpose: only refuse an object the player is actually holding, since the general inventory test also treats DontDestroyOnLoad as the player's.
                if (ModServices.PlayerRefs.IsPlayerRoot(placeable.transform.root)) { onPlayer = true; return null; }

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
            if (path == null || !ModServices.Saves.Exists(path))
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[PLACEABLE-LOAD] {instance.Config.InteriorSceneBaseName} save file not found, skipping.");
                return;
            }

            Dictionary<string, PlaceableEntry> guidToPlacement = ReadPlaceableRecords(path);

            // Files from before stable guids hold the old random ones: those objects are kept, not switched off.
            bool stableFile = guidToPlacement.Remove(StableGuids.StableGuidMarker);
            // Already standing, rebuilt from its placed record.
            foreach (string replaced in instance.ReplacedPlacedGuids) guidToPlacement.Remove(replaced);

            Transform interiorTransform = instance.MasterInterior.transform;
            var placeables = ModServices.InteriorScan.Placeables(instance.MasterInterior);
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
            string json = ModServices.Saves.Read(path);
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

                    if (!stableFile && StableGuids.HasStableGuid(placeable))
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
                var allPlaceables = ModServices.SceneScan.PlaceablesAll();
                PerfProbe.Step("moved-furniture-scene-search", searchStart);
                foreach (var placeable in allPlaceables)
                {
                    if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) continue;
                    if (restoredGuids.Contains(placeable.m_Guid)) continue;
                    if (!guidToPlacement.ContainsKey(placeable.m_Guid)) continue;

                    // NEVER touch objects on the player, in their hands or in their inventory.
                    if (InteriorQueries.IsPlayerOrInventory(placeable.transform)) continue;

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
                    if (!placeable.transform.IsChildOf(interiorTransform) && ModServices.InteriorRegistry.IsUnderAnyMasterInterior(placeable.transform))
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
            foreach (var other in ModServices.InteriorRegistry.ActiveInteriors.Values)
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
            if (path == null || !ModServices.Saves.Exists(path)) return true;

            string json = ModServices.Saves.Read(path);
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
            foreach (var placeable in ModServices.InteriorScan.Placeables(instance.MasterInterior))
                if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid)) TryHandOverWaitingMove(instance, placeable);
        }

        // Gives an object of the source building to the room whose file is waiting for it.
        private static bool TryHandOverWaitingMove(SeamlessInteriorInstance source, Il2CppTLD.Placement.Placeable placeable)
        {
            foreach (var target in ModServices.InteriorRegistry.ActiveInteriors.Values)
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
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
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
                    var records = RoomContainerSave.ParseContainerFile("[" + target.OrphanContainerEntries[index] + "]");
                    if (records.Count != 1 || !records[0].hasPosition) continue;
                    if ((records[0].position - localPosition).sqrMagnitude > RoomContainerSave.CONTAINER_RESTORE_RADIUS * RoomContainerSave.CONTAINER_RESTORE_RADIUS) continue;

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
                placeableEntry.guid = SaveText.ExtractString(block, "\"g\":\"", "\"");
                placeableEntry.position = new Vector3(
                    SaveText.ExtractFloat(block, "\"px\":"),
                    SaveText.ExtractFloat(block, "\"py\":"),
                    SaveText.ExtractFloat(block, "\"pz\":"));
                placeableEntry.rotation = new Quaternion(
                    SaveText.ExtractFloat(block, "\"rx\":"),
                    SaveText.ExtractFloat(block, "\"ry\":"),
                    SaveText.ExtractFloat(block, "\"rz\":"),
                    SaveText.ExtractFloat(block, "\"rw\":"));
                placeableEntry.scale = new Vector3(
                    SaveText.ExtractFloat(block, "\"sx\":"),
                    SaveText.ExtractFloat(block, "\"sy\":"),
                    SaveText.ExtractFloat(block, "\"sz\":"));
                string activeText = SaveText.ExtractString(block, "\"a\":", "}");
                if (activeText == null) activeText = SaveText.ExtractString(block, "\"a\":", ",");
                placeableEntry.active = activeText != null && activeText.Trim().StartsWith("true");
                return placeableEntry;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-DATA] ParseEntry failed", exception); return null; }
        }
    }
}
