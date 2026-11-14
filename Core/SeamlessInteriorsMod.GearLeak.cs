using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─────────────────────────────────────────────────────────────────
        // LEAKED CLONE GEAR - duplicates created by the GAME'S OWN save
        //
        // PROBLEM: a clone lives inside the region scene, so its GearItems register
        // themselves with the game's GearManager like any other item in the world.
        // While the player is inside the building MasterInterior is ACTIVE, which means
        // those items are active too - and GearManager.Serialize() writes them into the
        // REGION's scene save.
        //
        // After the next load the same item therefore exists TWICE:
        //
        //   * the clone's copy - spawned from _inactive_scene_gear.json as a child of
        //     MasterInterior, so it is hidden together with the building
        //   * the game's copy  - put back by GearManager.Deserialize as LOOSE REGION
        //     GEAR. It stands at the same world position, but it is parented nowhere
        //     near the clone
        //
        // MasterInterior.SetActive(false) cannot touch the second one. So the player
        // walks out of the building, the building disappears - and its loot stays
        // hanging in the air exactly where the shelves used to be.
        //
        // MEASURED (dam trailers, sandbox29): the five items the stray sweep reported
        // adopting into CampTrailerE_1 after a load - GEAR_Cloth x2, GEAR_Newsprint,
        // GEAR_NewsprintRoll, GEAR_BookE - are exactly five of the eight records in that
        // building's own gear JSON. The other three were never adopted, and those are
        // the ones that stayed visible.
        //
        // WHY ADOPTION IS NOT ENOUGH: AdoptStrayInteriorObjects deliberately demands a
        // volume shrunk by 0.7m plus a roof AND a floor belonging to the clone, so that
        // it can never claim the things the player set down by the door. A trailer's
        // interior is barely two metres across and two metres high, so that shrunk box
        // throws away most of its floor - which is why the trailers show this and the
        // camp office does not.
        //
        // FIX: decide by IDENTITY instead of geometry. A loose item carrying the guid of
        // an item the clone is holding - or standing within a few centimetres of one with
        // the same name - IS that item, copied. The clone's copy is the one the mod owns
        // and saves, so the loose copy is destroyed.
        // ─────────────────────────────────────────────────────────────────

        // How close a loose item has to be to the clone's own copy to count as the same
        // item. The two are written from the same world position, so they land on top of
        // each other; the margin only covers a clone rebuilt a hair off its old spot.
        private const float LEAKED_GEAR_MATCH_RADIUS = 0.12f;

        // How far under a room a loose copy must lie to count as fallen out of the world.
        private const float FELL_OUT_DEPTH = 1000f;

        // The ballistic vest is the one gear prefab with a live Rigidbody. Without a floor or its own
        // collider it falls forever, and the game then puts it back at the player's feet (2026-10-13).
        internal static bool FreezeGearPhysics(Il2Cpp.GearItem gear)
        {
            if (gear == null) return false;
            try
            {
                if (!gear.HasPhysicsEnabled()) return false;
                gear.DisablePhysics();
                return true;
            }
            catch { return false; }
        }

        internal static int FreezeGearPhysicsIn(GameObject root)
        {
            int frozen = 0;
            foreach (var gear in InteriorScan.Gear(root))
                if (FreezeGearPhysics(gear)) frozen++;
            return frozen;
        }

        // After the game restores loose gear: its copies of a room's items come back where no floor
        // may stand yet, and must wait there for the purge instead of falling.
        internal static void FreezeRestoredGearPhysics()
        {
            if (!IsSupportedExteriorSceneLoaded()) return;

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
                ModLogger.Warning($"[GEAR-PHYSICS] {exception.Message}");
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

            // Coarse AABB pre-filter, as everywhere else: one float compare rejects
            // almost every item in the region. A leaked copy always stands at the
            // building's own coordinates, so nothing real is filtered away.
            Bounds filter;
            bool hasFilter = TryGetWorldFilterBounds(instance, out filter, 1.6f);

            float squaredRadius = LEAKED_GEAR_MATCH_RADIUS * LEAKED_GEAR_MATCH_RADIUS;

            // LOOSE CANDIDATES FIRST. Copies only come back with a load, so on nearly every
            // door there are none and the clone's own index below is never built.
            var candidates = new List<LeakCandidate>();

            foreach (var gear in SceneScan.GearAll())
            {
                if (gear == null || gear.gameObject == null) continue;

                Vector3 position = gear.transform.position;
                bool judgedAsLifted = false;
                bool outside = hasFilter && !filter.Contains(position);

                // Fell out of the world (see FreezeGearPhysics): such a copy is matched by identity only.
                bool fellOut = outside && position.y < filter.min.y - FELL_OUT_DEPTH;
                if (outside && !fellOut)
                {
                    // LEFT BEHIND WHERE THE ROOM USED TO STAND. A building that was co-located when
                    // the game last saved and is parked now has its leaked copies at the OLD spot,
                    // ParkOffset below the room, where this purge never looks. Found 2026-09-18, the
                    // hour every building was parked: a spray can and paper stacks hanging inside the
                    // lake cabins' shells. Measured: lifted by ParkOffset each sat 0.00 m from the
                    // room's own item of the same name, while a backer note lying near the same cabin
                    // landed outside the room and matched nothing. So such an item is judged AS IF
                    // lifted. It is still only deleted if it matches something the room owns, by id or
                    // by name and place, so an item genuinely outdoors, on a porch say, is untouched.
                    // Once purged the game stops saving it, so this does its work once per old save.
                    if (!instance.Config.IsParked) continue;
                    // Carried the way the room was: up, and turned if the room has since been
                    // turned to its shell (ParkedInteriorPoint; with no turn it is pos + ParkOffset).
                    Vector3 lifted = ParkedInteriorPoint(instance, position);
                    if (!filter.Contains(lifted)) continue;
                    position = lifted;
                    judgedAsLifted = true;
                }

                // Saved by a version that still stretched this room: matched at the unstretched spot too.
                Vector3 oldPosition = position;
                bool hasOld = judgedAsLifted && TryUndoPreParkStretch(instance, position, out oldPosition);

                // Already clone content: this is the copy we are keeping.
                if (gear.transform.IsChildOf(masterTransform)) continue;

                // A switched-off loose item is not what this is about - it is invisible,
                // so it is not the loot left hanging in the air - and it may be something
                // the game has deliberately parked. Only live copies are removed.
                if (!gear.gameObject.activeInHierarchy) continue;

                // NEVER touch anything on the player, in their hands or in their
                // inventory, and never anything under the game's own placement root -
                // that is where the player's belongings live.
                if (IsPlayerOrInventory(gear.transform)) continue;
                if (IsUnderPlacementRoot(gear.transform)) continue;

                // Another building's clone owns this one.
                if (BelongsToAnotherInstance(instance, gear.transform)) continue;

                candidates.Add(new LeakCandidate { Gear = gear, Position = position, Lifted = judgedAsLifted, HasOldPosition = hasOld, OldPosition = oldPosition, FellOut = fellOut });
            }

            if (candidates.Count == 0) return 0;

            var owned = InteriorScan.Gear(instance.MasterInterior);
            if (owned.Length == 0) return 0;

            var ownedGuids = new HashSet<string>();
            var ownedCells = new Dictionary<long, List<DedupEntry>>();
            // The game's own item id: a copy carries it too, however far it has fallen.
            var ownedIds = new Dictionary<int, string>();

            // THE ROOM'S SWITCHED-OFF ITEMS, for copies left where a parked room used to stand.
            // A room's loot roll switches some of its items off (Camp Trailer D on Pilgrim: 5 of 7),
            // and the rule above rightly keeps switched-off items out of the match, because an
            // item the player has picked up is switched off too and must never cost them the one
            // they are carrying. But the game's save holds copies of those rolled-out items from
            // before the room was parked, and puts them back at the building: seen 2026-09-18, a
            // coffee tin and a plank lying at Camp Trailer D, each exactly (0.00 m, carried up)
            // where the room keeps the same item switched off. Nothing claimed them: not a copy of
            // a standing item, so not purged; twin in the room, so not adopted.
            // The player cannot put anything at that spot. It is inside the shell's solid walls,
            // 40 m under the room, and only an object judged AS IF LIFTED is matched against this
            // set, by name and place, never by guid. Whether the twin is off because the roll
            // removed it or because the player took it, the thing lying under the room is a ghost.
            var ownedOffCells = new Dictionary<long, List<DedupEntry>>();

            foreach (var gear in owned)
            {
                if (gear == null || gear.gameObject == null) continue;

                // ONLY ITEMS ACTUALLY STANDING IN THE BUILDING.
                //
                // GetComponentsInChildren(true) also returns the ones the player has
                // already picked up: TLD switches those off and leaves them in the
                // hierarchy. Their guids must NOT go into this set - the player is
                // carrying that item, and dropping it a couple of metres outside the
                // door would put it right back inside this building's AABB, where a
                // guid match would destroy it.
                //
                // The same reasoning as ShouldPersistGear, and for the same reason:
                // only a loose item that is standing here can be a copy of one of ours.
                if (!gear.gameObject.activeSelf || !IsHierarchyActiveUpTo(gear.transform, masterTransform))
                {
                    // Remembered apart, by name and place only, for ONE use below: a copy left
                    // where a parked room used to stand. See ownedOffCells.
                    if (instance.Config.IsParked && !IsInsideContainer(gear.transform, masterTransform))
                    {
                        DedupEntry off;
                        off.name = CleanGearName(gear.gameObject.name);
                        off.Position = gear.transform.position;
                        long offCell = LeakCellKey(off.Position);
                        List<DedupEntry> offBucket;
                        if (!ownedOffCells.TryGetValue(offCell, out offBucket)) { offBucket = new List<DedupEntry>(2); ownedOffCells[offCell] = offBucket; }
                        offBucket.Add(off);
                    }
                    continue;
                }
                if (IsInsideContainer(gear.transform, masterTransform)) continue;

                var ownedGuid = gear.GetComponent<Il2Cpp.ObjectGuid>();
                if (!string.IsNullOrEmpty(ModGuid(ownedGuid)))
                    ownedGuids.Add(ModGuid(ownedGuid));

                DedupEntry entry;
                entry.name = CleanGearName(gear.gameObject.name);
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
                if (!string.IsNullOrEmpty(ModGuid(looseGuid))
                    && ownedGuids.Contains(ModGuid(looseGuid)))
                {
                    isCopy = true;
                }
                else if (leakCandidate.FellOut)
                {
                    isCopy = ownedIds.TryGetValue(gear.m_InstanceID, out ownedName)
                             && ownedName == CleanGearName(gear.gameObject.name);
                }
                else if (HasOwnedCopyNear(ownedCells, CleanGearName(gear.gameObject.name), position, squaredRadius))
                {
                    isCopy = true;
                }
                else if (judgedAsLifted && HasOwnedCopyNear(ownedOffCells, CleanGearName(gear.gameObject.name), position, squaredRadius))
                {
                    isCopy = true;
                }
                else if (leakCandidate.HasOldPosition
                         && (HasOwnedCopyNear(ownedCells, CleanGearName(gear.gameObject.name), leakCandidate.OldPosition, squaredRadius)
                             || HasOwnedCopyNear(ownedOffCells, CleanGearName(gear.gameObject.name), leakCandidate.OldPosition, squaredRadius)))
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
                SceneScan.InvalidateVolatile();

                // Reported at normal level: this line DESTROYS objects, so when an item
                // goes missing it has to be possible to see that it happened here.
                ModLogger.Info($"[GEAR-LEAK] {instance.Config.ResolvedInstanceId}: {purged} duplicate items from the game's own save cleaned up (copies left outside the clone).");
            }

            return purged;
        }

        // OLD SAVES STILL HOLD THE COPIES of rooms the player has not opened since: the purge above waits for a
        // room's content, and the copies were written before the game's save stopped taking it in. At the end of
        // a load, each room not yet filled is checked against its own gear file instead: a loose item in the room
        // with the guid, or the name and place, of one the file holds is the copy (owner, 2026-10-14). Once gone,
        // the game no longer saves it, so with the mod removed later nothing is left hanging in the sky.
        public static int PurgeSavedCopiesOfUnopenedRooms()
        {
            int total = 0;
            try
            {
                var loose = new List<Il2Cpp.GearItem>();
                foreach (var gear in SceneScan.GearAll())
                {
                    if (gear == null || gear.gameObject == null || !gear.gameObject.activeInHierarchy) continue;
                    if (gear.m_InPlayerInventory || IsUnderAnyMasterInterior(gear.transform)) continue;
                    if (IsPlayerOrInventory(gear.transform) || IsUnderPlacementRoot(gear.transform)) continue;
                    if (gear.GetComponentInParent<Il2Cpp.Container>() != null) continue;
                    loose.Add(gear);
                }
                if (loose.Count == 0) return 0;

                float squaredRadius = LEAKED_GEAR_MATCH_RADIUS * LEAKED_GEAR_MATCH_RADIUS;
                foreach (var instance in ActiveInteriors.Values)
                {
                    if (instance == null || instance.MasterInterior == null || !instance.RunCompleted || instance.ContentHydrated) continue;
                    Bounds filter;
                    if (!TryGetWorldFilterBounds(instance, out filter, 1.6f)) continue;
                    string path = GetInactiveSceneGearEntryName(instance);
                    if (path == null || !SaveStore.Exists(path)) continue;

                    Transform interiorTransform = instance.MasterInterior.transform;
                    var guids = new HashSet<string>();
                    var cells = new Dictionary<long, List<DedupEntry>>();
                    foreach (var gearSaveEntry in ParseGearFile(SaveStore.Read(path)))
                    {
                        if (gearSaveEntry == null || string.IsNullOrEmpty(gearSaveEntry.name)) continue;
                        if (!string.IsNullOrEmpty(gearSaveEntry.guid)) guids.Add(gearSaveEntry.guid);
                        DedupEntry entry;
                        entry.name = CleanGearName(gearSaveEntry.name);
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
                        bool copy = (!string.IsNullOrEmpty(ModGuid(guid)) && guids.Contains(ModGuid(guid)))
                                    || HasOwnedCopyNear(cells, CleanGearName(gear.gameObject.name), position, squaredRadius);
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
                ModLogger.Warning($"[GEAR-LEAK] {exception.Message}");
            }
            if (total > 0) SceneScan.InvalidateVolatile();
            return total;
        }

        private struct LeakCandidate
        {
            public Il2Cpp.GearItem Gear;
            public Vector3 Position;
            public bool Lifted;
            public bool HasOldPosition;
            public Vector3 OldPosition;
            public bool FellOut;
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
        private static bool TryUndoPreParkStretch(SeamlessInteriorInstance instance, Vector3 lifted, out Vector3 unstretched)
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
            return PackCell(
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
                        if (!cells.TryGetValue(PackCell(cellX + offsetX, cellY + offsetY, cellZ + offsetZ), out bucket)) continue;

                        foreach (var dedupEntry in bucket)
                        {
                            if (dedupEntry.name != name) continue;
                            if ((dedupEntry.Position - position).sqrMagnitude <= squaredRadius) return true;
                        }
                    }

            return false;
        }

        // ─────────────────────────────────────────────────────────────────
        // DEAD ENTRIES IN THE GAME'S GEAR REGISTRY
        //
        // The same defect FixPlaceableManagerSerializeInventoryPatch already fixes for
        // PlaceableManager, one registry over. The mod destroys clone GearItems in
        // several places (the rogue/guid/spatial de-duplication, the gear restore, the
        // loot roll). Any entry left behind for a destroyed item makes
        // GearManager.Serialize() walk into a dead object - and that blob is exactly
        // where the region's LOOSE gear lives: everything the player dropped outdoors.
        // One throw in there and the whole list is missing from the save, which from the
        // player's side looks like "I put things on the ground, went inside, came back
        // and they were gone".
        //
        // Pruning first cannot lose anything: an entry that answers null has no object
        // behind it any more.
        // ─────────────────────────────────────────────────────────────────
        // THE GAME'S SAVE MUST NOT HOLD A ROOM'S ITEMS AT ALL. Purging the copies on load (above) only works
        // while the mod is installed: with it removed, the copies stayed in the game's save and hung in the
        // sky where parked rooms stand (player report and owner's repro, 2026-10-14). So while the game writes
        // its gear, the room's items are taken off its list, and put back right after.
        private static readonly List<Il2Cpp.GearItem> s_GearKeptFromGameSave = new List<Il2Cpp.GearItem>();

        public static void KeepCloneGearOutOfGameSave()
        {
            s_GearKeptFromGameSave.Clear();
            if (!IsGearSaveFilterEnabled) return;
            try
            {
                var list = Il2Cpp.GearManager.m_Gear;
                if (list == null) return;
                for (int index = list.Count - 1; index >= 0; index--)
                {
                    var gear = list[index];
                    if (gear == null || gear.m_InPlayerInventory) continue;
                    if (!IsUnderAnyMasterInterior(gear.transform)) continue;
                    s_GearKeptFromGameSave.Add(gear);
                    list.RemoveAt(index);
                }
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[GEAR-SAVE] {exception.Message}");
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
                ModLogger.Warning($"[GEAR-SAVE] {exception.Message}");
            }
            s_GearKeptFromGameSave.Clear();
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
                ModLogger.Warning($"[GEAR-FIX] m_Gear cleanup error: {exception.Message}");
                return 0;
            }
        }
    }
}
