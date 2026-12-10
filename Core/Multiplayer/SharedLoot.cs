#if SI_MULTIPLAYER
using Il2Cpp;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SeamlessInteriors
{
    // One of a room's random sets that holds containers, noted while the room still has its component.
    internal sealed class RoomRandomSet
    {
        internal string Key;
        internal List<GameObject> Candidates;
        internal List<int> Weights;
        internal int EnableCount;
    }

    internal static class SharedLoot
    {
        // Each game picks a room's random sets and rolls its containers' spawn chances by itself. In a shared world every
        // player works both out from the world's id, so all see the same boxes whatever their own game chose.

        // The game's spawn chances are percentages.
        private const float CERTAIN_SPAWN_CHANCE = 100f;

        // Furniture SI switched off because it left its room; nothing worked out here brings it back.
        internal static readonly HashSet<int> s_FurnitureTakenFromRooms = new HashSet<int>();

        internal static void RememberRoomLoot(SeamlessInteriorInstance instance)
        {
            instance.RandomSets.Clear();
            instance.AuthoredOffContainers.Clear();
            if (instance.MasterInterior == null) return;

            // The game can roll a container while its scene is still loading; one it switched off did not ship that way.
            foreach (Container container in instance.MasterInterior.GetComponentsInChildren<Container>(true))
                if (container != null && !container.gameObject.activeSelf && !container.m_RolledSpawnChance)
                    instance.AuthoredOffContainers.Add(container.gameObject.GetInstanceID());

            int setNumber = 0;
            foreach (RandomSpawnObject spawner in instance.MasterInterior.GetComponentsInChildren<RandomSpawnObject>(true))
            {
                setNumber++;
                if (spawner == null) continue;
                List<GameObject> candidates;
                List<int> weights;
                if (!SeamlessInteriorsMod.ReadSpawnerCandidates(spawner, out candidates, out weights) || !HoldsContainer(candidates)) continue;

                string guid = ObjectGuid.MaybeGetGuidFromGameObject(spawner.gameObject);
                instance.RandomSets.Add(new RoomRandomSet
                {
                    Key = string.IsNullOrEmpty(guid) ? setNumber.ToString(CultureInfo.InvariantCulture) : guid,
                    Candidates = candidates,
                    Weights = weights,
                    EnableCount = SeamlessInteriorsMod.ReadEnableCount(spawner, candidates.Count)
                });
            }
        }

        private static bool HoldsContainer(List<GameObject> candidates)
        {
            foreach (GameObject candidate in candidates)
                if (candidate.GetComponentInChildren<Container>(true) != null) return true;
            return false;
        }

        // Run before the co-op mod first reads the region, so what stands then is what every player has.
        internal static void SettleRoomLoot(string worldId, out int pickedSets, out int keptSets)
        {
            pickedSets = 0;
            keptSets = 0;
            var pickedCandidates = new HashSet<int>();
            var keptCandidates = new HashSet<int>();
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (!IsInSharedRegion(instance)) continue;
                pickedCandidates.Clear();
                keptCandidates.Clear();

                foreach (RoomRandomSet randomSet in instance.RandomSets)
                {
                    bool keep = HasSearchedContainer(randomSet.Candidates);
                    foreach (GameObject candidate in randomSet.Candidates)
                        if (candidate != null) (keep ? keptCandidates : pickedCandidates).Add(candidate.GetInstanceID());
                    if (keep) { keptSets++; continue; }

                    PickSharedCandidates(worldId + "/" + instance.Config.ResolvedInstanceId + "/" + randomSet.Key, randomSet);
                    pickedSets++;
                }
                // Gear a new pick switched on must not fall while the room's colliders are off.
                if (instance.RandomSets.Count > 0) SeamlessInteriorsMod.FreezeGearPhysicsIn(instance.MasterInterior);

                foreach (Container container in instance.MasterInterior.GetComponentsInChildren<Container>(true))
                    SettleSharedSpawnChance(worldId, instance, container, pickedCandidates, keptCandidates);
            }
        }

        // A set the player has searched stays as the save has it.
        private static bool HasSearchedContainer(List<GameObject> candidates)
        {
            foreach (GameObject candidate in candidates)
            {
                if (candidate == null) continue;
                foreach (Container container in candidate.GetComponentsInChildren<Container>(true))
                    if (container != null && IsSearchedOrFilled(container)) return true;
            }
            return false;
        }

        private static bool IsSearchedOrFilled(Container container)
        {
            return container.m_Inspected || (container.m_Items != null && container.m_Items.Count > 0);
        }

        private static void PickSharedCandidates(string seedText, RoomRandomSet randomSet)
        {
            var candidates = new List<GameObject>();
            var weights = new List<int>();
            for (int index = 0; index < randomSet.Candidates.Count; index++)
            {
                if (randomSet.Candidates[index] == null) continue;
                candidates.Add(randomSet.Candidates[index]);
                weights.Add(randomSet.Weights[index]);
            }

            var randomStateBefore = UnityEngine.Random.state;
            UnityEngine.Random.InitState(SeamlessInteriorsMod.StableHash(seedText));
            try { SeamlessInteriorsMod.EnableWeightedPick(candidates, weights, randomSet.EnableCount); }
            finally { UnityEngine.Random.state = randomStateBefore; }

            foreach (GameObject candidate in randomSet.Candidates)
                if (candidate != null && s_FurnitureTakenFromRooms.Contains(candidate.GetInstanceID())) candidate.SetActive(false);
        }

        private static void SettleSharedSpawnChance(string worldId, SeamlessInteriorInstance instance, Container container,
            HashSet<int> pickedCandidates, HashSet<int> keptCandidates)
        {
            if (container == null || container.m_SpawnChance >= CERTAIN_SPAWN_CHANCE) return;
            container.m_RolledSpawnChance = true;
            if (IsSearchedOrFilled(container) || IsUnderAny(container.transform, keptCandidates)) return;
            string guid = SharedWorld.SharedGuidOf(container.gameObject);
            if (string.IsNullOrEmpty(guid)) return;

            int objectId = container.gameObject.GetInstanceID();
            if (!DoesSharedContainerSpawn(worldId, guid, container.m_SpawnChance))
            {
                if (container.gameObject.activeSelf) container.gameObject.SetActive(false);
                return;
            }
            // A candidate stands only if its set picked it, and one the interior ships switched off stays off.
            if (pickedCandidates.Contains(objectId) || instance.AuthoredOffContainers.Contains(objectId)
                || s_FurnitureTakenFromRooms.Contains(objectId)) return;
            if (!container.gameObject.activeSelf) container.gameObject.SetActive(true);
        }

        private static bool DoesSharedContainerSpawn(string worldId, string guid, float spawnChance)
        {
            return (uint)SeamlessInteriorsMod.StableHash(worldId + "/" + guid) % (uint)CERTAIN_SPAWN_CHANCE < spawnChance;
        }

        private static bool IsUnderAny(Transform transform, HashSet<int> objectIds)
        {
            for (Transform node = transform; node != null; node = node.parent)
                if (objectIds.Contains(node.gameObject.GetInstanceID())) return true;
            return false;
        }

        private static bool IsInSharedRegion(SeamlessInteriorInstance instance)
        {
            return instance != null && instance.MasterInterior != null && instance.Config.ExteriorSceneName == SharedWorld.s_SharedRegionName;
        }

        // A container whose contents the shared record holds was opened by a player, so it stands.
        internal static void ShowRecordedContainers(IDictionary sharedContainers, IDictionary sharedObjects, string furnitureKeyPrefix)
        {
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (!IsInSharedRegion(instance)) continue;
                foreach (Container container in instance.MasterInterior.GetComponentsInChildren<Container>(true))
                {
                    if (container == null || container.gameObject.activeSelf) continue;
                    string guid = SharedWorld.SharedGuidOf(container.gameObject);
                    if (string.IsNullOrEmpty(guid) || !sharedContainers.Contains(guid)) continue;
                    // What the record says about the furniture itself has already been applied.
                    if (sharedObjects.Contains(furnitureKeyPrefix + guid)) continue;
                    if (!s_FurnitureTakenFromRooms.Contains(container.gameObject.GetInstanceID())) container.gameObject.SetActive(true);
                }
            }
        }

        // The same line in two players' logs means their rooms hold the same boxes.
        internal static string DescribeRoomContainers()
        {
            var standing = new List<string>();
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (!IsInSharedRegion(instance)) continue;
                Transform room = instance.MasterInterior.transform;
                foreach (Container container in instance.MasterInterior.GetComponentsInChildren<Container>(true))
                    if (container != null && IsSwitchedOnWithin(container.transform, room)) standing.Add(SharedWorld.SharedGuidOf(container.gameObject) ?? "");
            }
            standing.Sort(System.StringComparer.Ordinal);
            return $"{standing.Count} room containers stand, fingerprint {SeamlessInteriorsMod.StableHash(string.Join("|", standing)):X8}";
        }

        private static bool IsSwitchedOnWithin(Transform transform, Transform room)
        {
            for (Transform node = transform; node != null && node != room; node = node.parent)
                if (!node.gameObject.activeSelf) return false;
            return true;
        }
    }
}
#endif
