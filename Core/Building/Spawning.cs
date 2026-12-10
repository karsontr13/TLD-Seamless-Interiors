using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class Spawning
    {
        // A brand new game must not inherit the loot lock or the save files of the
        // previous run, so everything belonging to this instance is wiped.
        internal static void CheckNewGameLootLock(SeamlessInteriorInstance instance)
        {
            // A save SI already stamped is not new: during a loading-screen return the clock can still read 0
            // before the game restores it, and this wiped every building. Stale data is quarantined instead.
            if (SaveIdentity.HasOwnSaveIdentityFile()) return;
            try { if (SaveGameSystem.IsRestoreInProgress() || SaveGameSystem.IsSceneRestoreInProgress()) return; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LOOT-ROLL] Reading whether a restore is in progress failed", exception); }

            // Less than ~3 minutes of played time means this is a fresh game.
            var timeOfDay = GameManager.GetTimeOfDayComponent();
            if (timeOfDay != null && timeOfDay.GetHoursPlayedNotPaused() < 0.05f)
            {
                SetLootGenerated(instance.Config, false);

                // Clear the "player is inside" record left by a previous save, or the player spawns inside a room.
                SaveData.ClearSavedPlayerInsideState();

                string jsonPath = SaveData.GetPlaceableEntryName(instance);
                if (jsonPath != null && SaveStore.Exists(jsonPath))
                {
                    SaveStore.Delete(jsonPath);
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[NEW GAME] Old Placeable JSON deleted: {jsonPath}");
                }

                string gearJsonPath = SaveData.GetInactiveSceneGearEntryName(instance);
                if (gearJsonPath != null && SaveStore.Exists(gearJsonPath))
                {
                    SaveStore.Delete(gearJsonPath);
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[NEW GAME] Old Gear JSON deleted: {gearJsonPath}");
                }

                string containerJsonPath = SaveData.GetContainerEntryName(instance);
                if (containerJsonPath != null && SaveStore.Exists(containerJsonPath))
                {
                    SaveStore.Delete(containerJsonPath);
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[NEW GAME] Old Container JSON deleted: {containerJsonPath}");
                }

                string statePath = InteractiveState.GetInteractiveStateEntryName(instance);
                if (statePath != null && SaveStore.Exists(statePath))
                {
                    SaveStore.Delete(statePath);
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[NEW GAME] Old interaction state JSON deleted: {statePath}");
                }

                string junkPath = Junk.GetJunkStateEntryName(instance);
                if (junkPath != null && SaveStore.Exists(junkPath))
                {
                    SaveStore.Delete(junkPath);
                    if (ModLogger.IsVerbose)
                        ModLogger.Info($"[NEW GAME] Old junk state JSON deleted: {junkPath}");
                }
                instance.JunkCleared = false;

                // The pre-mod import marker and its backup belong to the previous save that reused this slot name, so they are cleared.
                LegacyImport.ClearLegacyImportFiles(instance);

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[NEW GAME DETECTED] {instance.Config.InteriorSceneBaseName} loot lock reset! Items will spawn.");
            }
        }

        // Whether this building's loot was rolled in this save.
        internal static string GetLootGeneratedEntryName(InteriorConfig config)
        {
            return config.ResolvedInstanceId + "_loot_generated";
        }

        internal static bool IsLootGenerated(InteriorConfig config)
        {
            return SaveStore.Read(GetLootGeneratedEntryName(config)) == "1";
        }

        internal static void SetLootGenerated(InteriorConfig config, bool generated)
        {
            SaveStore.Write(GetLootGeneratedEntryName(config), generated ? "1" : "0");
        }

        // Placeables in a fresh clone must not be registered with the game yet; their
        // GUIDs are collected so the mod can recognise them later.
        internal static void HandleInitialPlaceables(SeamlessInteriorInstance instance)
        {
            InvalidateInteriorPlaceables(instance.MasterInterior);
            SeamlessInteriorsMod.StabilizeRuntimeGuids(instance);
            CollectInteriorPlaceableGuids(instance.MasterInterior);
            SaveData.RememberRoomPlaceableGuids(instance, InteriorScan.Placeables(instance.MasterInterior));
            SaveData.RememberOwnPlaceableObjects(instance);
        }

        // Is there a record on disk of what is lying around inside this building? The gear JSON is that record, an empty file counts, and so does a pending pre-mod import.
        public static bool HasPersistedLootRecord(SeamlessInteriorInstance instance)
        {
            if (instance == null) return false;

            string gearJsonPath = SaveData.GetInactiveSceneGearEntryName(instance);
            if (gearJsonPath != null && SaveStore.Exists(gearJsonPath)) return true;

            return LegacyImport.IsLegacyImportPending(instance);
        }

        // Decides whether this building's loot still has to be generated, then removes duplicated items and guids; s_LoadTrace is Run()'s trace for the step breakdown.
        internal static PerfProbe.Trace s_LoadTrace;

        internal static void ProcessSpawnsAndDeduplication(SeamlessInteriorInstance instance)
        {
            // The flag alone is not enough: the saved contents have to exist too, since lazy hydration writes no content file for a building never filled.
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

                    if (guidComponent == null || string.IsNullOrEmpty(SeamlessInteriorsMod.ModGuid(guidComponent)))
                    {
                        UnityEngine.Object.Destroy(gear.gameObject);
                        deletedRogueCount++;
                    }
                }
                if (ModLogger.IsVerbose) ModLogger.Info($"[Rogue-Cleanup] {instance.Config.ResolvedInstanceId}: Force cleared {deletedRogueCount} rogue objects.");
            }
            else
            {
                // Keyed by InstanceId so the same scene produces different GUIDs in
                // different buildings.
                GenerateDeterministicPDIDs(instance.MasterInterior, instance.Config.ResolvedInstanceId);
                s_LoadTrace?.End("pdid");
                s_LoadTrace?.Begin();

                if (SeamlessInteriorsMod.IsInitialLootRollEnabled)
                {
                    // The flag is not written here; PerformInitialLootRoll writes it after the roll, since writing it early destroyed the filter before it ran.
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
                string key = SeamlessInteriorsMod.ModGuid(objectGuid);
                if (!string.IsNullOrEmpty(key)) insideKeys.Add(key);
            }
            if (insideKeys.Count == 0) return;

            long countStart = PerfProbe.Begin();
            Dictionary<string, int> counts = SeamlessInteriorsMod.CountModGuidHolders(insideKeys);
            PerfProbe.Step("duplicate-id-count", countStart);

            // Count > 1 means the key exists outside the clone too: drop the clone's copy.
            foreach (var objectGuid in insideGuidComponents)
            {
                if (objectGuid == null || objectGuid.gameObject == null) continue;

                string key = SeamlessInteriorsMod.ModGuid(objectGuid);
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

            // The same building must roll the same loot every time: the roll is seeded from the playthrough identity plus the building id, and the global random state is restored afterwards.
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

        // The per-item spawn chance is rolled before anyone can see it: GearItem.RollSpawnChance is called while the clone is closed (seeded from the item's position) and a miss is SetActive(false); ManualStart itself is not taken over.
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
                if (!SaveData.IsHierarchyActiveUpTo(gear.transform, rootTransform)) continue;
                if (SaveData.IsInsideContainer(gear.transform, rootTransform)) continue;

                try
                {
                    gear.RollSpawnChance();
                }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[LOOT-ROLL] {instance.Config.ResolvedInstanceId}: the spawn chance for '{gear.gameObject.name}' could not be rolled", exception);
                    continue;
                }

                rolled++;
                if (!gear.gameObject.activeSelf) removed++;
            }
        }

        // Which playthrough and which building: the save identity tag is preferred over the save name, because slot names are reused.
        private static int GetLootRollSeed(SeamlessInteriorInstance instance)
        {
            string playthrough = !string.IsNullOrEmpty(SaveIdentity.s_CurrentSaveTag)
                ? SaveIdentity.s_CurrentSaveTag
                : (SaveGameSystem.m_CurrentSaveName ?? "");

            return StableHash(playthrough + "/" + instance.Config.ResolvedInstanceId);
        }

        // FNV-1a. NOT string.GetHashCode: .NET randomises that per process, which is the
        // one property a seed meant to survive a restart must not have.
        internal static int StableHash(string text)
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
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LOOT-ROLL] GetCurrentModeName failed", exception); return "unknown"; }
        }

        private static int CountActiveGear(GameObject interiorRoot)
        {
            if (interiorRoot == null) return 0;

            Transform rootTransform = interiorRoot.transform;
            int count = 0;
            foreach (var gear in InteriorScan.Gear(interiorRoot))
            {
                if (gear == null || gear.gameObject == null) continue;
                if (SaveData.IsHierarchyActiveUpTo(gear.transform, rootTransform)) count++;
            }
            return count;
        }

        private static bool RollSingleSpawner(Il2Cpp.RandomSpawnObject randomSpawnObject,
                                              ref int candidateTotal, ref int quotaTotal, ref int preInactiveTotal)
        {
            try
            {
                List<GameObject> candidates;
                List<int> weights;
                if (!ReadSpawnerCandidates(randomSpawnObject, out candidates, out weights)) return false;
                candidateTotal += candidates.Count;
                foreach (var candidate in candidates)
                    if (!candidate.activeSelf) preInactiveTotal++;

                int enableCount = ReadEnableCount(randomSpawnObject, candidates.Count);
                quotaTotal += enableCount;

                EnableWeightedPick(candidates, weights, enableCount);
                return true;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[LOOT-ROLL] Filtering failed", exception);
                return false;
            }
        }

        // False when the set has no candidates.
        internal static bool ReadSpawnerCandidates(Il2Cpp.RandomSpawnObject randomSpawnObject,
                                                  out List<GameObject> candidates, out List<int> weights)
        {
            candidates = new List<GameObject>();
            weights = new List<int>();
            var list = randomSpawnObject.m_ObjectList;
            if (list == null || list.Length == 0) return false;

            // m_Weights is optional; missing entries default to weight 1.
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int> rawWeights = null;
            try { rawWeights = randomSpawnObject.m_Weights; } catch (System.Exception exception) { ModLogger.ErrorOnce("[LOOT-ROLL] randomSpawnObject.m_Weights failed", exception); }

            for (int index = 0; index < list.Length; index++)
            {
                var gameObject = list[index];
                if (gameObject == null) continue;
                candidates.Add(gameObject);

                int weight = 1;
                if (rawWeights != null && index < rawWeights.Length && rawWeights[index] > 0)
                    weight = rawWeights[index];
                weights.Add(weight);
            }

            return candidates.Count > 0;
        }

        internal static int ReadEnableCount(Il2Cpp.RandomSpawnObject randomSpawnObject, int candidateCount)
        {
            int enableCount = 1;
            try { enableCount = randomSpawnObject.GetNumObjectsToEnableCurrentXPMode(); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[LOOT-ROLL] Reading how many objects to enable failed", exception); }

            return Mathf.Clamp(enableCount, 0, candidateCount);
        }

        // Switches every candidate off, then draws by weight without repetition. Both lists are used up.
        internal static void EnableWeightedPick(List<GameObject> candidates, List<int> weights, int enableCount)
        {
            foreach (var candidate in candidates) candidate.SetActive(false);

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
        }

        // Scene-wide cleanups run once per scene, and are forced once more at the end of loading to catch boxes produced by the game's own save restore.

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
            if (ModLogger.IsVerbose && count > 0) ModLogger.Info($"[L&F-CLEANUP] Destroyed {count} InaccessibleGear boxes.");
        }

        // Gives every item in a clone a stable, unique id derived from the building and
        // the item's local position, so the save system can tell copies apart.
        internal static void GenerateDeterministicPDIDs(GameObject interiorRoot, string baseName)
        {
            if (interiorRoot == null) return;
            var allGear = InteriorScan.Gear(interiorRoot);

            foreach (var gear in allGear)
            {
                if (gear == null) continue;
                var guidComponent = gear.GetComponent<Il2Cpp.ObjectGuid>();
                if (guidComponent == null) guidComponent = gear.gameObject.AddComponent<Il2Cpp.ObjectGuid>();

                if (string.IsNullOrEmpty(SeamlessInteriorsMod.ModGuid(guidComponent)))
                {
                    Vector3 localPosition = interiorRoot.transform.InverseTransformPoint(gear.transform.position);
                    string cleanName = gear.gameObject.name.Replace("(Clone)", "").Trim();
                    // Built from the building's InstanceId, so the same scene used by
                    // different buildings never clashes.
                    SeamlessInteriorsMod.SetModGuid(guidComponent, $"{baseName}_{cleanName}_{localPosition.x:F2}_{localPosition.y:F2}_{localPosition.z:F2}");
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
            if (!SeamlessInteriorsMod.IsFastInteriorToggleEnabled) return SceneScan.GearAll();

            var gear = new List<Il2Cpp.GearItem>();
            var placeables = new List<Il2CppTLD.Placement.Placeable>();
            if (CollectLooseInBox(box.center, box.extents, rootTransform, gear, placeables, new HashSet<System.IntPtr>()) < 0)
                return SceneScan.GearAll();
            return gear;
        }

        internal static string CleanGearName(string raw)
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
        internal static long PackCell(int cellX, int cellY, int cellZ)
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

        internal static void CleanupOrphanPlaceables(bool force = false)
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
                if (SeamlessInteriorsMod.IsPlayerOrInventory(placeable.transform)) continue;

                // Never delete anything under the game's own placement root: SeamlessInteriorsMod.IsPlayerOrInventory only looks at the object's own name.
                if (SeamlessInteriorsMod.IsUnderPlacementRoot(placeable.transform))
                {
                    ModLogger.Info($"[ORPHAN-CLEANUP] '{placeable.gameObject.name}' preserved - it is under the game's own placement root.");
                    continue;
                }

                ModLogger.Warning($"[ORPHAN-CLEANUP] '{placeable.gameObject.name}' destroyed (scene='{sceneName}', parent='{(placeable.transform.parent != null ? placeable.transform.parent.name : "ROOT")}').");

                UnityEngine.Object.Destroy(placeable.gameObject);
            }
        }

        internal static bool IsUnderAnyMasterInterior(Transform transform)
        {
            if (transform == null) return false;
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (instance.MasterInterior == null) continue;
                if (transform.IsChildOf(instance.MasterInterior.transform)) return true;
            }
            return false;
        }

        // Only switch back on what this mod switched off: colliders the mod disabled are written down in s_CollidersWeDisabled (kept for the whole session, with the collider itself) and only those are ever put back; renderers are left as they were.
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

        // Sets the visibility and collision of an object and all its children; Renderer, not MeshRenderer, so skinned, particle and line renderers are covered.
        internal static void SetObjectVisualState(GameObject gameObject, bool visible)
        {
            if (gameObject == null) return;

            // Its collider goes off below: an item with live physics would fall through the floor.
            if (!visible) GearLeak.FreezeGearPhysics(gameObject.GetComponent<Il2Cpp.GearItem>());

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

            // The coarse world bounds are computed once and applied to every candidate, rejecting nearly all items with one float comparison.
            Bounds filter;
            bool hasFilter = SeamlessInteriorsMod.TryGetWorldFilterBounds(instance, out filter);

            // Two phases because the deciding test needs the clone open: cheap filters first, then a roof-overhead check on the survivors, so the clone is toggled at most once per sweep.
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
            foreach (var root in PlaceContext.ModOwnedRoots())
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
                    // where the room is now. See ParkedRoomYaw.TryCarryStrayToParkedRoom.
                    Vector3 at = transform.position;
                    bool carried = hasFilter && !filter.Contains(at) && ParkedRoomYaw.TryCarryStrayToParkedRoom(instance, transform, filter, ref at);
                    bool standsInParkedRoom = !carried && instance.IsPositionInParkedRoom(at, 0f);
                    if (!standsInParkedRoom && !instance.IsPositionInsideRaycastOnly(at, SeamlessInteriorInstance.ITEM_RAY_ORIGIN_LIFT)) continue;
                    if (carried && !ParkedRoomYaw.CarryStrayIntoParkedRoom(instance, transform, at)) continue;   // a leaked copy: the purge's

                    // The first few adoptions are logged at normal level, since adoption is what moves an object out of the world and into the building.
                    if (adopted < 10)
                        ModLogger.Info($"[ADOPT] {instance.Config.ResolvedInstanceId}: '{transform.gameObject.name}' was attached to the clone scene.");

                    transform.SetParent(interiorTransform, true);
                    GearLeak.FreezeGearPhysics(transform.GetComponent<Il2Cpp.GearItem>());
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

        internal static void MarkAdoptedPlaceableAsSpawned(SeamlessInteriorInstance instance, Transform transform)
        {
            var placeable = transform.GetComponent<Il2CppTLD.Placement.Placeable>();
            if (placeable == null || string.IsNullOrEmpty(placeable.m_Guid)) return;
            SaveData.BindForeignPlaceable(instance, placeable);
            if (!instance.SpawnedPlaceableGuids.Add(placeable.m_Guid)) return;
            if (placeable.gameObject.activeSelf) instance.SpawnedShouldBeActive.Add(placeable.m_Guid);
            ModLogger.Info($"[ADOPT] {instance.Config.ResolvedInstanceId}: '{placeable.gameObject.name}' will be saved as the player's own object.");
        }

        private const float OPEN_ROOM_KEEP_MARGIN = 0.5f;

        internal static bool BelongsToAnotherInstance(SeamlessInteriorInstance instance, Transform transform)
        {
            if (transform == null) return false;

            foreach (var other in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (other == instance || other.MasterInterior == null) continue;
                if (transform.IsChildOf(other.MasterInterior.transform)) return true;
                // The whole open room, walls included: shrunk, the basement's hide pass took the house's moved furniture by the walls.
                if (other.MasterInterior.activeSelf && other.IsPositionInVolume(transform.position, OPEN_ROOM_KEEP_MARGIN)) return true;
            }
            return false;
        }

        // Decides whether a transform is a stray object that can be adopted into the clone; the cheapest and most discriminating tests come first.
        private static bool IsAdoptableStray(SeamlessInteriorInstance instance, bool hasFilter, Bounds filter, Transform transform)
        {
            if (transform == null) return false;

            Vector3 position = transform.position;

            // 1) Coarse bounds: a single float comparison, also applied where a parked room used to stand (see ParkedRoomYaw.TryCarryStrayToParkedRoom).
            if (hasFilter && !filter.Contains(position) && !ParkedRoomYaw.TryCarryStrayToParkedRoom(instance, transform, filter, ref position)) return false;

            // 2) Geometric volume test, without raycasts, shrunk slightly so doorway items are not swept in; a parked room's whole box counts.
            if (!instance.IsPositionInParkedRoom(position, 0f) && !instance.IsPositionInVolume(position, -0.7f)) return false;

            // 3) Already under this clone?
            if (transform.IsChildOf(instance.MasterInterior.transform)) return false;

            // 4) Fixed to a building's outside walls: it stays with the shell.
            if (IsOnExteriorShell(transform)) return false;

            // 5) NEVER touch objects on the player, in their hands or in their inventory.
            if (SeamlessInteriorsMod.IsPlayerOrInventory(transform)) return false;

            // 6) If it is part of another clone scene, or inside the volume of another open clone, leave it to that instance.
            return !BelongsToAnotherInstance(instance, transform);
        }

        // Part of an exterior shell (the hangar's door signs): outdoor scenery, never building content.
        internal static bool IsOnExteriorShell(Transform transform)
        {
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                GameObject shell = instance.ExteriorShell;
                if (shell != null && transform.IsChildOf(shell.transform)) return true;
            }
            return false;
        }

        public static void SetInteriorItemsVisible(SeamlessInteriorInstance instance, bool visible)
        {
            if (instance == null || instance.MasterInterior == null) return;

            // Hot path on door transitions: the whole block runs inside one scan scope shared by the adoption and the non-child safety net; the destroying step invalidates the snapshot itself.
            if (visible) SaveData.SettlePendingGear(instance);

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
            if (visible) BoxSectors.SyncBoxSectors(instance);
        }

        // Quick search on the way out: a physics query over the building's box finds the loose objects for the cost of what stands there, but sees only objects with a live collider; the stray sweep still searches the scene.
        private const int QUICK_EXIT_BUFFER = 16384;
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider> s_QuickExitHits;

        internal static bool QuickExitSearch(SeamlessInteriorInstance instance)
        {
            // Also used while the region loads: every closed building is hidden this way, and a
            // whole-scene search each cost 95-300 ms, measured (15 buildings on Mystery Lake).
            if (!SeamlessInteriorsMod.IsFastInteriorToggleEnabled) return false;

            // The widest margin any of the three passes uses (the purge's).
            Bounds box;
            if (!SeamlessInteriorsMod.TryGetWorldFilterBounds(instance, out box, 1.6f)) return false;

            long perf = PerfProbe.Begin();
            Transform masterTransform = instance.MasterInterior.transform;
            var gear = new List<Il2Cpp.GearItem>();
            var placeables = new List<Il2CppTLD.Placement.Placeable>();
            var seen = new HashSet<System.IntPtr>();

            int count = CollectLooseInBox(box.center, box.extents, masterTransform, gear, placeables, seen);
            if (count < 0) return false;

            // A parked room also has its old spot at the building, where a pre-mod save's items and the game's leaked copies lie, so it is queried too.
            if (instance.Config.IsParked)
            {
                // ParkedRoomYaw.ParkedInteriorPoint maps the old spot to the room; walk it back a few steps.
                Vector3 old = box.center - instance.Config.ParkOffset;
                for (int index = 0; index < 4; index++) old -= ParkedRoomYaw.ParkedInteriorPoint(instance, old) - box.center;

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
            // When hiding: adopt the stray objects first, so everything is under MasterInterior and SetActive(false) switches it all off at once.
            if (!visible)
            {
                long perfAdopt = PerfProbe.Begin();
                AdoptStrayInteriorObjects(instance);
                PerfProbe.End(PerfProbe.Section.ExitAdopt, perfAdopt);

                // ...then throw away the copies of this building's own loot that the game's save put back into the region (see GearLeak.cs), since adoption cannot be relied on for those.
                long perfPurge = PerfProbe.Begin();
                GearLeak.PurgeLeakedCloneGearDuplicates(instance);
                PerfProbe.End(PerfProbe.Section.ExitPurge, perfPurge);
            }

            Transform masterTransform = instance.MasterInterior.transform;

            // The building's contents are hidden by deactivating the building: per-object renderer and collider switching is skipped (FastInteriorToggle), while adoption, purge, the non-child safety net and the collider debt payback still run.
            if (!SeamlessInteriorsMod.IsFastInteriorToggleEnabled)
            {
                // No activeInHierarchy filter when re-enabling: colliders were disabled while hiding and would otherwise stay disabled; enabling the parts of a disabled GameObject is harmless.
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

            // Objects in the building that the clone does not own (items dropped just inside a doorway, unclaimed furniture) are switched off and on by hand; the hide pass writes them down so the show pass needs no search.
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

            // The bounds pre-filter comes first, so most items skip the child, inventory and other-instance tests.
            Bounds filterBounds;
            if (SeamlessInteriorsMod.TryGetWorldFilterBounds(instance, out filterBounds, 1.2f))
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
                    if (SeamlessInteriorsMod.IsPlayerOrInventory(gear.transform)) continue;
                    if (BelongsToAnotherInstance(instance, gear.transform)) continue;

                    if (SaveData.IsPositionInsideFull(instance, gear.transform.position))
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
                    if (SeamlessInteriorsMod.IsPlayerOrInventory(placeable.transform)) continue;
                    if (BelongsToAnotherInstance(instance, placeable.transform)) continue;

                    if (SaveData.IsPositionInsideFull(instance, placeable.transform.position))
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
