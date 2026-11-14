using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // A brand new game must not inherit the loot lock or the save files of the
        // previous run, so everything belonging to this instance is wiped.
        private void CheckNewGameLootLock(SeamlessInteriorInstance instance)
        {
            // A save SI already stamped is not new: during a loading-screen return the clock can still read 0
            // before the game restores it, and this wiped every building. Stale data is quarantined instead.
            if (HasOwnSaveIdentityFile()) return;
            try { if (SaveGameSystem.IsRestoreInProgress() || SaveGameSystem.IsSceneRestoreInProgress()) return; }
            catch { }

            // Less than ~3 minutes of played time means this is a fresh game.
            var timeOfDay = GameManager.GetTimeOfDayComponent();
            if (timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f)
            {
                SetLootGenerated(instance.Config, false);

                // Clear the "player is inside" record left by a previous save, or the player spawns inside a room.
                ClearSavedPlayerInsideState();

                string jsonPath = GetPlaceableEntryName(instance);
                if (jsonPath != null && SaveStore.Exists(jsonPath))
                {
                    SaveStore.Delete(jsonPath);
                    if (s_DebugBounds)
                        ModLogger.Info($"[NEW GAME] Old Placeable JSON deleted: {jsonPath}");
                }

                string gearJsonPath = GetInactiveSceneGearEntryName(instance);
                if (gearJsonPath != null && SaveStore.Exists(gearJsonPath))
                {
                    SaveStore.Delete(gearJsonPath);
                    if (s_DebugBounds)
                        ModLogger.Info($"[NEW GAME] Old Gear JSON deleted: {gearJsonPath}");
                }

                string containerJsonPath = GetContainerEntryName(instance);
                if (containerJsonPath != null && SaveStore.Exists(containerJsonPath))
                {
                    SaveStore.Delete(containerJsonPath);
                    if (s_DebugBounds)
                        ModLogger.Info($"[NEW GAME] Old Container JSON deleted: {containerJsonPath}");
                }

                string statePath = GetInteractiveStateEntryName(instance);
                if (statePath != null && SaveStore.Exists(statePath))
                {
                    SaveStore.Delete(statePath);
                    if (s_DebugBounds)
                        ModLogger.Info($"[NEW GAME] Old interaction state JSON deleted: {statePath}");
                }

                string junkPath = GetJunkStateEntryName(instance);
                if (junkPath != null && SaveStore.Exists(junkPath))
                {
                    SaveStore.Delete(junkPath);
                    if (s_DebugBounds)
                        ModLogger.Info($"[NEW GAME] Old junk state JSON deleted: {junkPath}");
                }
                instance.JunkCleared = false;

                // The pre-mod import marker and its backup belong to the PREVIOUS save
                // that happened to reuse this slot name. Leaving them behind would make
                // the new game look like an already-decided import.
                ClearLegacyImportFiles(instance);

                if (s_DebugBounds)
                    ModLogger.Info($"[NEW GAME DETECTED] {instance.Config.InteriorSceneBaseName} loot lock reset! Items will spawn.");
            }
        }

        // Whether this building's loot was rolled in this save.
        private static string GetLootGeneratedEntryName(InteriorConfig config)
        {
            return config.ResolvedInstanceId + "_loot_generated";
        }

        internal static bool IsLootGenerated(InteriorConfig config)
        {
            return SaveStore.Read(GetLootGeneratedEntryName(config)) == "1";
        }

        private static void SetLootGenerated(InteriorConfig config, bool generated)
        {
            SaveStore.Write(GetLootGeneratedEntryName(config), generated ? "1" : "0");
        }

        // Placeables in a fresh clone must not be registered with the game yet; their
        // GUIDs are collected so the mod can recognise them later.
        private void HandleInitialPlaceables(SeamlessInteriorInstance instance)
        {
            InvalidateInteriorPlaceables(instance.MasterInterior);
            StabilizeRuntimeGuids(instance);
            CollectInteriorPlaceableGuids(instance.MasterInterior);
            RememberRoomPlaceableGuids(instance, InteriorScan.Placeables(instance.MasterInterior));
        }

        // Is there a record on disk of what is lying around inside this building?
        //
        // The gear JSON is that record. An EMPTY file counts: it means the player
        // stripped the place bare (the same reasoning is spelled out in
        // RestoreInactiveSceneGearItemsRoutine). A pending pre-mod import counts too -
        // the file does not exist yet, but the game's own save holds this building's
        // real contents and they are about to replace whatever the template provides.
        public static bool HasPersistedLootRecord(SeamlessInteriorInstance instance)
        {
            if (instance == null) return false;

            string gearJsonPath = GetInactiveSceneGearEntryName(instance);
            if (gearJsonPath != null && SaveStore.Exists(gearJsonPath)) return true;

            return IsLegacyImportPending(instance);
        }

        // Decides whether this building's loot still has to be generated, then removes
        // duplicated items and duplicated GUIDs.
        // Run()'s trace while it is inside ProcessSpawnsAndDeduplication, for the step breakdown.
        internal static PerfProbe.Trace s_LoadTrace;

        private void ProcessSpawnsAndDeduplication(SeamlessInteriorInstance instance)
        {
            // THE FLAG ALONE IS NOT ENOUGH - THE SAVED CONTENTS HAVE TO EXIST TOO.
            //
            // The flag is written for EVERY building in the region the moment its clone is
            // built: PerformInitialLootRoll runs from Run(), for all fifteen of them. The
            // content files are NOT. Lazy hydration only fills a building once the player
            // comes within HYDRATE_DISTANCE, and CanPersistContent deliberately refuses to
            // write anything for a building that was never filled.
            //
            // So for every building that was cloned but never approached before a save, the
            // two disagreed. The flag said "the loot is already in the save, throw the
            // template copy away"; the disk held nothing to put back. The cleanup below
            // emptied the building, and the hydration that came later found no file to
            // restore from and left it that way - permanently. One save/load was enough to
            // strip every building the player had not yet walked past.
            //
            // Containers were unaffected, because the game rolls their contents itself the
            // first time they are searched. That is exactly what it looked like in play:
            // searchable containers in a house with nothing lying around them.
            bool hasSavedContents = HasPersistedLootRecord(instance);
            bool lootFlagSet = IsLootGenerated(instance.Config);
            bool isAlreadyGenerated = lootFlagSet && hasSavedContents;

            if (lootFlagSet && !hasSavedContents)
            {
                // Never demoted to a debug-only line: this is the state that used to eat a
                // building's loot, and it is worth seeing in an ordinary log.
                ModLogger.Info($"[LOOT-LOCK] {instance.Config.ResolvedInstanceId}: there is no saved content file, so the 'loot generated' flag is being ignored - the template loot will be kept and filtered again.");
            }

            if (isAlreadyGenerated)
            {
                // Loot already exists in the save: anything without a GUID is a rogue
                // copy created by the clone itself and would duplicate items.
                var allGearInside = InteriorScan.Gear(instance.MasterInterior);
                int deletedRogueCount = 0;

                foreach (var gear in allGearInside)
                {
                    if (gear == null) continue;
                    var guidComponent = gear.GetComponent<Il2Cpp.ObjectGuid>();

                    if (guidComponent == null || string.IsNullOrEmpty(ModGuid(guidComponent)))
                    {
                        UnityEngine.Object.Destroy(gear.gameObject);
                        deletedRogueCount++;
                    }
                }
                if (s_DebugBounds) ModLogger.Info($"[Rogue-Cleanup] {instance.Config.ResolvedInstanceId}: Force cleared {deletedRogueCount} rogue objects.");
            }
            else
            {
                // Keyed by InstanceId so the same scene produces different GUIDs in
                // different buildings.
                GenerateDeterministicPDIDs(instance.MasterInterior, instance.Config.ResolvedInstanceId);
                s_LoadTrace?.End("pdid");
                s_LoadTrace?.Begin();

                if (IsInitialLootRollEnabled)
                {
                    // The flag is NOT written here; PerformInitialLootRoll writes it once
                    // the roll is done. Writing it early caused the filter
                    // (RandomSpawnObject) to be destroyed before it could ever run.
                    instance.PendingInitialLootRoll = true;
                }
                else
                {
                    // With the roll disabled the old behaviour is preserved exactly.
                    SetLootGenerated(instance.Config, true);
                }
            }

            s_LoadTrace?.End("roll-prepare");
            s_LoadTrace?.Begin();
            SpatialDeduplication(instance.MasterInterior);
            s_LoadTrace?.End("position-dedup");
            s_LoadTrace?.Begin();
            DestroyDuplicateGuidGear(instance);
            s_LoadTrace?.End("guid-dedup");
        }

        private static void DestroyDuplicateGuidGear(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;

            var insideGuidComponents = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.ObjectGuid>(true);
            if (insideGuidComponents.Length == 0) return;

            var insideKeys = new HashSet<string>();
            foreach (var objectGuid in insideGuidComponents)
            {
                if (objectGuid == null) continue;
                string key = ModGuid(objectGuid);
                if (!string.IsNullOrEmpty(key)) insideKeys.Add(key);
            }
            if (insideKeys.Count == 0) return;

            // Scene-wide, count ONLY our own keys.
            var counts = new Dictionary<string, int>(insideKeys.Count);
            foreach (var guid in SceneScan.GuidsAll())
            {
                if (guid == null) continue;
                string key = ModGuid(guid);
                if (string.IsNullOrEmpty(key) || !insideKeys.Contains(key)) continue;

                int count;
                counts.TryGetValue(key, out count);
                counts[key] = count + 1;
            }

            // Count > 1 means the key exists outside the clone too: drop the clone's copy.
            foreach (var objectGuid in insideGuidComponents)
            {
                if (objectGuid == null || objectGuid.gameObject == null) continue;

                string key = ModGuid(objectGuid);
                if (string.IsNullOrEmpty(key)) continue;

                int count;
                if (!counts.TryGetValue(key, out count) || count <= 1) continue;
                if (objectGuid.GetComponent<Il2Cpp.GearItem>() == null) continue;

                UnityEngine.Object.Destroy(objectGuid.gameObject);
            }
        }

        public static void PerformInitialLootRoll(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;
            if (!instance.PendingInitialLootRoll) return;

            var allRandomSpawnObjects = instance.MasterInterior.GetComponentsInChildren<Il2Cpp.RandomSpawnObject>(true);

            int before = CountActiveGear(instance.MasterInterior);
            int rolled = 0;

            // Totals are collected so the log can show whether the difficulty level is
            // really taking effect.
            int candidateTotal = 0;    // total candidates in m_ObjectList
            int quotaTotal = 0;        // total the game wants for this difficulty
            int preInactiveTotal = 0;  // candidates already disabled before the roll

            // ─── THE SAME BUILDING MUST ROLL THE SAME LOOT EVERY TIME ───
            //
            // A building is only rolled while it has no saved contents, and it keeps no
            // saved contents until the player has been near it and saved. So every load
            // in between rolls it again - and with the global RNG that meant a different
            // cabin every time the player reloaded, which is a reload away from picking
            // the loot you want.
            //
            // Seeding from the playthrough's identity plus the building's id makes the
            // roll a property of THIS building in THIS game: stable across reloads,
            // different in the next playthrough, and different for two buildings sharing
            // one interior scene.
            //
            // The global stream is put back afterwards - the game rolls everything else
            // (weather, wildlife, its own spawns) through it, and leaving it seeded from
            // a fixed value would make all of that repeat too.
            var rngStateBefore = UnityEngine.Random.state;
            UnityEngine.Random.InitState(GetLootRollSeed(instance));

            try
            {
                foreach (var randomSpawnObject in allRandomSpawnObjects)
                {
                    if (randomSpawnObject == null) continue;
                    if (RollSingleSpawner(randomSpawnObject, ref candidateTotal, ref quotaTotal, ref preInactiveTotal)) rolled++;
                }
            }
            finally
            {
                UnityEngine.Random.state = rngStateBefore;
            }

            // The per-item spawn chance comes after the filters, as in the game: only an item
            // a RandomSpawnObject kept is ever active, and only an active item rolls.
            int spawnRolled, spawnRemoved;
            PreRollGearSpawnChance(instance, out spawnRolled, out spawnRemoved);

            int after = CountActiveGear(instance.MasterInterior);

            ModLogger.Info($"[LOOT-ROLL] {instance.Config.ResolvedInstanceId} (mode={GetCurrentModeName()}): {rolled} of {allRandomSpawnObjects.Length} RandomSpawnObjects were filtered out. Candidates={candidateTotal} (disabled before filtering={preInactiveTotal}), difficulty quota={quotaTotal}. Spawn chance: {spawnRemoved} of {spawnRolled} items filtered out. Enabled items: {before} -> {after}.");

            // The loot really has been generated now: only NOW write the flag.
            SetLootGenerated(instance.Config, true);

            instance.PendingInitialLootRoll = false;
        }

        // ─────────────────────────────────────────────────────────────────
        // THE PER-ITEM SPAWN CHANCE, ROLLED BEFORE ANYONE CAN SEE IT
        //
        // RandomSpawnObject is not the only thing that thins out a building's loot. Every
        // GearItem carries its own m_SpawnChance, and the game rolls it in
        // GearItem.ManualStart - the first time GearManager's staggered update reaches the
        // item. That update skips anything that is not isActiveAndEnabled, and a closed
        // clone is inactive, so none of its items roll until the player opens the door. A
        // second or two later the roll lands, and the lantern the player is looking at
        // switches itself off.
        //
        // (Measured, not guessed: the xref cache and a disassembly of GameAssembly.dll,
        // 2026-09-12. ManualStart is RollSpawnChance inlined plus
        // InitializeLastUpdatedTodHours; UpdateItems gates on isActiveAndEnabled.)
        //
        // So the roll is made here, while the clone is still closed, through the game's own
        // GearItem.RollSpawnChance: the same skip rules, the same experience-mode scale, and
        // GameManager.RollSpawnChance seeds from the item's world position, so a building
        // rolls the same way on every load. It sets m_RolledSpawnChance, which is what makes
        // the later ManualStart skip the roll. A miss is SetActive(false) - exactly what an
        // eliminated RandomSpawnObject candidate gets, so the save filter treats both alike.
        //
        // Only the roll is taken over, not ManualStart itself: its other half stamps the
        // item's last-update time, and doing that in the middle of a load would start the
        // item's decay from the wrong hour.
        // ─────────────────────────────────────────────────────────────────
        private static void PreRollGearSpawnChance(SeamlessInteriorInstance instance, out int rolled, out int removed)
        {
            rolled = 0;
            removed = 0;

            Transform rootTransform = instance.MasterInterior.transform;
            foreach (var gear in InteriorScan.Gear(instance.MasterInterior))
            {
                if (gear == null || gear.gameObject == null) continue;
                if (gear.m_RolledSpawnChance) continue;

                // Only what will actually be standing in the building rolls in the game.
                if (!IsHierarchyActiveUpTo(gear.transform, rootTransform)) continue;
                if (IsInsideContainer(gear.transform, rootTransform)) continue;

                try
                {
                    gear.RollSpawnChance();
                }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[LOOT-ROLL] {instance.Config.ResolvedInstanceId}: the spawn chance for '{gear.gameObject.name}' could not be rolled: {exception.Message}");
                    continue;
                }

                rolled++;
                if (!gear.gameObject.activeSelf) removed++;
            }
        }

        // Which playthrough + which building. The save identity tag is preferred over the
        // save NAME, because the game hands out the lowest free slot name to every new
        // game - "sandbox29" alone would give a deleted playthrough's layout back to its
        // replacement (the whole reason SaveIdentity.cs exists).
        private static int GetLootRollSeed(SeamlessInteriorInstance instance)
        {
            string playthrough = !string.IsNullOrEmpty(s_CurrentSaveTag)
                ? s_CurrentSaveTag
                : (SaveGameSystem.m_CurrentSaveName ?? "");

            return StableHash(playthrough + "/" + instance.Config.ResolvedInstanceId);
        }

        // FNV-1a. NOT string.GetHashCode: .NET randomises that per process, which is the
        // one property a seed meant to survive a restart must not have.
        private static int StableHash(string text)
        {
            unchecked
            {
                uint hash = 2166136261u;
                for (int index = 0; index < text.Length; index++)
                {
                    hash ^= text[index];
                    hash *= 16777619u;
                }
                return (int)hash;
            }
        }

        private static string GetCurrentModeName()
        {
            try { return Il2Cpp.ExperienceModeManager.GetCurrentExperienceModeType().ToString(); }
            catch { return "bilinmiyor"; }
        }

        private static int CountActiveGear(GameObject interiorRoot)
        {
            if (interiorRoot == null) return 0;

            Transform rootTransform = interiorRoot.transform;
            int count = 0;
            foreach (var gear in InteriorScan.Gear(interiorRoot))
            {
                if (gear == null || gear.gameObject == null) continue;
                if (IsHierarchyActiveUpTo(gear.transform, rootTransform)) count++;
            }
            return count;
        }

        private static bool RollSingleSpawner(Il2Cpp.RandomSpawnObject randomSpawnObject,
                                              ref int candidateTotal, ref int quotaTotal, ref int preInactiveTotal)
        {
            try
            {
                var list = randomSpawnObject.m_ObjectList;
                if (list == null || list.Length == 0) return false;

                var candidates = new List<GameObject>();
                var weights = new List<int>();

                // m_Weights is optional; missing entries default to weight 1.
                Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int> rawWeights = null;
                try { rawWeights = randomSpawnObject.m_Weights; } catch { }

                for (int index = 0; index < list.Length; index++)
                {
                    var gameObject = list[index];
                    if (gameObject == null) continue;

                    if (!gameObject.activeSelf) preInactiveTotal++;

                    gameObject.SetActive(false);
                    candidates.Add(gameObject);

                    int weight = 1;
                    if (rawWeights != null && index < rawWeights.Length && rawWeights[index] > 0)
                        weight = rawWeights[index];
                    weights.Add(weight);
                }

                if (candidates.Count == 0) return false;
                candidateTotal += candidates.Count;

                int enableCount = 1;
                try { enableCount = randomSpawnObject.GetNumObjectsToEnableCurrentXPMode(); }
                catch { }

                enableCount = Mathf.Clamp(enableCount, 0, candidates.Count);
                quotaTotal += enableCount;

                // Weighted selection without repetition: each round draws one of the
                // remaining candidates by weight and removes it from the pool.
                for (int picked = 0; picked < enableCount; picked++)
                {
                    int total = 0;
                    for (int innerIndex = 0; innerIndex < weights.Count; innerIndex++) total += weights[innerIndex];
                    if (total <= 0) break;

                    int roll = UnityEngine.Random.Range(0, total);
                    int chosen = weights.Count - 1;
                    for (int innerIndex = 0; innerIndex < weights.Count; innerIndex++)
                    {
                        roll -= weights[innerIndex];
                        if (roll < 0) { chosen = innerIndex; break; }
                    }

                    candidates[chosen].SetActive(true);
                    candidates.RemoveAt(chosen);
                    weights.RemoveAt(chosen);
                }

                return true;
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[LOOT-ROLL] Filtering failed: {exception.Message}");
                return false;
            }
        }

        // ─────────────────────────────────────────────────────────────────
        // SCENE-WIDE CLEANUPS
        //
        // These two cleanups are NOT building specific - they concern the whole scene.
        // Because they are called from Run(), they used to repeat 15 times on a
        // 15-building map, rescanning the scene each time.
        //
        // They now run once per scene, and are forced once more at the end of loading
        // (when all buildings are ready) so the boxes produced by the game's own save
        // restore during loading are caught as well.
        // ─────────────────────────────────────────────────────────────────

        public static int s_SceneGeneration = 0;

        private static int s_LostAndFoundCleanedGeneration = -1;
        private static int s_OrphanPlaceablesCleanedGeneration = -1;

        public static void ResetSceneWideCleanupState()
        {
            s_SceneGeneration++;
            s_LostAndFoundCleanedGeneration = -1;
            s_OrphanPlaceablesCleanedGeneration = -1;
        }

        public static void CleanupLostAndFoundBoxes(bool force = false)
        {
            if (!force && s_LostAndFoundCleanedGeneration == s_SceneGeneration) return;
            s_LostAndFoundCleanedGeneration = s_SceneGeneration;

            var containers = SceneScan.ContainersAll();
            int count = 0;
            foreach (var container in containers)
            {
                if (container == null || container.gameObject == null) continue;
                if (container.gameObject.name.IndexOf("CONTAINER_InaccessibleGear", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    container.gameObject.name.IndexOf("LostAndFound", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    UnityEngine.Object.Destroy(container.gameObject);
                    count++;
                }
            }
            if (s_DebugBounds && count > 0) ModLogger.Info($"[L&F-CLEANUP] Destroyed {count} InaccessibleGear boxes.");
        }

        // Gives every item in a clone a stable, unique id derived from the building and
        // the item's local position, so the save system can tell copies apart.
        private static void GenerateDeterministicPDIDs(GameObject interiorRoot, string baseName)
        {
            if (interiorRoot == null) return;
            var allGear = InteriorScan.Gear(interiorRoot);

            foreach (var gear in allGear)
            {
                if (gear == null) continue;
                var guidComponent = gear.GetComponent<Il2Cpp.ObjectGuid>();
                if (guidComponent == null) guidComponent = gear.gameObject.AddComponent<Il2Cpp.ObjectGuid>();

                if (string.IsNullOrEmpty(ModGuid(guidComponent)))
                {
                    Vector3 localPosition = interiorRoot.transform.InverseTransformPoint(gear.transform.position);
                    string cleanName = gear.gameObject.name.Replace("(Clone)", "").Trim();
                    // Built from the building's InstanceId, so the same scene used by
                    // different buildings never clashes.
                    SetModGuid(guidComponent, $"{baseName}_{cleanName}_{localPosition.x:F2}_{localPosition.y:F2}_{localPosition.z:F2}");
                }
            }
        }

        // Maximum distance for two items to count as copies of each other (m).
        private const float DEDUP_RADIUS = 0.05f;

        private static void SpatialDeduplication(GameObject interiorRoot)
        {
            if (interiorRoot == null) return;

            var allGearInside = InteriorScan.Gear(interiorRoot);
            if (allGearInside.Length == 0) return;

            // Only outside items near the inside items can be candidates; a coarse box
            // rejects the rest up front.
            Transform rootTransform = interiorRoot.transform;
            Bounds insideBox = new Bounds(allGearInside[0].transform.position, Vector3.zero);
            for (int index = 1; index < allGearInside.Length; index++)
            {
                if (allGearInside[index] == null) continue;
                insideBox.Encapsulate(allGearInside[index].transform.position);
            }
            insideBox.Expand(1f);

            // Put the outside candidates into the spatial hash (name cleaned once).
            var grid = new Dictionary<long, List<DedupEntry>>();
            foreach (var gearItem in DedupCandidates(insideBox, rootTransform))
            {
                if (gearItem == null || gearItem.gameObject == null) continue;

                Vector3 position = gearItem.transform.position;
                if (!insideBox.Contains(position)) continue;
                if (gearItem.transform.root == rootTransform || gearItem.transform.IsChildOf(rootTransform)) continue;

                DedupEntry entry;
                entry.name = CleanGearName(gearItem.gameObject.name);
                entry.Position = position;

                long key = DedupCellKey(position);
                List<DedupEntry> bucket;
                if (!grid.TryGetValue(key, out bucket))
                {
                    bucket = new List<DedupEntry>(2);
                    grid[key] = bucket;
                }
                bucket.Add(entry);
            }

            if (grid.Count == 0) return;

            float squaredRadius = DEDUP_RADIUS * DEDUP_RADIUS;

            foreach (var insideGear in allGearInside)
            {
                if (insideGear == null || insideGear.gameObject == null) continue;

                Vector3 position = insideGear.transform.position;
                string insideName = CleanGearName(insideGear.gameObject.name);

                if (HasDuplicateNear(grid, insideName, position, squaredRadius))
                    UnityEngine.Object.Destroy(insideGear.gameObject);
            }
        }

        // Loose gear around the building. The physics query costs what stands there; the whole-scene
        // search was 36-80 ms per building per load (216 at Camp Office). The exit purge catches a miss.
        private static IEnumerable<Il2Cpp.GearItem> DedupCandidates(Bounds box, Transform rootTransform)
        {
            if (!IsFastInteriorToggleEnabled) return SceneScan.GearAll();

            var gear = new List<Il2Cpp.GearItem>();
            var placeables = new List<Il2CppTLD.Placement.Placeable>();
            if (CollectLooseInBox(box.center, box.extents, rootTransform, gear, placeables, new HashSet<System.IntPtr>()) < 0)
                return SceneScan.GearAll();
            return gear;
        }

        private struct DedupEntry
        {
            public string name;
            public Vector3 Position;
        }

        private static string CleanGearName(string raw)
        {
            return raw.Replace("(Clone)", "").Trim();
        }

        private static long DedupCellKey(Vector3 position)
        {
            return PackCell(
                Mathf.FloorToInt(position.x / DEDUP_RADIUS),
                Mathf.FloorToInt(position.y / DEDUP_RADIUS),
                Mathf.FloorToInt(position.z / DEDUP_RADIUS));
        }

        // 21 bits per axis: collision free up to +-52 km.
        private static long PackCell(int cellX, int cellY, int cellZ)
        {
            return ((long)(cellX & 0x1FFFFF) << 42) | ((long)(cellY & 0x1FFFFF) << 21) | (long)(cellZ & 0x1FFFFF);
        }

        // Checks the 3x3x3 cell neighbourhood, since a match can sit just across a cell border.
        private static bool HasDuplicateNear(Dictionary<long, List<DedupEntry>> grid,
                                             string name, Vector3 position, float squaredRadius)
        {
            int cellX = Mathf.FloorToInt(position.x / DEDUP_RADIUS);
            int cellY = Mathf.FloorToInt(position.y / DEDUP_RADIUS);
            int cellZ = Mathf.FloorToInt(position.z / DEDUP_RADIUS);

            for (int offsetX = -1; offsetX <= 1; offsetX++)
                for (int offsetY = -1; offsetY <= 1; offsetY++)
                    for (int offsetZ = -1; offsetZ <= 1; offsetZ++)
                    {
                        List<DedupEntry> bucket;
                        if (!grid.TryGetValue(PackCell(cellX + offsetX, cellY + offsetY, cellZ + offsetZ), out bucket)) continue;

                        for (int deepestIndex = 0; deepestIndex < bucket.Count; deepestIndex++)
                        {
                            if (!string.Equals(bucket[deepestIndex].name, name, System.StringComparison.Ordinal)) continue;
                            if ((bucket[deepestIndex].Position - position).sqrMagnitude < squaredRadius) return true;
                        }
                    }

            return false;
        }

        // Marks the clone's placeables as invalidated so the game does not adopt them.
        private static void InvalidateInteriorPlaceables(GameObject interiorRoot)
        {
            if (interiorRoot == null) return;
            var placeables = InteriorScan.Placeables(interiorRoot);
            foreach (var placeable in placeables) { if (placeable != null) placeable.m_Invalidated = true; }
        }

        private static void CollectInteriorPlaceableGuids(GameObject interiorRoot)
        {
            PlaceableFindOrCreatePatch.s_InteriorPlaceableGuids.Clear(); // safe to be global: only one building is cloned at a time
            if (interiorRoot == null) return;
            var placeables = InteriorScan.Placeables(interiorRoot);
            foreach (var placeable in placeables)
            {
                if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid))
                    PlaceableFindOrCreatePatch.s_InteriorPlaceableGuids.Add(placeable.m_Guid);
            }
        }

        private static void CleanupOrphanPlaceables(bool force = false)
        {
            if (!force && s_OrphanPlaceablesCleanedGeneration == s_SceneGeneration) return;
            s_OrphanPlaceablesCleanedGeneration = s_SceneGeneration;

            string suffix = Il2CppTLD.Placement.Placeable.SPAWNED_NAME_SUFFIX;
            if (string.IsNullOrEmpty(suffix)) suffix = " (PLACED)";

            var allPlaceables = SceneScan.PlaceablesAll();
            foreach (var placeable in allPlaceables)
            {
                if (placeable == null || placeable.gameObject == null) continue;

                // Cheapest filter first: reading the scene name is a string access, but
                // still cheaper than a name search plus a parent-chain walk.
                string sceneName = placeable.gameObject.scene.name;
                bool isOrphan = (sceneName == "DontDestroyOnLoad" || string.IsNullOrEmpty(sceneName));
                if (!isOrphan) continue;

                if (!placeable.gameObject.name.Contains(suffix)) continue;
                if (IsUnderAnyMasterInterior(placeable.transform)) continue;

                // NEVER delete items on the player, in their hands or in their inventory.
                if (IsPlayerOrInventory(placeable.transform)) continue;

                // NEVER delete anything sitting under the game's own placement root.
                //
                // IsPlayerOrInventory only looks at the object's OWN name, and a placed
                // object is called something like "OBJ_BandSaw_Prefab (PLACED)" - the
                // "DesignPlaceables" it hangs under is its PARENT. So the guard above
                // misses every one of them, and this cleanup would happily destroy the
                // furniture the player set down outside the building.
                if (IsUnderPlacementRoot(placeable.transform))
                {
                    ModLogger.Info($"[ORPHAN-CLEANUP] '{placeable.gameObject.name}' preserved - it is under the game's own placement root.");
                    continue;
                }

                ModLogger.Warning($"[ORPHAN-CLEANUP] '{placeable.gameObject.name}' destroyed (scene='{sceneName}', parent='{(placeable.transform.parent != null ? placeable.transform.parent.name : "ROOT")}').");

                UnityEngine.Object.Destroy(placeable.gameObject);
            }
        }

        private static bool IsUnderAnyMasterInterior(Transform transform)
        {
            if (transform == null) return false;
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance.MasterInterior == null) continue;
                if (transform.IsChildOf(instance.MasterInterior.transform)) return true;
            }
            return false;
        }

        // ─────────────────────────────────────────────────────────────────
        // ONLY SWITCH BACK ON WHAT THIS MOD SWITCHED OFF
        //
        // A combination safe inside a clone could not be clicked at all: no icon, no
        // hover line, nothing. Everything readable on it was healthy - the interaction
        // reported IsEnabled and CanInteract, produced its hover text, and performing it
        // by hand opened the safe - and the game's own pick for the crosshair was still
        // NULL. The answer came from comparing it against the SAME safe in Carter Dam,
        // which the mod does not clone and where it works:
        //
        //   working : MeshCollider(off)  BoxCollider(on)
        //   broken  : MeshCollider(ON)   BoxCollider(on)
        //
        // The game ships that safe with its MeshCollider DISABLED and drives the
        // interaction off the box. The pass below used to switch every collider of every
        // GearItem and Placeable on, and the safe is a Placeable - so the mesh came back,
        // and with it in the way the crosshair never settled on the object.
        //
        // "visible = true" cannot mean "enable everything": this code has no idea why a
        // collider was off, and half the time the answer is "because the game wanted it
        // off". So the ones it disables are written down, and those are the only ones it
        // ever puts back. Anything the scene shipped disabled stays disabled, which is
        // what it was for.
        //
        // RENDERERS ARE LEFT AS THEY WERE. The same argument applies to them - an object
        // with LOD levels always has all but one switched off - but that is a separate
        // symptom with a separate blast radius, and this fix is for the one that was
        // measured.
        // ─────────────────────────────────────────────────────────────────
        // KEPT FOR THE WHOLE SESSION, ON PURPOSE.
        //
        // The obvious thing is to clear this when the region changes, since the colliders
        // it names are destroyed with the old scene. That is the dangerous thing. A
        // building can be HIDDEN when a scene reset lands - its colliders switched off and
        // written down here - and clearing the record would mean the mod no longer knows
        // it owes them, so they would stay off for good. That is precisely the "visible
        // but not interactive" defect this whole repair pass was written for.
        //
        // Left alone, the record holds a few thousand integers over a session and its only
        // failure mode is an instance id being handed out again to a different collider,
        // which would re-enable one object the scene shipped disabled - the old behaviour,
        // for one object, rarely. That is the cheaper mistake by a wide margin.
        // THE COLLIDER ITSELF IS KEPT, NOT JUST ITS ID.
        //
        // The id alone answers "do we owe this one?", which is all the hide pass needs.
        // The repair pass asks the opposite question - "which ones do we owe?" - and with
        // only ids it could not answer it: it had to walk every GearItem and every
        // Placeable in the building and ask about each collider in turn. On a base with
        // 3700 items that was 8500 component scans and 220 ms per door transition,
        // to switch a handful of colliders back on.
        //
        // Holding the reference makes the debt directly iterable, so the repair costs what
        // the debt costs instead of what the building costs.
        internal static readonly Dictionary<int, Collider> s_CollidersWeDisabled = new Dictionary<int, Collider>();

        // True when this mod is the reason the collider is off.
        private static bool WeDisabled(Collider collider)
        {
            return collider != null && s_CollidersWeDisabled.ContainsKey(collider.GetInstanceID());
        }

        private static void ForgetDisabledCollider(Collider collider)
        {
            if (collider != null) s_CollidersWeDisabled.Remove(collider.GetInstanceID());
        }

        // Sets the visibility and collision of an object (and all its children).
        // NOTE: Renderer, not MeshRenderer - SkinnedMeshRenderer, ParticleSystemRenderer
        // and LineRenderer have to be switched off too, otherwise part of the item stays
        // visible from outside.
        internal static void SetObjectVisualState(GameObject gameObject, bool visible)
        {
            if (gameObject == null) return;

            // Its collider goes off below: an item with live physics would fall through the floor.
            if (!visible) FreezeGearPhysics(gameObject.GetComponent<Il2Cpp.GearItem>());

            foreach (var renderer in InteriorScan.Renderers(gameObject)) if (renderer != null) renderer.enabled = visible;

            foreach (var collider in InteriorScan.Colliders(gameObject))
            {
                if (collider == null) continue;

                if (!visible)
                {
                    // Remember it only if WE are the ones turning it off; a collider that
                    // was already off is not ours to give back later.
                    if (collider.enabled)
                    {
                        s_CollidersWeDisabled[collider.GetInstanceID()] = collider;
                        collider.enabled = false;
                    }
                    continue;
                }

                if (collider.enabled) continue;
                if (!WeDisabled(collider)) continue;

                collider.enabled = true;
                s_CollidersWeDisabled.Remove(collider.GetInstanceID());
            }
        }

        public static int AdoptStrayInteriorObjects(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return 0;
            if (instance.InteriorTrigger == null) return 0; // no volume test possible: leave it alone

            Transform interiorTransform = instance.MasterInterior.transform;

            // The coarse world AABB is computed once and applied to every candidate:
            // nearly all of the thousands of items in the scene are rejected with a single
            // float comparison, without walking any parent chain.
            Bounds filter;
            bool hasFilter = TryGetWorldFilterBounds(instance, out filter);

            // TWO PHASES, because the deciding test needs the clone to be OPEN.
            //
            // The cheap filters run first and reject essentially everything. Whatever
            // survives is then checked for a roof overhead - the test that separates a
            // crate genuinely standing indoors from one on the porch, which the
            // axis-aligned volume cannot tell apart. Adopting the latter dragged the
            // player's meat, beds and chairs into the building, where they vanished from
            // the world the moment the clone closed.
            //
            // Collecting first means the clone is toggled at most ONCE per sweep rather
            // than once per candidate.
            var candidates = new List<Transform>();

            foreach (var gear in SceneScan.GearAll())
            {
                if (gear == null || gear.gameObject == null) continue;
                if (!IsAdoptableStray(instance, hasFilter, filter, gear.transform)) continue;
                candidates.Add(gear.transform);
            }

            foreach (var placeable in SceneScan.PlaceablesAll())
            {
                if (placeable == null || placeable.gameObject == null) continue;
                if (!IsAdoptableStray(instance, hasFilter, filter, placeable.transform)) continue;
                candidates.Add(placeable.transform);
            }

            // What mods built in here (an Architect wall): no shrunk volume, it is often built right against the walls.
            foreach (var root in ModOwnedRoots())
            {
                if (root == null || (hasFilter && !filter.Contains(root.position))) continue;
                if (!instance.IsPositionInVolume(root.position) || BelongsToAnotherInstance(instance, root)) continue;
                candidates.Add(root);
            }

            if (candidates.Count == 0) return 0;

            int adopted = 0;
            bool wasActive = instance.MasterInterior.activeSelf;
            if (!wasActive) instance.MasterInterior.SetActive(true);

            try
            {
                foreach (var transform in candidates)
                {
                    if (transform == null || transform.gameObject == null) continue;

                    // An object left where a parked room used to stand is judged, and then placed,
                    // where the room is now. See TryCarryStrayToParkedRoom.
                    Vector3 at = transform.position;
                    bool carried = hasFilter && !filter.Contains(at) && TryCarryStrayToParkedRoom(instance, transform, filter, ref at);
                    bool standsInParkedRoom = !carried && instance.IsPositionInParkedRoom(at, 0f);
                    if (!standsInParkedRoom && !instance.IsPositionInsideRaycastOnly(at, SeamlessInteriorInstance.ITEM_RAY_ORIGIN_LIFT)) continue;
                    if (carried && !CarryStrayIntoParkedRoom(instance, transform, at)) continue;   // a leaked copy: the purge's

                    // Named at normal level for the first few. Adoption is what physically
                    // moves an object out of the world and into the building, so when
                    // something the player left by the door goes missing, this line is
                    // where it went.
                    if (adopted < 10)
                        ModLogger.Info($"[ADOPT] {instance.Config.ResolvedInstanceId}: '{transform.gameObject.name}' was attached to the clone scene.");

                    transform.SetParent(interiorTransform, true);
                    FreezeGearPhysics(transform.GetComponent<Il2Cpp.GearItem>());
                    adopted++;

                    // A placeable from outside the template is the player's own: save it in full.
                    // Otherwise only its position was kept and the clone prune erased it from the game's save too.
                    MarkAdoptedPlaceableAsSpawned(instance, transform);
                }
            }
            finally
            {
                if (!wasActive) instance.MasterInterior.SetActive(false);
            }

            return adopted;
        }

        private static void MarkAdoptedPlaceableAsSpawned(SeamlessInteriorInstance instance, Transform transform)
        {
            var placeable = transform.GetComponent<Il2CppTLD.Placement.Placeable>();
            if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) return;
            if (!instance.SpawnedPlaceableGuids.Add(placeable.m_Guid)) return;
            if (placeable.gameObject.activeSelf) instance.SpawnedShouldBeActive.Add(placeable.m_Guid);
            ModLogger.Info($"[ADOPT] {instance.Config.ResolvedInstanceId}: '{placeable.gameObject.name}' will be saved as the player's own object.");
        }

        private const float OPEN_ROOM_KEEP_MARGIN = 0.5f;

        private static bool BelongsToAnotherInstance(SeamlessInteriorInstance instance, Transform transform)
        {
            if (transform == null) return false;

            foreach (var other in ActiveInteriors.Values)
            {
                if (other == instance || other.MasterInterior == null) continue;
                if (transform.IsChildOf(other.MasterInterior.transform)) return true;
                // The whole open room, walls included: shrunk, the basement's hide pass took the house's moved furniture by the walls.
                if (other.MasterInterior.activeSelf && other.IsPositionInVolume(transform.position, OPEN_ROOM_KEEP_MARGIN)) return true;
            }
            return false;
        }

        // Decides whether a transform is a "stray" object that can be adopted into the
        // clone scene.
        //
        // CONDITION ORDER IS FOR PERFORMANCE: they are all ANDed so the result is the
        // same, but the cheapest and most discriminating tests come first. For the vast
        // majority of the thousands of items in the scene no parent chain is walked and
        // no string is read.
        private static bool IsAdoptableStray(SeamlessInteriorInstance instance, bool hasFilter, Bounds filter, Transform transform)
        {
            if (transform == null) return false;

            Vector3 position = transform.position;

            // 1) Coarse AABB - a single float comparison.
            //    ...and for a parked room, the same comparison where the room USED to stand. See
            //    TryCarryStrayToParkedRoom: the rest of the tests then judge the carried position.
            if (hasFilter && !filter.Contains(position) && !TryCarryStrayToParkedRoom(instance, transform, filter, ref position)) return false;

            // 2) Geometric volume test - does not rely on raycasts, so items on tables and
            //    shelves or near the ceiling are caught too. The volume is shrunk slightly
            //    so outdoor items in a doorway or against a wall are not swept in.
            //    A parked room hangs alone above its building, so its whole box counts.
            if (!instance.IsPositionInParkedRoom(position, 0f) && !instance.IsPositionInVolume(position, -0.7f)) return false;

            // 3) Already under this clone?
            if (transform.IsChildOf(instance.MasterInterior.transform)) return false;

            // 4) Fixed to a building's outside walls: it stays with the shell.
            if (IsOnExteriorShell(transform)) return false;

            // 5) NEVER touch objects on the player, in their hands or in their inventory.
            if (IsPlayerOrInventory(transform)) return false;

            // 6) If it is part of another clone scene, or inside the volume of another
            //    clone that is currently OPEN (a basement and the floor above can overlap),
            //    leave it to that instance.
            return !BelongsToAnotherInstance(instance, transform);
        }

        // Part of an exterior shell (the hangar's door signs): outdoor scenery, never building content.
        private static bool IsOnExteriorShell(Transform transform)
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                GameObject shell = instance.ExteriorShell;
                if (shell != null && transform.IsChildOf(shell.transform)) return true;
            }
            return false;
        }

        public static void SetInteriorItemsVisible(SeamlessInteriorInstance instance, bool visible)
        {
            if (instance == null || instance.MasterInterior == null) return;

            // Hot path, called on door transitions. The whole block runs inside one scan
            // scope: AdoptStrayInteriorObjects and the "non-child items" safety net below
            // share the same scene scan (2 full scans instead of 4).
            //
            // Sharing is safe because the block never CREATES anything. The one step that
            // destroys - PurgeLeakedCloneGearDuplicates - calls
            // SceneScan.InvalidateVolatile() itself, so the snapshot the rest of the block
            // reads is taken again after it, never over dead references.
            if (visible) SettlePendingGear(instance);

            SceneScan.Begin();
            try
            {
                bool quick = !visible && QuickExitSearch(instance);
                SetInteriorItemsVisibleCore(instance, visible);

                if (!visible && !quick && PerfProbe.On)
                    ModLogger.Info($"[PERF-EXIT] {instance.Config.ResolvedInstanceId}: full scene search");
            }
            finally
            {
                SceneScan.SetLocal(null, null);
                SceneScan.End();
            }

            // Every way into a room shows its items through here.
            if (visible) SyncBoxSectors(instance);
        }

        // ─── QUICK SEARCH ON THE WAY OUT ───
        //
        // The hide pass only needs the loose objects around this building, but finding them
        // walked every item in the region: 150-400 ms a door on a full Camp Office, measured.
        // A physics query over the building's box finds them for the cost of what stands there.
        //
        // It sees only objects with a live collider. Tested 2026-10-12 on a crowded pre-mod
        // Camp Office: the first exit adopted the same items the whole-scene search did, once
        // the parked room's old spot was queried too. The stray sweep still searches the scene.
        private const int QUICK_EXIT_BUFFER = 16384;
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider> s_QuickExitHits;

        private static bool QuickExitSearch(SeamlessInteriorInstance instance)
        {
            // Also used while the region loads: every closed building is hidden this way, and a
            // whole-scene search each cost 95-300 ms, measured (15 buildings on Mystery Lake).
            if (!IsFastInteriorToggleEnabled) return false;

            // The widest margin any of the three passes uses (the purge's).
            Bounds box;
            if (!TryGetWorldFilterBounds(instance, out box, 1.6f)) return false;

            long perf = PerfProbe.Begin();
            Transform masterTransform = instance.MasterInterior.transform;
            var gear = new List<Il2Cpp.GearItem>();
            var placeables = new List<Il2CppTLD.Placement.Placeable>();
            var seen = new HashSet<System.IntPtr>();

            int count = CollectLooseInBox(box.center, box.extents, masterTransform, gear, placeables, seen);
            if (count < 0) return false;

            // A PARKED ROOM ALSO HAS ITS OLD SPOT, at the building, where a pre-mod save's
            // items and the game's leaked copies lie (see TryCarryStrayToParkedRoom). Missed
            // here in a test: six items there were only adopted by the stray sweep a load later.
            if (instance.Config.IsParked)
            {
                // ParkedInteriorPoint maps the old spot to the room; walk it back a few steps.
                Vector3 old = box.center - instance.Config.ParkOffset;
                for (int index = 0; index < 4; index++) old -= ParkedInteriorPoint(instance, old) - box.center;

                // A cube around the box's diagonal covers it at any turn of the room.
                int oldCount = CollectLooseInBox(old, Vector3.one * box.extents.magnitude, masterTransform, gear, placeables, seen);
                if (oldCount < 0) return false;
                count += oldCount;
            }

            SceneScan.SetLocal(gear.ToArray(), placeables.ToArray());

            if (PerfProbe.On)
                ModLogger.Info($"[PERF-EXIT] {instance.Config.ResolvedInstanceId}: quick search {count} colliders, {gear.Count} items, {placeables.Count} furniture ({(System.Diagnostics.Stopwatch.GetTimestamp() - perf) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} ms)");
            return true;
        }

        // Loose gear and placeables with a collider in the box. -1 when the buffer overflowed.
        private static int CollectLooseInBox(Vector3 center, Vector3 extents, Transform masterTransform,
            List<Il2Cpp.GearItem> gear, List<Il2CppTLD.Placement.Placeable> placeables, HashSet<System.IntPtr> seen)
        {
            if (s_QuickExitHits == null)
                s_QuickExitHits = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider>(QUICK_EXIT_BUFFER);

            // Moved transforms reach the physics scene only at its next step; a load may not have had one.
            Physics.SyncTransforms();

            int count = Physics.OverlapBoxNonAlloc(center, extents, s_QuickExitHits,
                                                   Quaternion.identity, ~0, QueryTriggerInteraction.Collide);
            if (count >= QUICK_EXIT_BUFFER) return -1;

            for (int index = 0; index < count; index++)
            {
                Collider collider = s_QuickExitHits[index];
                if (collider == null) continue;
                if (collider.transform.IsChildOf(masterTransform)) continue;   // the building's own

                var gearItem = collider.GetComponentInParent<Il2Cpp.GearItem>();
                if (gearItem != null && seen.Add(gearItem.Pointer)) gear.Add(gearItem);

                var placeable = collider.GetComponentInParent<Il2CppTLD.Placement.Placeable>();
                if (placeable != null && seen.Add(placeable.Pointer)) placeables.Add(placeable);
            }
            return count;
        }

        private static void SetInteriorItemsVisibleCore(SeamlessInteriorInstance instance, bool visible)
        {
            // WHEN HIDING: adopt the stray objects first. After that everything in the
            // clone scene is under MasterInterior and SetActive(false) switches it all off
            // at once - no item is left hanging outside.
            if (!visible)
            {
                long perfAdopt = PerfProbe.Begin();
                AdoptStrayInteriorObjects(instance);
                PerfProbe.End(PerfProbe.Section.ExitAdopt, perfAdopt);

                // ...and then throw away the copies of this building's own loot that the
                // GAME's save put back into the region. Adoption cannot be relied on for
                // those: it needs a roof and a floor inside a shrunk volume, which a
                // trailer-sized interior barely has. Left behind they are not children of
                // MasterInterior, so the SetActive(false) below cannot hide them and they
                // stay hanging in the air once the player is outside.
                // (see SeamlessInteriorsMod.GearLeak.cs)
                long perfPurge = PerfProbe.Begin();
                PurgeLeakedCloneGearDuplicates(instance);
                PerfProbe.End(PerfProbe.Section.ExitPurge, perfPurge);
            }

            Transform masterTransform = instance.MasterInterior.transform;

            // ─────────────────────────────────────────────────────────────
            // THE BUILDING'S OWN CONTENTS ARE HIDDEN BY DEACTIVATING THE BUILDING
            //
            // Every object handled below is a child of MasterInterior, and the only
            // caller that hides (HideInteriorCompletely) calls MasterInterior
            // .SetActive(false) on the very next line. Unity then stops drawing and
            // colliding the whole subtree on its own, whatever each object's individual
            // enabled flags say. Switching those flags off first changes nothing that is
            // visible - and every flag switched off has to be switched back on when the
            // player returns, which is the other half of the cost.
            //
            // MEASURED on a 15-building Mystery Lake save: 4958 gear and placeables under
            // the clones, each asked for its Renderers and its Colliders on the way in and
            // again on the way out - about 10000 component searches per door. The door
            // took 885 ms, 446 of it here.
            //
            // WHAT STILL HAPPENS, AND WHY IT HAS TO:
            //   * the adoption and purge above, which decide WHICH objects are children
            //     in the first place - SetActive can only hide what it owns;
            //   * the safety net below, for objects inside the building's volume that are
            //     NOT children of it. Deactivating the clone cannot touch those, so they
            //     keep their explicit switch-off, and RepairSpawnedPlaceables still
            //     depends on that being how they got hidden;
            //   * paying back what earlier versions (or the safety net) switched off -
            //     RestoreInteriorItemColliders reads that debt directly and the door
            //     calls it, so a save upgraded mid-play gets its colliders back.
            //
            // Turned off by the FastInteriorToggle preference, which restores the old
            // object-by-object behaviour exactly.
            // ─────────────────────────────────────────────────────────────
            if (!IsFastInteriorToggleEnabled)
            {
                // WHY THERE IS NO "activeInHierarchy" FILTER: re-enabling (visible=true)
                // used to skip items whose hierarchy was inactive. Their colliders had
                // been disabled while hiding, so they STAYED disabled. Renderers, on the
                // other hand, are re-enabled in bulk unconditionally in three places (end
                // of Run(), TryBatchUpdateEnvironment, PortalPatches), so once the item
                // became visible again it was "visible but not interactive": neither
                // pickable nor selectable in placement (Y) mode.
                //
                // Enabling the collider/renderer of a disabled GameObject is harmless -
                // while the object is off it is neither drawn nor part of physics - and
                // leaves it in the right state for when it is switched on.
                var childGear = InteriorScan.Gear(instance.MasterInterior);
                foreach (var gear in childGear)
                {
                    if (gear == null || gear.gameObject == null) continue;
                    if (PlayerRefs.IsPlayerRoot(gear.transform.root)) continue;

                    SetObjectVisualState(gear.gameObject, visible);
                }

                var childPlaceables = InteriorScan.Placeables(instance.MasterInterior);
                foreach (var placeable in childPlaceables)
                {
                    if (placeable == null || placeable.gameObject == null) continue;
                    if (PlayerRefs.IsPlayerRoot(placeable.transform.root)) continue;

                    SetObjectVisualState(placeable.gameObject, visible);
                }
            }

            // ─────────────────────────────────────────────────────────────
            // OBJECTS IN THE BUILDING THAT THE CLONE DOES NOT OWN
            //
            // Items dropped just inside a doorway, furniture the adoption pass could not
            // claim (found while InteriorTrigger was missing). Deactivating the clone
            // cannot hide these, so they are the one set that still needs switching off
            // and on by hand.
            //
            // GIVING THEM BACK DOES NOT NEED A SEARCH. Finding them costs two
            // whole-scene searches - FindObjectsOfType over roughly 5000 gear and 1300
            // placeables, 43-176 ms each - and after Faz 3 that was most of what a door
            // still cost. The hide pass already knows which objects it touched, so it
            // writes them down and the show pass reads the list instead.
            //
            // The search still runs on the way OUT, because that is when they have to be
            // found, and it shares its scan with the adoption above.
            // ─────────────────────────────────────────────────────────────
            if (visible && instance.OutsidersRecorded)
            {
                for (int index = 0; index < instance.HiddenOutsiders.Count; index++)
                {
                    GameObject gameObject = instance.HiddenOutsiders[index];
                    if (gameObject == null) continue;   // destroyed since; nothing to give back

                    SetObjectVisualState(gameObject, true);
                }
                instance.HiddenOutsiders.Clear();
                return;
            }

            // CONDITION ORDER: the AABB pre-filter now comes FIRST. It used to be last, so
            // every item in the scene first ran IsChildOf + IsPlayerOrInventory +
            // BelongsToAnotherInstance (15 instances x 2 IsChildOf).
            Bounds filterBounds;
            if (TryGetWorldFilterBounds(instance, out filterBounds, 1.2f))
            {
                // Hiding: this is the list the next show pass will read.
                if (!visible)
                {
                    instance.HiddenOutsiders.Clear();
                    instance.OutsidersRecorded = true;
                }

                foreach (var gear in SceneScan.GearAll())
                {
                    if (gear == null || gear.gameObject == null) continue;
                    if (!filterBounds.Contains(gear.transform.position)) continue; // AABB pre-filter
                    if (gear.transform.IsChildOf(masterTransform)) continue; // already handled above
                    if (IsOnExteriorShell(gear.transform)) continue; // shown and hidden with its shell
                    if (IsPlayerOrInventory(gear.transform)) continue;
                    if (BelongsToAnotherInstance(instance, gear.transform)) continue;

                    if (IsPositionInsideFull(instance, gear.transform.position))
                    {
                        SetObjectVisualState(gear.gameObject, visible);
                        if (!visible) instance.HiddenOutsiders.Add(gear.gameObject);
                    }
                }

                foreach (var placeable in SceneScan.PlaceablesAll())
                {
                    if (placeable == null || placeable.gameObject == null) continue;
                    if (!filterBounds.Contains(placeable.transform.position)) continue;
                    if (placeable.transform.IsChildOf(masterTransform)) continue;
                    if (IsOnExteriorShell(placeable.transform)) continue;
                    if (IsPlayerOrInventory(placeable.transform)) continue;
                    if (BelongsToAnotherInstance(instance, placeable.transform)) continue;

                    if (IsPositionInsideFull(instance, placeable.transform.position))
                    {
                        SetObjectVisualState(placeable.gameObject, visible);
                        if (!visible) instance.HiddenOutsiders.Add(placeable.gameObject);
                    }
                }
            }
        }

        public static void HideInteriorCompletely(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.MasterInterior == null) return;

            long perf = PerfProbe.Begin();
            SetInteriorItemsVisible(instance, false);
            PerfProbe.End(PerfProbe.Section.ExitItems, perf);

            perf = PerfProbe.Begin();
            LeaveAudioZones(instance);
            PerfProbe.End(PerfProbe.Section.ExitAudio, perf);

            perf = PerfProbe.Begin();
            instance.MasterInterior.SetActive(false);
            PerfProbe.End(PerfProbe.Section.ExitDeactivate, perf);
        }

        // The interior's own audio occlusion zones get no exit once switched off: a player standing
        // in one when the clone closes would keep the wind muffled (the concentrator's conveyor).
        private static void LeaveAudioZones(SeamlessInteriorInstance instance)
        {
            var audioManager = GameAudioManager.Instance;
            if (audioManager == null || !instance.MasterInterior.activeSelf) return;
            foreach (var zone in instance.MasterInterior.GetComponentsInChildren<AudioStateZoneTrigger>(false))
            {
                if (zone == null || !zone.m_Occluded) continue;
                zone.m_Occluded = false;
                audioManager.ExitOcclusionTrigger(zone.m_OcclusionLevel);
            }
        }
    }
}
