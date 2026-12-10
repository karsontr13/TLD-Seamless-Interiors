using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class GearLeak
    {
        // Leaked clone gear: the game's own save writes the clone's items as loose region gear, so after a load an item exists twice; a loose item with the guid (or name and place) of a clone item is destroyed.

        // How close a loose item must be to the clone's own copy to count as the same item.
        internal const float LEAKED_GEAR_MATCH_RADIUS = 0.12f;

        // How far under a room a loose copy must lie to count as fallen out of the world.
        private const float FELL_OUT_DEPTH = 1000f;

        // The ballistic vest is the one gear prefab with a live Rigidbody. Without a floor or its own
        // collider it falls forever, and the game then puts it back at the player's feet.
        internal static bool FreezeGearPhysics(Il2Cpp.GearItem gear)
        {
            if (gear == null) return false;
            try
            {
                if (!gear.HasPhysicsEnabled()) return false;
                gear.DisablePhysics();
                return true;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[GEAR-LEAK] FreezeGearPhysics failed", exception); return false; }
        }

        internal static int FreezeGearPhysicsIn(GameObject root)
        {
            int frozen = 0;
            foreach (var gear in ModServices.InteriorScan.Gear(root))
                if (FreezeGearPhysics(gear)) frozen++;
            return frozen;
        }

        // After the game restores loose gear: its copies of a room's items come back where no floor
        // may stand yet, and must wait there for the purge instead of falling.
        internal static void FreezeRestoredGearPhysics()
        {
            if (!InteriorQueries.IsSupportedExteriorSceneLoaded()) return;

            var names = new List<string>();
            try
            {
                var list = Il2Cpp.GearManager.m_Gear;
                if (list == null) return;
                for (int index = 0; index < list.Count; index++)
                {
                    var gear = list[index];
                    if (gear == null || gear.m_InPlayerInventory) continue;
                    if (FreezeGearPhysics(gear)) names.Add(gear.gameObject.name);
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[GEAR-PHYSICS]", exception);
            }

            if (names.Count > 0)
                ModLogger.Info($"[GEAR-PHYSICS] {names.Count} items the game's save restored with live physics were frozen in place: {string.Join(", ", names)}");
        }

        public static int PurgeLeakedCloneGearDuplicates(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return 0;
            if (!instance.RunCompleted) return 0;

            // Nothing has been restored into this building yet, so whatever is standing
            // in it belongs to the world and not to the clone.
            if (!instance.ContentHydrated) return 0;

            Transform masterTransform = instance.MasterInterior.transform;

            // Coarse bounds pre-filter: one float compare rejects almost every item in the region.
            Bounds filter;
            bool hasFilter = InteriorQueries.TryGetWorldFilterBounds(instance, out filter, 1.6f);

            float squaredRadius = LEAKED_GEAR_MATCH_RADIUS * LEAKED_GEAR_MATCH_RADIUS;

            List<LeakCandidate> candidates = CollectLooseGearCandidates(hasFilter, filter, instance, masterTransform);

            if (candidates.Count == 0) return 0;

            var owned = ModServices.InteriorScan.Gear(instance.MasterInterior);
            if (owned.Length == 0) return 0;

            IndexOwnedGear(owned, masterTransform, instance, out HashSet<string> ownedGuids, out Dictionary<long, List<DedupEntry>> ownedCells, out Dictionary<int, string> ownedIds, out Dictionary<long, List<DedupEntry>> ownedOffCells);

            int purged = 0;

            foreach (var leakCandidate in candidates)
            {
                var gear = leakCandidate.Gear;
                if (gear == null || gear.gameObject == null) continue;
                Vector3 position = leakCandidate.Position;
                bool judgedAsLifted = leakCandidate.Lifted;

                bool isCopy = false;
                string ownedName;

                var looseGuid = gear.GetComponent<Il2Cpp.ObjectGuid>();
                if (!string.IsNullOrEmpty(ModServices.ModGuidRegistry.ModGuid(looseGuid))
                    && ownedGuids.Contains(ModServices.ModGuidRegistry.ModGuid(looseGuid)))
                {
                    isCopy = true;
                }
                else if (leakCandidate.FellOut)
                {
                    isCopy = ownedIds.TryGetValue(gear.m_InstanceID, out ownedName)
                             && ownedName == SaveText.CleanGearName(gear.gameObject.name);
                }
                else if (HasOwnedCopyNear(ownedCells, SaveText.CleanGearName(gear.gameObject.name), position, squaredRadius))
                {
                    isCopy = true;
                }
                else if (judgedAsLifted && HasOwnedCopyNear(ownedOffCells, SaveText.CleanGearName(gear.gameObject.name), position, squaredRadius))
                {
                    isCopy = true;
                }
                else if (leakCandidate.HasOldPosition
                         && (HasOwnedCopyNear(ownedCells, SaveText.CleanGearName(gear.gameObject.name), leakCandidate.OldPosition, squaredRadius)
                             || HasOwnedCopyNear(ownedOffCells, SaveText.CleanGearName(gear.gameObject.name), leakCandidate.OldPosition, squaredRadius)))
                {
                    isCopy = true;
                }

                if (!isCopy) continue;

                // The contents of a container are not loose world gear and are restored
                // by RestoreContainerData, so they are off limits here.
                if (gear.GetComponentInParent<Il2Cpp.Container>() != null) continue;

                // Named for the first few, like [ADOPT] is: this line destroys objects, so
                // when an item goes missing it has to be possible to see it happen.
                if (purged < 10)
                    ModLogger.Info($"[GEAR-LEAK] {instance.Config.ResolvedInstanceId}: duplicate of '{gear.gameObject.name}' deleted (the clone's own item, came back from the game's save).");

                UnityEngine.Object.DestroyImmediate(gear.gameObject);
                purged++;
            }

            if (purged > 0)
            {
                // DestroyImmediate changed the hierarchy instantly, so the shared scan
                // cache is holding dead references.
                ModServices.SceneScan.InvalidateVolatile();

                // Reported at normal level: this line DESTROYS objects, so when an item
                // goes missing it has to be possible to see that it happened here.
                ModLogger.Info($"[GEAR-LEAK] {instance.Config.ResolvedInstanceId}: {purged} duplicate items from the game's own save cleaned up (copies left outside the clone).");
            }

            return purged;
        }

        // Loose gear in or below the building's bounds that could be a leaked copy.
        private static List<LeakCandidate> CollectLooseGearCandidates(bool hasFilter, Bounds filter, SeamlessInteriorInstance instance, Transform masterTransform)
        {
            // LOOSE CANDIDATES FIRST. Copies only come back with a load, so on nearly every
            // door there are none and the clone's own index below is never built.
            var candidates = new List<LeakCandidate>();

            foreach (var gear in ModServices.SceneScan.GearAll())
            {
                if (gear == null || gear.gameObject == null) continue;

                Vector3 position = gear.transform.position;
                bool judgedAsLifted = false;
                bool outside = hasFilter && !filter.Contains(position);

                // Fell out of the world (see FreezeGearPhysics): such a copy is matched by identity only.
                bool fellOut = outside && position.y < filter.min.y - FELL_OUT_DEPTH;
                if (outside && !fellOut)
                {
                    // A building co-located when the game last saved and parked now has leaked copies at the old spot, so such items are judged as if lifted by ParkOffset.
                    if (!instance.Config.IsParked) continue;
                    // Carried the way the room was: up, and turned if the room has since been
                    // turned to its shell (ParkedRoomYaw.ParkedInteriorPoint; with no turn it is pos + ParkOffset).
                    Vector3 lifted = ParkedRoomYaw.ParkedInteriorPoint(instance, position);
                    if (!filter.Contains(lifted)) continue;
                    position = lifted;
                    judgedAsLifted = true;
                }

                // Saved by a version that still stretched this room: matched at the unstretched spot too.
                Vector3 oldPosition = position;
                bool hasOld = judgedAsLifted && TryUndoPreParkStretch(instance, position, out oldPosition);

                // Already clone content: this is the copy we are keeping.
                if (gear.transform.IsChildOf(masterTransform)) continue;

                // Switched-off loose items are not leaked loot and may be parked by the game on purpose; only live copies are removed.
                if (!gear.gameObject.activeInHierarchy) continue;

                // Never touch anything on the player, in their inventory, or under the game's placement root.
                if (InteriorQueries.IsPlayerOrInventory(gear.transform)) continue;
                if (InteriorQueries.IsUnderPlacementRoot(gear.transform)) continue;

                // Another building's clone owns this one.
                if (Spawning.BelongsToAnotherInstance(instance, gear.transform)) continue;

                candidates.Add(new LeakCandidate { Gear = gear, Position = position, Lifted = judgedAsLifted, HasOldPosition = hasOld, OldPosition = oldPosition, FellOut = fellOut });
            }
            return candidates;
        }

        // Indexes the clone's own gear by guid, game id and place.
        private static void IndexOwnedGear(Il2Cpp.GearItem[] owned, Transform masterTransform, SeamlessInteriorInstance instance, out HashSet<string> ownedGuids, out Dictionary<long, List<DedupEntry>> ownedCells, out Dictionary<int, string> ownedIds, out Dictionary<long, List<DedupEntry>> ownedOffCells)
        {
            ownedGuids = new HashSet<string>();
            ownedCells = new Dictionary<long, List<DedupEntry>>();
            // The game's own item id: a copy carries it too, however far it has fallen.
            ownedIds = new Dictionary<int, string>();

            // Judges copies left where a parked room used to stand against the room's switched-off items, by name and place only; whatever lies there is a ghost.
            ownedOffCells = new Dictionary<long, List<DedupEntry>>();

            foreach (var gear in owned)
            {
                if (gear == null || gear.gameObject == null) continue;

                // Only items actually standing in the building count: items the player picked up are switched off but still in the hierarchy, and their guids must not enter this set.
                if (!gear.gameObject.activeSelf || !RoomGearSave.IsHierarchyActiveUpTo(gear.transform, masterTransform))
                {
                    // Remembered apart, by name and place only, for ONE use below: a copy left
                    // where a parked room used to stand. See ownedOffCells.
                    if (instance.Config.IsParked && !RoomGearSave.IsInsideContainer(gear.transform, masterTransform))
                    {
                        DedupEntry off;
                        off.name = SaveText.CleanGearName(gear.gameObject.name);
                        off.Position = gear.transform.position;
                        long offCell = LeakCellKey(off.Position);
                        List<DedupEntry> offBucket;
                        if (!ownedOffCells.TryGetValue(offCell, out offBucket)) { offBucket = new List<DedupEntry>(2); ownedOffCells[offCell] = offBucket; }
                        offBucket.Add(off);
                    }
                    continue;
                }
                if (RoomGearSave.IsInsideContainer(gear.transform, masterTransform)) continue;

                var ownedGuid = gear.GetComponent<Il2Cpp.ObjectGuid>();
                if (!string.IsNullOrEmpty(ModServices.ModGuidRegistry.ModGuid(ownedGuid)))
                    ownedGuids.Add(ModServices.ModGuidRegistry.ModGuid(ownedGuid));

                DedupEntry entry;
                entry.name = SaveText.CleanGearName(gear.gameObject.name);
                entry.Position = gear.transform.position;
                if (gear.m_InstanceID != 0) ownedIds[gear.m_InstanceID] = entry.name;

                long cell = LeakCellKey(entry.Position);
                List<DedupEntry> bucket;
                if (!ownedCells.TryGetValue(cell, out bucket))
                {
                    bucket = new List<DedupEntry>(2);
                    ownedCells[cell] = bucket;
                }
                bucket.Add(entry);
            }
        }

        // Old saves still hold copies for rooms not yet opened, so at the end of a load each unfilled room is checked against its own gear file and matching loose items are removed.
        public static int PurgeSavedCopiesOfUnopenedRooms()
        {
            int total = 0;
            try
            {
                var loose = new List<Il2Cpp.GearItem>();
                foreach (var gear in ModServices.SceneScan.GearAll())
                {
                    if (gear == null || gear.gameObject == null || !gear.gameObject.activeInHierarchy) continue;
                    if (gear.m_InPlayerInventory || ModServices.InteriorRegistry.IsUnderAnyMasterInterior(gear.transform)) continue;
                    if (InteriorQueries.IsPlayerOrInventory(gear.transform) || InteriorQueries.IsUnderPlacementRoot(gear.transform)) continue;
                    if (gear.GetComponentInParent<Il2Cpp.Container>() != null) continue;
                    loose.Add(gear);
                }
                if (loose.Count == 0) return 0;

                float squaredRadius = LEAKED_GEAR_MATCH_RADIUS * LEAKED_GEAR_MATCH_RADIUS;
                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    if (instance == null || instance.MasterInterior == null || !instance.RunCompleted || instance.ContentHydrated) continue;
                    Bounds filter;
                    if (!InteriorQueries.TryGetWorldFilterBounds(instance, out filter, 1.6f)) continue;
                    string path = RoomGearSave.GetInactiveSceneGearEntryName(instance);
                    if (path == null || !ModServices.Saves.Exists(path)) continue;

                    Transform interiorTransform = instance.MasterInterior.transform;
                    var guids = new HashSet<string>();
                    var cells = new Dictionary<long, List<DedupEntry>>();
                    foreach (var gearSaveEntry in RoomGearSave.ParseGearFile(ModServices.Saves.Read(path)))
                    {
                        if (gearSaveEntry == null || string.IsNullOrEmpty(gearSaveEntry.name)) continue;
                        if (!string.IsNullOrEmpty(gearSaveEntry.guid)) guids.Add(gearSaveEntry.guid);
                        DedupEntry entry;
                        entry.name = SaveText.CleanGearName(gearSaveEntry.name);
                        entry.Position = interiorTransform.TransformPoint(gearSaveEntry.position);
                        long cell = LeakCellKey(entry.Position);
                        List<DedupEntry> bucket;
                        if (!cells.TryGetValue(cell, out bucket)) { bucket = new List<DedupEntry>(2); cells[cell] = bucket; }
                        bucket.Add(entry);
                    }
                    if (guids.Count == 0 && cells.Count == 0) continue;

                    int purged = 0;
                    for (int innerIndex = loose.Count - 1; innerIndex >= 0; innerIndex--)
                    {
                        var gear = loose[innerIndex];
                        if (gear == null || gear.gameObject == null) { loose.RemoveAt(innerIndex); continue; }
                        Vector3 position = gear.transform.position;
                        if (!filter.Contains(position)) continue;
                        var guid = gear.GetComponent<Il2Cpp.ObjectGuid>();
                        bool copy = (!string.IsNullOrEmpty(ModServices.ModGuidRegistry.ModGuid(guid)) && guids.Contains(ModServices.ModGuidRegistry.ModGuid(guid)))
                                    || HasOwnedCopyNear(cells, SaveText.CleanGearName(gear.gameObject.name), position, squaredRadius);
                        if (!copy) continue;
                        if (purged < 10)
                            ModLogger.Info($"[GEAR-LEAK] {instance.Config.ResolvedInstanceId}: '{gear.gameObject.name}' old save copy removed (room not opened yet).");
                        UnityEngine.Object.DestroyImmediate(gear.gameObject);
                        loose.RemoveAt(innerIndex);
                        purged++;
                    }
                    if (purged > 0)
                        ModLogger.Info($"[GEAR-LEAK] {instance.Config.ResolvedInstanceId}: {purged} old copies from the game's save removed.");
                    total += purged;
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[GEAR-LEAK]", exception);
            }
            if (total > 0) ModServices.SceneScan.InvalidateVolatile();
            return total;
        }

        // Rooms that versions before 2.2.0 stretched to their shell (ScaleAdjustment, now 1 everywhere).
        // The game's save from those versions holds this room's loot at the stretched positions.
        private static readonly Dictionary<string, Vector3> s_PreParkStretch = new Dictionary<string, Vector3>
        {
            { "CampOffice", new Vector3(1.05f, 0.98f, 1.05f) },
            { "FarmHouseA", new Vector3(1.15f, 1f, 1.15f) },
            { "FarmHouseABasement", new Vector3(1.01f, 1f, 1f) },
            { "QuonsetGasStation", new Vector3(1.04f, 1f, 1.02f) },
            { "AFHangar", new Vector3(1.049f, 1.035f, 1.03f) },
        };

        // A lifted point of such a room put back where the unstretched room has it, along the room's own axes.
        internal static bool TryUndoPreParkStretch(SeamlessInteriorInstance instance, Vector3 lifted, out Vector3 unstretched)
        {
            unstretched = lifted;
            Vector3 stretchScale;
            if (!s_PreParkStretch.TryGetValue(instance.Config.InteriorSceneBaseName, out stretchScale)) return false;

            Transform transform = instance.MasterInterior.transform;
            Quaternion asAuthored = Quaternion.AngleAxis(-instance.ParkedYawCorrection, Vector3.up) * transform.rotation;
            Vector3 inRoom = Quaternion.Inverse(asAuthored) * (lifted - transform.position);
            inRoom = new Vector3(inRoom.x / stretchScale.x, inRoom.y / stretchScale.y, inRoom.z / stretchScale.z);
            unstretched = transform.position + asAuthored * inRoom;
            return true;
        }

        private static long LeakCellKey(Vector3 position)
        {
            return Spawning.PackCell(
                Mathf.FloorToInt(position.x / LEAKED_GEAR_MATCH_RADIUS),
                Mathf.FloorToInt(position.y / LEAKED_GEAR_MATCH_RADIUS),
                Mathf.FloorToInt(position.z / LEAKED_GEAR_MATCH_RADIUS));
        }

        // 3x3x3 cell neighbourhood, because a match can sit just across a cell border.
        private static bool HasOwnedCopyNear(Dictionary<long, List<DedupEntry>> cells,
                                             string name, Vector3 position, float squaredRadius)
        {
            int cellX = Mathf.FloorToInt(position.x / LEAKED_GEAR_MATCH_RADIUS);
            int cellY = Mathf.FloorToInt(position.y / LEAKED_GEAR_MATCH_RADIUS);
            int cellZ = Mathf.FloorToInt(position.z / LEAKED_GEAR_MATCH_RADIUS);

            for (int offsetX = -1; offsetX <= 1; offsetX++)
                for (int offsetY = -1; offsetY <= 1; offsetY++)
                    for (int offsetZ = -1; offsetZ <= 1; offsetZ++)
                    {
                        List<DedupEntry> bucket;
                        if (!cells.TryGetValue(Spawning.PackCell(cellX + offsetX, cellY + offsetY, cellZ + offsetZ), out bucket)) continue;

                        foreach (var dedupEntry in bucket)
                        {
                            if (dedupEntry.name != name) continue;
                            if ((dedupEntry.Position - position).sqrMagnitude <= squaredRadius) return true;
                        }
                    }

            return false;
        }

        // Dead entries in the game's gear registry make GearManager.Serialize throw and lose the region's loose gear; the room's items are also taken off the game's save list while it writes, then put back.
        private static readonly List<Il2Cpp.GearItem> s_GearKeptFromGameSave = new List<Il2Cpp.GearItem>();

        public static void KeepCloneGearOutOfGameSave()
        {
            s_GearKeptFromGameSave.Clear();
            if (!SeamlessInteriorsMod.IsGearSaveFilterEnabled) return;
            try
            {
                var list = Il2Cpp.GearManager.m_Gear;
                if (list == null) return;
                for (int index = list.Count - 1; index >= 0; index--)
                {
                    var gear = list[index];
                    if (gear == null || gear.m_InPlayerInventory) continue;
                    if (!ModServices.InteriorRegistry.IsUnderAnyMasterInterior(gear.transform) && !RoomGearSave.s_GearAdoptedByRoomFile.Contains(gear)) continue;
                    s_GearKeptFromGameSave.Add(gear);
                    list.RemoveAt(index);
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[GEAR-SAVE]", exception);
                PutCloneGearBack();
            }
        }

        public static void PutCloneGearBack()
        {
            if (s_GearKeptFromGameSave.Count == 0) return;
            try
            {
                var list = Il2Cpp.GearManager.m_Gear;
                if (list != null)
                {
                    foreach (var gear in s_GearKeptFromGameSave)
                        if (gear != null) list.Add(gear);
                    Il2Cpp.GearManager.m_CurrentIndex = 0;
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[GEAR-SAVE]", exception);
            }
            s_GearKeptFromGameSave.Clear();
            RoomGearSave.s_GearAdoptedByRoomFile.Clear();
        }

        public static int PruneDeadGearManagerEntries()
        {
            try
            {
                var list = Il2Cpp.GearManager.m_Gear;
                if (list == null) return 0;

                int removed = 0;
                for (int index = list.Count - 1; index >= 0; index--)
                {
                    // Only a null test: Unity reports a destroyed object as null, and
                    // touching any member of one would throw.
                    if (list[index] != null) continue;

                    list.RemoveAt(index);
                    removed++;
                }

                if (removed > 0)
                {
                    // The staggered per-frame update indexes into this list and the list
                    // is now shorter, so restart it from the beginning.
                    Il2Cpp.GearManager.m_CurrentIndex = 0;

                    ModLogger.Warning($"[GEAR-FIX] GearManager.m_Gear held {removed} dead entries, cleaned up before the save was written.");
                }

                return removed;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[GEAR-FIX] m_Gear cleanup error", exception);
                return 0;
            }
        }
    }
}
