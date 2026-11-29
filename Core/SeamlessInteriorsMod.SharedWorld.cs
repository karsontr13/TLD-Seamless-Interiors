using Il2Cpp;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // What a co-op mod needs from SI: one world per region, with every building's content in it.

        internal static string RealActiveSceneName()
        {
            return ReadReal(() => GameManager.m_ActiveScene);
        }

        internal static bool BeginRealView()
        {
            bool previous = s_BypassSceneView;
            s_BypassSceneView = true;
            return previous;
        }

        internal static void EndRealView(bool previous)
        {
            s_BypassSceneView = previous;
        }

        // The region the co-op mod shares now; comparing names costs nothing per frame, asking Unity for the scene does.
        private static string s_SharedRegionName;

        // ─── Object ids ───
        // Buildings copied from one interior hold the same guids, so a co-op mod is shown an id per building. SI's own stay.

        // Starts every per-building id, so an id given to a spawned copy is not derived a second time.
        private const string SHARED_GUID_MARKER = "5ea111d5";
        private const float SHARED_GUID_INDEX_INTERVAL_SECONDS = 2f;
        // The game's spawn chances are percentages.
        private const float CERTAIN_SPAWN_CHANCE = 100f;

        private sealed class SharedGuidEntry
        {
            internal string OwnGuid;
            internal string BuildingId;
            internal string SharedGuid;
        }

        private static readonly Dictionary<int, SharedGuidEntry> s_SharedGuidEntries = new Dictionary<int, SharedGuidEntry>();
        private static readonly Dictionary<string, GameObject> s_SharedGuidObjects = new Dictionary<string, GameObject>();
        private static float s_NextSharedGuidIndexTime;

        // Read before the saved content returns, so ids that content or the co-op mod bring later are never changed.
        private static void RememberAuthoredGuids(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;
            instance.AuthoredGuids.Clear();
            foreach (ObjectGuid objectGuid in instance.MasterInterior.GetComponentsInChildren<ObjectGuid>(true))
            {
                if (objectGuid == null) continue;
                string guid = ObjectGuid.MaybeGetGuidFromGameObject(objectGuid.gameObject);
                if (!string.IsNullOrEmpty(guid)) instance.AuthoredGuids.Add(guid);
            }
            if (s_DebugBounds)
                ModLogger.Info($"[SHARED-ID] {instance.Config.ResolvedInstanceId}: {instance.AuthoredGuids.Count} guids came with the interior.");
        }

        internal static string SharedGuidOf(GameObject gameObject)
        {
            string ownGuid = ObjectGuid.MaybeGetGuidFromGameObject(gameObject);
            if (string.IsNullOrEmpty(ownGuid) || ownGuid.StartsWith(SHARED_GUID_MARKER, System.StringComparison.Ordinal)) return ownGuid;

            string buildingId = BuildingOf(gameObject.transform);
            SeamlessInteriorInstance building;
            if (buildingId == null || !ActiveInteriors.TryGetValue(buildingId, out building) || !building.AuthoredGuids.Contains(ownGuid))
                return ownGuid;

            int instanceId = gameObject.GetInstanceID();
            SharedGuidEntry entry;
            if (!s_SharedGuidEntries.TryGetValue(instanceId, out entry) || entry.OwnGuid != ownGuid || entry.BuildingId != buildingId)
            {
                string derived = SHARED_GUID_MARKER + GuidFromKey(buildingId + "|" + ownGuid).Substring(SHARED_GUID_MARKER.Length);
                entry = new SharedGuidEntry { OwnGuid = ownGuid, BuildingId = buildingId, SharedGuid = derived };
                s_SharedGuidEntries[instanceId] = entry;
            }
            s_SharedGuidObjects[entry.SharedGuid] = gameObject;
            return entry.SharedGuid;
        }

        internal static GameObject FindBySharedGuid(string guid)
        {
            // An object another player's mod spawned carries the id as its own, so the game knows it.
            GameObject registered = Il2CppTLD.PDID.PdidTable.GetGameObject(guid);
            if (guid == null || !guid.StartsWith(SHARED_GUID_MARKER, System.StringComparison.Ordinal)) return registered;
            if (registered != null) return registered;

            GameObject found;
            if (s_SharedGuidObjects.TryGetValue(guid, out found) && found != null) return found;

            if (Time.unscaledTime < s_NextSharedGuidIndexTime) return null;
            s_NextSharedGuidIndexTime = Time.unscaledTime + SHARED_GUID_INDEX_INTERVAL_SECONDS;
            IndexRoomGuids();
            return s_SharedGuidObjects.TryGetValue(guid, out found) && found != null ? found : null;
        }

        // The game's own fire search compares the fire's real guid, so a per-building id is resolved first.
        internal static Fire FindFireBySharedGuid(string guid)
        {
            if (guid != null && guid.StartsWith(SHARED_GUID_MARKER, System.StringComparison.Ordinal))
            {
                GameObject found = FindBySharedGuid(guid);
                Fire fire = found != null ? found.GetComponent<Fire>() : null;
                if (fire != null) return fire;
            }
            return FireManager.FindFireByGuid(guid);
        }

        private static void IndexRoomGuids()
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null || instance.Config.ExteriorSceneName != s_SharedRegionName) continue;
                foreach (ObjectGuid objectGuid in instance.MasterInterior.GetComponentsInChildren<ObjectGuid>(true))
                    if (objectGuid != null) SharedGuidOf(objectGuid.gameObject);
            }
        }

        private static void ForgetSharedGuids()
        {
            s_SharedGuidEntries.Clear();
            s_SharedGuidObjects.Clear();
            s_NextSharedGuidIndexTime = 0f;
        }

        // True when every building of the loaded region is built and filled; otherwise names the first one that is not.
        internal static bool AreRegionRoomsReady(string region, out string waitingFor)
        {
            waitingFor = null;
            if (s_SharedRegionName != region) ForgetSharedGuids();
            s_SharedRegionName = region;
            bool regionHasBuildings = false;

            for (int index = 0; index < SupportedInteriors.Count; index++)
            {
                InteriorConfig config = SupportedInteriors[index];
                if (config == null || config.ExteriorSceneName != region) continue;
                regionHasBuildings = true;

                SeamlessInteriorInstance instance;
                if (ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out instance) && instance != null
                    && IsBuiltForPlay(instance) && instance.ContentHydrated) continue;

                waitingFor = config.ResolvedInstanceId;
                return false;
            }

            if (!regionHasBuildings || s_RegionBatchDone) return true;
            waitingFor = "the end of the region load";
            return false;
        }

        // Switched on, or switched off only because SI closed its room or hid it behind an open one.
        internal static bool IsPresentForOtherPlayers(GameObject gameObject)
        {
            if (gameObject.activeInHierarchy) return true;

            Transform transform = gameObject.transform;
            if (BuildingOf(transform) != null)
            {
                Transform room = transform.root;
                for (Transform node = transform; node != null && node != room; node = node.parent)
                    if (!node.gameObject.activeSelf) return false;
                return true;
            }

            for (Transform node = transform; node != null; node = node.parent)
                if (!node.gameObject.activeSelf && !s_ExternalHideSet.Contains(node.gameObject.GetInstanceID())) return false;
            return true;
        }

        // Furniture SI switched off because it left its room; a shared spawn chance never brings it back.
        private static readonly HashSet<int> s_FurnitureTakenFromRooms = new HashSet<int>();

        // Each game rolls a container's spawn chance by itself, at no fixed time. In a shared world every player works out
        // the same answer from the world's id and the container's id, whatever the player's own game rolled.
        internal static void SettleRoomContainerChances(string worldId, IDictionary sharedContainers, IDictionary sharedObjects,
            string furnitureKeyPrefix, out int standing, out int absent)
        {
            standing = 0;
            absent = 0;
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null || instance.Config.ExteriorSceneName != s_SharedRegionName) continue;
                foreach (Container container in instance.MasterInterior.GetComponentsInChildren<Container>(true))
                {
                    if (container == null || container.m_SpawnChance >= CERTAIN_SPAWN_CHANCE) continue;
                    string guid = SharedGuidOf(container.gameObject);
                    if (string.IsNullOrEmpty(guid)) continue;

                    container.m_RolledSpawnChance = true;
                    // What the shared record says about the furniture, or this player's own doing, stands as it is.
                    if (sharedObjects.Contains(furnitureKeyPrefix + guid)) continue;
                    if (s_FurnitureTakenFromRooms.Contains(container.gameObject.GetInstanceID())) continue;
                    if (container.m_Inspected || (container.m_Items != null && container.m_Items.Count > 0)) continue;

                    bool stands = sharedContainers.Contains(guid) || DoesSharedContainerSpawn(worldId, guid, container.m_SpawnChance);
                    if (container.gameObject.activeSelf != stands) container.gameObject.SetActive(stands);
                    if (stands) standing++;
                    else absent++;
                }
            }
        }

        private static bool DoesSharedContainerSpawn(string worldId, string guid, float spawnChance)
        {
            return (uint)StableHash(worldId + "/" + guid) % (uint)CERTAIN_SPAWN_CHANCE < spawnChance;
        }

        private static SeamlessInteriorInstance BuildingStandingAt(Vector3 position)
        {
            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.MasterInterior == null || instance.Config.ExteriorSceneName != s_SharedRegionName) continue;
                if (instance.Config.IsParked ? instance.IsPositionInParkedRoom(position, 0f) : instance.IsPositionInVolume(position)) return instance;
            }
            return null;
        }

        // An item another player put into a parked room joins the room at once, so it does not hang in the sky outside.
        internal static void RehomeSharedGear(GearItem gear)
        {
            if (gear == null || gear.m_InPlayerInventory || gear.m_InsideContainer) return;

            Transform transform = gear.transform;
            string currentBuilding = BuildingOf(transform);
            SeamlessInteriorInstance owner = BuildingStandingAt(transform.position);

            if (owner != null && owner.Config.IsParked && currentBuilding != owner.Config.ResolvedInstanceId)
            {
                transform.SetParent(owner.MasterInterior.transform, true);
                FreezeGearPhysics(gear);
            }
            else if (owner == null && currentBuilding != null && HasLeftParkedRoom(currentBuilding, transform.position))
            {
                transform.SetParent(null, true);
                var region = RealSceneByName(RealActiveSceneName());
                if (region.isLoaded) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(transform.gameObject, region);
            }
        }

        // Only a parked room is left for certain; at ground level an item by a wall can read as outside.
        private static bool HasLeftParkedRoom(string buildingId, Vector3 position)
        {
            SeamlessInteriorInstance instance;
            return ActiveInteriors.TryGetValue(buildingId, out instance) && instance != null && instance.Config.IsParked
                && !instance.IsPositionInParkedRoom(position, 0f);
        }

        // ─── Partner figures ───

        private const float PARTNER_RENDERER_REFRESH_SECONDS = 0.5f;

        private sealed class PartnerFigure
        {
            internal int RootInstanceId;
            internal readonly List<Renderer> Renderers = new List<Renderer>();
            internal readonly List<int> SavedLayers = new List<int>();
            internal bool Altered;
            internal int Layer = -1;
            internal bool Hidden;
            internal float NextRefresh;
        }

        private static readonly Dictionary<int, PartnerFigure> s_PartnerFigures = new Dictionary<int, PartnerFigure>();

        // A partner in a room the player is not in is drawn on the layer the window cameras draw, or not at all.
        internal static void PlacePartnerFigureInView(int playerId, GameObject root)
        {
            PartnerFigure figure;
            if (!s_PartnerFigures.TryGetValue(playerId, out figure))
            {
                figure = new PartnerFigure();
                s_PartnerFigures.Add(playerId, figure);
            }
            if (figure.RootInstanceId != root.GetInstanceID())
            {
                ForgetPartnerRenderers(figure);
                figure.RootInstanceId = root.GetInstanceID();
            }

            int layer = -1;
            bool hidden = false;
            SeamlessInteriorInstance building = BuildingStandingAt(root.transform.position);
            if (building != null && PlayerInteriorId != building.Config.ResolvedInstanceId)
            {
                layer = OutsideInHeldRoomLayer(building.Config.ResolvedInstanceId);
                hidden = layer < 0 && building.Config.IsParked;
            }

            bool wanted = layer >= 0 || hidden;
            if (!wanted)
            {
                if (figure.Altered) RestorePartnerFigure(figure);
                return;
            }
            // Held items and clothing arrive later, so the renderer list is taken again now and then.
            if (figure.Altered && figure.Layer == layer && figure.Hidden == hidden && Time.unscaledTime < figure.NextRefresh) return;

            RestorePartnerFigure(figure);
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                figure.Renderers.Add(renderer);
                figure.SavedLayers.Add(renderer.gameObject.layer);
                if (layer >= 0) renderer.gameObject.layer = layer;
                if (hidden) renderer.forceRenderingOff = true;
            }
            figure.Altered = true;
            figure.Layer = layer;
            figure.Hidden = hidden;
            figure.NextRefresh = Time.unscaledTime + PARTNER_RENDERER_REFRESH_SECONDS;
        }

        private static void RestorePartnerFigure(PartnerFigure figure)
        {
            for (int index = 0; index < figure.Renderers.Count; index++)
            {
                Renderer renderer = figure.Renderers[index];
                if (renderer == null) continue;
                renderer.gameObject.layer = figure.SavedLayers[index];
                renderer.forceRenderingOff = false;
            }
            ForgetPartnerRenderers(figure);
        }

        private static void ForgetPartnerRenderers(PartnerFigure figure)
        {
            figure.Renderers.Clear();
            figure.SavedLayers.Clear();
            figure.Altered = false;
        }
    }
}
