#if SI_MULTIPLAYER
using Il2Cpp;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class SharedWorld
    {
        // What a co-op mod needs from SI: one world per region, with every building's content in it.

        internal static string RealActiveSceneName()
        {
            return SeamlessInteriorsMod.ReadReal(() => GameManager.m_ActiveScene);
        }

        internal static bool BeginRealView()
        {
            bool previous = SeamlessInteriorsMod.s_BypassSceneView;
            SeamlessInteriorsMod.s_BypassSceneView = true;
            return previous;
        }

        internal static void EndRealView(bool previous)
        {
            SeamlessInteriorsMod.s_BypassSceneView = previous;
        }

        // The region the co-op mod shares now; comparing names costs nothing per frame, asking Unity for the scene does.
        internal static string s_SharedRegionName;

        // ─── Object ids ───
        // Buildings copied from one interior hold the same guids, so a co-op mod is shown an id per building. SI's own stay.

        // Starts every per-building id, so an id given to a spawned copy is not derived a second time.
        private const string SHARED_GUID_MARKER = "5ea111d5";
        private const float SHARED_GUID_INDEX_INTERVAL_SECONDS = 2f;

        internal sealed class SharedGuidEntry
        {
            internal GameObject Owner;
            internal string OwnGuid;
            internal string SharedGuid;
        }

        internal static readonly Dictionary<int, SharedGuidEntry> s_SharedGuidEntries = new Dictionary<int, SharedGuidEntry>();
        internal static readonly Dictionary<string, GameObject> s_SharedGuidObjects = new Dictionary<string, GameObject>();
        private static float s_NextSharedGuidIndexTime;
        private const float MISSING_GUID_RETRY_SECONDS = 60f;
        private static readonly Dictionary<string, float> s_MissingGuids = new Dictionary<string, float>();

        // Read before the saved content returns, so ids that content or the co-op mod bring later are never changed.
        internal static void RememberAuthoredGuids(SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null) return;
            instance.AuthoredGuids.Clear();
            foreach (ObjectGuid objectGuid in instance.MasterInterior.GetComponentsInChildren<ObjectGuid>(true))
            {
                if (objectGuid == null) continue;
                string guid = ObjectGuid.MaybeGetGuidFromGameObject(objectGuid.gameObject);
                if (!string.IsNullOrEmpty(guid)) instance.AuthoredGuids.Add(guid);
            }
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[SHARED-ID] {instance.Config.ResolvedInstanceId}: {instance.AuthoredGuids.Count} guids came with the interior.");
        }

        internal static string SharedGuidOf(GameObject gameObject)
        {
            long timingStart = PerfProbe.Begin();
            string guid = ReadSharedGuid(gameObject);
            PerfProbe.Timed(PerfProbe.CoopCall.GuidOfObject, timingStart);
            return guid;
        }

        private static string ReadSharedGuid(GameObject gameObject)
        {
            string ownGuid = ObjectGuid.MaybeGetGuidFromGameObject(gameObject);
            if (string.IsNullOrEmpty(ownGuid) || ownGuid.StartsWith(SHARED_GUID_MARKER, System.StringComparison.Ordinal)) return ownGuid;

            // An id once given stays with the object: a piece put down outside its room is the same piece to other players.
            int instanceId = gameObject.GetInstanceID();
            SharedGuidEntry entry;
            if (s_SharedGuidEntries.TryGetValue(instanceId, out entry) && entry.OwnGuid == ownGuid)
            {
                s_SharedGuidObjects[entry.SharedGuid] = gameObject;
                return entry.SharedGuid;
            }

            string sharedGuid;
            if (!SharedIdMemory.TryTakeRememberedSharedGuid(gameObject, ownGuid, out sharedGuid))
                sharedGuid = WorkOutSharedGuid(gameObject, ownGuid);
            if (sharedGuid != ownGuid) SharedIdMemory.KeepSharedGuid(gameObject, ownGuid, sharedGuid);
            return sharedGuid;
        }

        // A guid the building came with is shown under an id of that building; any other is shown as it is.
        internal static string WorkOutSharedGuid(GameObject gameObject, string ownGuid)
        {
            if (ownGuid.StartsWith(SHARED_GUID_MARKER, System.StringComparison.Ordinal)) return ownGuid;

            string buildingId = SeamlessInteriorsMod.BuildingOf(gameObject.transform);
            SeamlessInteriorInstance building;
            if (buildingId == null || !SeamlessInteriorsMod.ActiveInteriors.TryGetValue(buildingId, out building) || !building.AuthoredGuids.Contains(ownGuid))
                return ownGuid;
            return SHARED_GUID_MARKER + SeamlessInteriorsMod.GuidFromKey(buildingId + "|" + ownGuid).Substring(SHARED_GUID_MARKER.Length);
        }

        internal static GameObject FindBySharedGuid(string guid)
        {
            long timingStart = PerfProbe.Begin();
            GameObject found = SearchBySharedGuid(guid);
            PerfProbe.Timed(PerfProbe.CoopCall.GuidSearch, timingStart);
            return found;
        }

        private static GameObject SearchBySharedGuid(string guid)
        {
            // An object another player's mod spawned carries the id as its own, so the game knows it.
            GameObject registered = Il2CppTLD.PDID.PdidTable.GetGameObject(guid);
            if (guid == null || !guid.StartsWith(SHARED_GUID_MARKER, System.StringComparison.Ordinal)) return registered;
            if (registered != null) return registered;

            GameObject found;
            if (s_SharedGuidObjects.TryGetValue(guid, out found) && found != null) return found;

            // Walking every room is slow, so an id it did not turn up is left alone for a while.
            float searchAgainTime;
            if (s_MissingGuids.TryGetValue(guid, out searchAgainTime) && Time.unscaledTime < searchAgainTime) return null;
            if (Time.unscaledTime < s_NextSharedGuidIndexTime) return null;
            s_NextSharedGuidIndexTime = Time.unscaledTime + SHARED_GUID_INDEX_INTERVAL_SECONDS;

            long indexStart = PerfProbe.Begin();
            IndexRoomGuids();
            PerfProbe.Timed(PerfProbe.CoopCall.GuidIndex, indexStart);
            if (s_SharedGuidObjects.TryGetValue(guid, out found) && found != null) return found;

            s_MissingGuids[guid] = Time.unscaledTime + MISSING_GUID_RETRY_SECONDS;
            return null;
        }

        // The game's own fire search compares the fire's real guid, so a per-building id is resolved first.
        internal static Fire FindFireBySharedGuid(string guid)
        {
            long timingStart = PerfProbe.Begin();
            Fire fire = SearchFireBySharedGuid(guid);
            PerfProbe.Timed(PerfProbe.CoopCall.FireSearch, timingStart);
            return fire;
        }

        private static Fire SearchFireBySharedGuid(string guid)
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
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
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
            SharedIdMemory.ForgetSharedGuidMemory();
            s_MissingGuids.Clear();
            s_NextSharedGuidIndexTime = 0f;
        }

        // True when every building of the loaded region is built and filled; otherwise names the first one that is not.
        internal static bool AreRegionRoomsReady(string region, out string waitingFor)
        {
            waitingFor = null;
            if (s_SharedRegionName != region) ForgetSharedGuids();
            s_SharedRegionName = region;
            bool regionHasBuildings = false;

            for (int index = 0; index < SeamlessInteriorsMod.SupportedInteriors.Count; index++)
            {
                InteriorConfig config = SeamlessInteriorsMod.SupportedInteriors[index];
                if (config == null || config.ExteriorSceneName != region) continue;
                regionHasBuildings = true;

                SeamlessInteriorInstance instance;
                if (SeamlessInteriorsMod.ActiveInteriors.TryGetValue(config.ResolvedInstanceId, out instance) && instance != null
                    && SeamlessInteriorsMod.IsBuiltForPlay(instance) && instance.ContentHydrated) continue;

                waitingFor = config.ResolvedInstanceId;
                return false;
            }

            if (!regionHasBuildings || SeamlessInteriorsMod.s_RegionBatchDone) return true;
            waitingFor = "the end of the region load";
            return false;
        }

        // Switched on, or switched off only because SI closed its room or hid it behind an open one.
        internal static bool IsPresentForOtherPlayers(GameObject gameObject)
        {
            long timingStart = PerfProbe.Begin();
            bool present = IsSwitchedOnApartFromRooms(gameObject);
            PerfProbe.Timed(PerfProbe.CoopCall.PresenceCheck, timingStart);
            return present;
        }

        private static bool IsSwitchedOnApartFromRooms(GameObject gameObject)
        {
            if (gameObject.activeInHierarchy) return true;

            Transform transform = gameObject.transform;
            if (SeamlessInteriorsMod.BuildingOf(transform) != null)
            {
                Transform room = transform.root;
                for (Transform node = transform; node != null && node != room; node = node.parent)
                    if (!node.gameObject.activeSelf) return false;
                return true;
            }

            for (Transform node = transform; node != null; node = node.parent)
                if (!node.gameObject.activeSelf && !SeamlessInteriorsMod.s_ExternalHideSet.Contains(node.gameObject.GetInstanceID())) return false;
            return true;
        }

        // True while SI has the object's whole room switched off: an animation started then never ends.
        internal static bool IsInHiddenRoom(GameObject gameObject)
        {
            return !gameObject.activeInHierarchy && SeamlessInteriorsMod.BuildingOf(gameObject.transform) != null;
        }

        private static SeamlessInteriorInstance BuildingStandingAt(Vector3 position)
        {
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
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
            string currentBuilding = SeamlessInteriorsMod.BuildingOf(transform);
            SeamlessInteriorInstance owner = BuildingStandingAt(transform.position);

            if (owner != null && owner.Config.IsParked && currentBuilding != owner.Config.ResolvedInstanceId)
            {
                transform.SetParent(owner.MasterInterior.transform, true);
                SeamlessInteriorsMod.FreezeGearPhysics(gear);
            }
            else if (owner == null && currentBuilding != null && HasLeftParkedRoom(currentBuilding, transform.position))
            {
                DetachToRegion(transform);
            }
        }

        // Furniture another player moved joins the room it now stands in, so it is not hidden with the room it left.
        internal static void RehomeSharedFurniture(GameObject gameObject)
        {
            if (gameObject == null || !gameObject.activeSelf || PlayerRefs.IsPlayerRoot(gameObject.transform.root)) return;

            Transform transform = gameObject.transform;
            string currentBuilding = SeamlessInteriorsMod.BuildingOf(transform);
            SeamlessInteriorInstance owner = BuildingStandingAt(transform.position);

            if (owner != null && currentBuilding != owner.Config.ResolvedInstanceId && (currentBuilding != null || owner.Config.IsParked))
            {
                // Read before the move: the id the other players used must not be worked out again from the new room.
                SharedGuidOf(gameObject);
                transform.SetParent(owner.MasterInterior.transform, true);
                var placeable = gameObject.GetComponent<Il2CppTLD.Placement.Placeable>();
                if (placeable != null && !SeamlessInteriorsMod.IsRoomsOwnObject(owner, placeable)) SeamlessInteriorsMod.MarkAdoptedPlaceableAsSpawned(owner, transform);
            }
            else if (owner == null && currentBuilding != null && HasLeftParkedRoom(currentBuilding, transform.position))
            {
                SharedGuidOf(gameObject);
                DetachToRegion(transform);
            }
        }

        private static void DetachToRegion(Transform transform)
        {
            transform.SetParent(null, true);
            var region = SeamlessInteriorsMod.RealSceneByName(RealActiveSceneName());
            if (region.isLoaded) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(transform.gameObject, region);
        }

        // Only a parked room is left for certain; at ground level an item by a wall can read as outside.
        private static bool HasLeftParkedRoom(string buildingId, Vector3 position)
        {
            SeamlessInteriorInstance instance;
            return SeamlessInteriorsMod.ActiveInteriors.TryGetValue(buildingId, out instance) && instance != null && instance.Config.IsParked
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
            if (building != null && SeamlessInteriorsMod.PlayerInteriorId != building.Config.ResolvedInstanceId)
            {
                layer = SeamlessInteriorsMod.OutsideInHeldRoomLayer(building.Config.ResolvedInstanceId);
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
#endif
