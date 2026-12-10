using Il2CppTLD.WeatherParticle;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Runtime state of one building in the running game.
    public class SeamlessInteriorInstance
    {
        // Outdoor objects that were found in the world and matched to this instance.
        public List<GameObject> ResolvedExternalHiddenObjects = new List<GameObject>();
        public InteriorConfig Config { get; private set; }

        public bool RunCompleted = false;
        // The frame the build finished in; the window setup waits for a later one.
        public int BuiltAtFrame = -1;
        public bool IsCloningRoutineActive = false;

        // A build was asked for (at load, by distance, by a door or a mod) and has not finished.
        public bool BuildQueued = false;

        // The room's lights, and their layer masks, emptied while it is built switched on but unseen (OnDemandBuild.cs).
        public List<Light> LightsHeldOffWhileBuilding = new List<Light>();
        public List<int> HeldLightMasks = new List<int>();
        public bool InteriorPersisted = false;

        // This building's loot has not been generated for this save yet; the RandomSpawnObject selection is still due (see PerformInitialLootRoll).
        public bool PendingInitialLootRoll = false;

        public GameObject ExteriorShell = null;
        public GameObject MasterInterior = null;

        // Degrees about the vertical that a parked room was turned on top of the author's rotation, to face its shell; zero when not turned.
        public float ParkedYawCorrection = 0f;
        public BoxCollider InteriorTrigger = null;

        // Renderers the interior scene ships switched off (AFHangar's stair collision ramps).
        // ShowCloneRenderers leaves them as they are.
        public List<Renderer> SceneDisabledRenderers = new List<Renderer>();

        public List<WeatherParticleManager.ParticleKillerInstance> CustomKillers = new List<WeatherParticleManager.ParticleKillerInstance>();
        public WeatherParticleManager.ParticleKillerInstance ParticleKiller = null;

        public bool WatchdogStarted = false;

        // Which generation of this instance the running watchdog belongs to; bumping it makes the old watchdog loop exit on its next tick.
        public int WatchdogGeneration = 0;

        // Lazy content hydration: while ContentHydrated is false the mod must never write this instance's content save files; every Save* function checks this flag first.
        public bool ContentHydrated = false;
        public bool HydrationInProgress = false;

        // The clone's fires carry the saved state; until then its fire file must not be written (FireFiles.cs).
        public bool FiresRestored = false;

        // The delayed check after a load (placed decorations, leaked gear copies) has run for this building.
        public bool InitialCheckDone = false;

        // Decorations filed under the BoxSector they stand in (see BoxSectors.cs); cleared when positions are restored.
        public bool BoxSectorsSynced = false;

        // Guids of the placeables the mod created in this building (the player's own furniture, decorations and looted containers), tracked explicitly rather than guessed from names.
        public readonly System.Collections.Generic.HashSet<string> SpawnedPlaceableGuids =
            new System.Collections.Generic.HashSet<string>();

        // Guids the pre-mod import switched off because the game's save listed them as Removed, kept so diagnostics can say why an object is dark.
        public readonly System.Collections.Generic.HashSet<string> LegacyRemovedGuids =
            new System.Collections.Generic.HashSet<string>();

        // Of the player's own objects, the ones the save says should be standing here; any that turns up switched off is repaired (RepairSpawnedPlaceables).
        public readonly System.Collections.Generic.HashSet<string> SpawnedShouldBeActive =
            new System.Collections.Generic.HashSet<string>();

        // Saved records the restore could not apply (missing prefab, unmatched container, failed
        // re-create). Written back verbatim on every save, so a failed load never erases them.
        public readonly System.Collections.Generic.List<string> OrphanGearEntries = new System.Collections.Generic.List<string>();
        public readonly System.Collections.Generic.List<string> OrphanContainerEntries = new System.Collections.Generic.List<string>();
        public readonly System.Collections.Generic.List<string> OrphanSpawnEntries = new System.Collections.Generic.List<string>();

        // The scene's ids and the clone's place, for "Prepare for uninstall" (VanillaIndex.cs).
        public VanillaRoomFacts VanillaFacts;
        public bool VanillaFactsRetaken;

        // Items put back by the door after falling under the room, waiting for its floor colliders.
        public readonly System.Collections.Generic.List<UnityEngine.GameObject> GearToSettle = new System.Collections.Generic.List<UnityEngine.GameObject>();

        // Lighting parts each mode needs, kept in both so F8 can switch live (see LightingModeSwitch.cs).
        public readonly System.Collections.Generic.List<UnityEngine.GameObject> DarkOnlyObjects = new System.Collections.Generic.List<UnityEngine.GameObject>();
        public readonly System.Collections.Generic.List<UnityEngine.ReflectionProbe> DarkOnlyProbes = new System.Collections.Generic.List<UnityEngine.ReflectionProbe>();
        public readonly System.Collections.Generic.List<UnityEngine.Light> BigPointLights = new System.Collections.Generic.List<UnityEngine.Light>();
        public readonly System.Collections.Generic.List<UnityEngine.GameObject> DarkActivatedObjects = new System.Collections.Generic.List<UnityEngine.GameObject>();
        public readonly System.Collections.Generic.List<UnityEngine.Behaviour> DarkEnabledManagers = new System.Collections.Generic.List<UnityEngine.Behaviour>();
        public readonly System.Collections.Generic.List<bool> DarkOnlyWasActive = new System.Collections.Generic.List<bool>();
        public readonly System.Collections.Generic.List<bool> BigPointLightWasEnabled = new System.Collections.Generic.List<bool>();
        public bool? AppliedDarkMode = null;

        // Renderers lit from the interior's own probes in dark mode (see InteriorProbes.cs), by instance id.
        public readonly System.Collections.Generic.Dictionary<int, ProbedRenderer> ProbedRenderers =
            new System.Collections.Generic.Dictionary<int, ProbedRenderer>();

        // Lightmapped renderers with their baked and stripped looks (see StripBakedLightmaps).
        public readonly System.Collections.Generic.List<LightmappedRenderer> LightmappedRenderers =
            new System.Collections.Generic.List<LightmappedRenderer>();

        public void ClearLightingModeParts()
        {
            ProbedRenderers.Clear();
            LightmappedRenderers.Clear();
            DarkOnlyObjects.Clear(); DarkOnlyWasActive.Clear(); DarkOnlyProbes.Clear();
            BigPointLights.Clear(); BigPointLightWasEnabled.Clear();
            DarkActivatedObjects.Clear(); DarkEnabledManagers.Clear();
            AppliedDarkMode = null;
        }

        // The file existed but could not be read: never overwrite it from this clone.
        public bool GearSaveBlocked = false;
        public bool ContainerSaveBlocked = false;
        public bool PlaceableSaveBlocked = false;

        // Containers on furniture moved out of the clone's hierarchy, found by the last placeable save.
        public readonly List<Il2Cpp.Container> MovedContainers = new List<Il2Cpp.Container>();

        // Guids of this room's furniture; kept when customize mode moves a piece out of the room's hierarchy.
        public readonly HashSet<string> RoomPlaceableGuids = new HashSet<string>();

        // The furniture objects the room was built with. Houses of one type share guids, so only the object tells whose it is.
        public readonly HashSet<int> OwnPlaceableObjects = new HashSet<int>();
        public readonly HashSet<string> OwnPlaceableGuids = new HashSet<string>();
        // Every guid the interior itself came with, filled only while a co-op mod is installed (SharedWorld.cs).
        public readonly HashSet<string> AuthoredGuids = new HashSet<string>();
        // The random sets holding containers, and the containers that came switched off (SharedLoot.cs).
#if SI_MULTIPLAYER
        internal readonly List<RoomRandomSet> RandomSets = new List<RoomRandomSet>();
#endif
        public readonly HashSet<int> AuthoredOffContainers = new HashSet<int>();
        // Other houses' furniture guids that this room's placed records were rebuilt without.
        public readonly HashSet<string> ReplacedPlacedGuids = new HashSet<string>();

        // Records of other buildings' furniture put down in this room, not found yet because that building is not built.
        internal readonly Dictionary<string, SeamlessInteriorsMod.PlaceableEntry> WaitingMoves =
            new Dictionary<string, SeamlessInteriorsMod.PlaceableEntry>();

        public void ClearOrphans()
        {
            WaitingMoves.Clear();
            OwnPlaceableObjects.Clear();
            OwnPlaceableGuids.Clear();
            ReplacedPlacedGuids.Clear();
            OrphanGearEntries.Clear();
            OrphanContainerEntries.Clear();
            OrphanSpawnEntries.Clear();
            GearSaveBlocked = false;
            ContainerSaveBlocked = false;
            PlaceableSaveBlocked = false;
        }

        // The hydration coroutine while it is running, so a player reaching the door early can take it over and drain it to completion.
        public System.Collections.IEnumerator HydrationRoutine = null;

        // Set while probing whether this building has data in the game's own pre-mod save (see LegacyImport.cs).
        public LegacyImportState LegacyImport = LegacyImportState.Unknown;

        // How the vanilla scene save data for this building is addressed in the slot.
        public LegacySourceKind LegacySource = LegacySourceKind.None;
        public string LegacySourceId = null;

        // The blob the probe already pulled out of the slot, held until the transcode consumes it and released when the import finishes.
        public string LegacyRawBlob = null;

        // Time while the clone is closed: component lists collected when the clone closes, used by FrozenTime.cs to advance timers by hand.
        public readonly List<Il2Cpp.Fire> ClosedFires = new List<Il2Cpp.Fire>();
        public readonly List<Il2Cpp.CookingPotItem> ClosedCookingPots = new List<Il2Cpp.CookingPotItem>();

        // Burning light sources: their fuel and burn time run down while the building is shut,
        // as the vanilla save's catch-up does when an interior scene comes back.
        public readonly List<Il2CppTLD.Gear.KeroseneLampItem> ClosedLamps = new List<Il2CppTLD.Gear.KeroseneLampItem>();
        public readonly List<Il2Cpp.TorchItem> ClosedTorches = new List<Il2Cpp.TorchItem>();
        public readonly List<Il2Cpp.FlareItem> ClosedFlares = new List<Il2Cpp.FlareItem>();

        // Curing items (saplings, hides, guts): their evolve time runs on as well.
        public readonly List<Il2Cpp.EvolveItem> ClosedEvolveItems = new List<Il2Cpp.EvolveItem>();

        // Heat while the clone is parked for another region: each fire is given the life it had left and heats until it runs out; dropped when the clone is reattached.
        public readonly List<Il2Cpp.Fire> ParkedFires = new List<Il2Cpp.Fire>();
        public readonly List<float> ParkedFireSecondsLeft = new List<float>();
        public bool ParkedHeatCacheBuilt = false;

        // Was the clone open the last time the tick looked? The open-to-closed edge triggers the rescan.
        public bool ClosedTimeWasOpen = true;

        // Forces a rescan even without that edge (a clone that was already closed the first
        // time the tick saw it, or a save/load that put a new Fire into a closed clone).
        public bool ClosedTimeCacheDirty = true;
        public float ClosedTimeNextRescan = 0f;

        // Exterior fire effects: the chimneys and window glass on this building's shell and which fire smokes through which chimney; rebuilt whenever ExteriorShell is replaced.
        public ExteriorFireEffect ExteriorEffects = null;

        // Has the safehouse "clear junk" (R) action been used on this building? The game's own flag is per scene (see Junk.cs).
        public bool JunkCleared = false;

        // Junk objects switched off by clearing this building (by the mod or the game's own ClearJunk); only these may be re-enabled, so objects the template left disabled are not touched.
        public List<GameObject> JunkClearedObjects = new List<GameObject>();

        // Objects inside this building that are not children of its clone, switched off by hand when the clone closes; recorded so the show pass avoids two whole-scene searches (OutsidersRecorded says whether the list can be trusted).
        public readonly List<GameObject> HiddenOutsiders = new List<GameObject>();
        public bool OutsidersRecorded = false;

        // The ParticleKiller trigger bounds are expanded by (1, 3, 1) when built; shrinking by the same amount recovers the true volume.
        private static readonly Vector3 TRIGGER_EXPANSION = new Vector3(1.0f, 3.0f, 1.0f);

        public SeamlessInteriorInstance(InteriorConfig config)
        {
            Config = config;
        }

        // Distance from a world position to this building, measured to whichever of its two halves (clone and shell) is nearer.
        public float DistanceFrom(Vector3 worldPosition)
        {
            float distance = Vector3.Distance(worldPosition, Config.FallbackPosition);

            if (MasterInterior != null)
                distance = Mathf.Min(distance, Vector3.Distance(worldPosition, MasterInterior.transform.position));

            return distance;
        }

        public bool IsPositionInVolume(Vector3 worldPosition, float padding = 0f)
        {
            if (MasterInterior == null || InteriorTrigger == null) return false;

            Vector3 localPosition = InteriorTrigger.transform.InverseTransformPoint(worldPosition);

            // Undo the padding the trigger was built with to get the true volume.
            Vector3 size = InteriorTrigger.size - TRIGGER_EXPANSION;
            size = new Vector3(
                Mathf.Max(0.1f, size.x),
                Mathf.Max(0.1f, size.y),
                Mathf.Max(0.1f, size.z));

            Bounds volume = new Bounds(InteriorTrigger.center, size);
            // A negative padding keeps doorway items out, so it shrinks only the walls:
            // shrinking the floor too dropped furniture standing on it from the save.
            if (padding > 0f) volume.Expand(padding);
            else if (padding < 0f) volume.Expand(new Vector3(padding, 0f, padding));

            return volume.Contains(localPosition);
        }

        // The room's true volume as a world box (its trigger without the padding), for telling whether
        // two parked rooms overlap. Works with the room switched off: only transforms are read.
        public bool TryGetRoomWorldBox(out Bounds box)
        {
            box = default(Bounds);
            if (MasterInterior == null || InteriorTrigger == null) return false;
            Vector3 size = InteriorTrigger.size - TRIGGER_EXPANSION;
            Vector3 half = new Vector3(Mathf.Max(0.05f, size.x), Mathf.Max(0.05f, size.y), Mathf.Max(0.05f, size.z)) * 0.5f;
            Transform transform = InteriorTrigger.transform;
            Vector3 minimumCorner = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), maximumCorner = -minimumCorner;
            for (int deepIndex = 0; deepIndex < 8; deepIndex++)
            {
                Vector3 corner = InteriorTrigger.center + new Vector3((deepIndex & 1) == 0 ? half.x : -half.x, (deepIndex & 2) == 0 ? half.y : -half.y, (deepIndex & 4) == 0 ? half.z : -half.z);
                Vector3 world = transform.TransformPoint(corner);
                minimumCorner = Vector3.Min(minimumCorner, world); maximumCorner = Vector3.Max(maximumCorner, world);
            }
            box.SetMinMax(minimumCorner, maximumCorner);
            return true;
        }

        private const float RAY_EARLY_REJECT_PADDING = 12f;

        // The one question for a parked building: is this position in the room? Answered first from the shell's mesh bounds carried up by ParkOffset (with allowances), then from the built room's own box; needs no colliders, active clone or memory.
        private const float PARKED_ROOM_SIDE_ALLOWANCE = 1.5f;
        private const float PARKED_ROOM_HEIGHT_ALLOWANCE = 3f;
        private bool _shellBoundsCached;
        private bool _shellBoundsValid;
        private Bounds _shellBounds;

        public bool IsPositionInParkedRoom(Vector3 position, float padding = 1f)
        {
            if (Config == null || !Config.IsParked) return false;

            Bounds shell;
            if (TryGetShellMeshBounds(out shell))
            {
                var expected = new Bounds(shell.center + Config.ParkOffset, shell.size);
                expected.Expand(new Vector3(2f * (PARKED_ROOM_SIDE_ALLOWANCE + padding),
                                            2f * (PARKED_ROOM_HEIGHT_ALLOWANCE + padding),
                                            2f * (PARKED_ROOM_SIDE_ALLOWANCE + padding)));
                if (expected.Contains(position)) return true;
            }

            return IsPositionInVolume(position, padding);
        }

        // From the meshes through their transforms, not Renderer.bounds (a box at the origin for an inactive object); cached, since a shell does not move.
        private bool TryGetShellMeshBounds(out Bounds bounds)
        {
            bounds = _shellBounds;
            if (_shellBoundsCached) return _shellBoundsValid;
            if (ExteriorShell == null) return false;     // not cached: the shell may not be bound yet

            Vector3 minimumCorner = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 maximumCorner = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            bool any = false;
            var filters = ExteriorShell.GetComponentsInChildren<MeshFilter>(true);
            for (int index = 0; index < filters.Length; index++)
            {
                var filter = filters[index];
                if (filter == null || filter.sharedMesh == null) continue;
                Bounds mesh = filter.sharedMesh.bounds;
                Matrix4x4 toWorld = filter.transform.localToWorldMatrix;
                for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                {
                    Vector3 corner = mesh.center + new Vector3(
                        ((deepIndex & 1) == 0) ? mesh.extents.x : -mesh.extents.x,
                        ((deepIndex & 2) == 0) ? mesh.extents.y : -mesh.extents.y,
                        ((deepIndex & 4) == 0) ? mesh.extents.z : -mesh.extents.z);
                    Vector3 world = toWorld.MultiplyPoint3x4(corner);
                    minimumCorner = Vector3.Min(minimumCorner, world);
                    maximumCorner = Vector3.Max(maximumCorner, world);
                }
                any = true;
            }

            _shellBoundsCached = true;
            _shellBoundsValid = any;
            if (any) { _shellBounds = new Bounds(); _shellBounds.SetMinMax(minimumCorner, maximumCorner); }
            bounds = _shellBounds;
            return any;
        }

        // Full inside test: ray based, with a bounds fallback for awkward geometry.
        public bool IsPositionInside(Vector3 position)
        {
            if (MasterInterior == null) return false;

            // For a parked room this GEOMETRIC question is answered by the box, active or not. That
            // replaces the rays below, not the door transitions: those still set the inside flag.
            if (Config != null && Config.IsParked) return IsPositionInParkedRoom(position);

            // With MasterInterior inactive the colliders are gone and a raycast would
            // lie. An inactive MasterInterior means the player is outside.
            if (!MasterInterior.activeSelf) return false;

            // Cheap geometric pre-rejection: no rays for points well outside the volume.
            if (InteriorTrigger != null && !IsPositionInVolume(position, RAY_EARLY_REJECT_PADDING))
                return false;

            // During a load the game can snap the player into the terrain, so the ray
            // origin is lifted 2.5m to keep the rays from missing the building's floor.
            Vector3 rayOrigin = position + (Vector3.up * 2.5f);

            // 1. CEILING CHECK (ray upwards)
            bool roofHit = CheckDirectionForInterior(rayOrigin, Vector3.up, 30f);

            // 2. FLOOR CHECK (ray downwards)
            bool floorHit = CheckDirectionForInterior(rayOrigin, Vector3.down, 30f);

            // A roof of this building above us and a floor of it below us means we are
            // definitely inside.
            if (roofHit && floorHit) return true;

            // Fallback: raycasts can fail (sloped roofs, thin colliders, large hangars), so inside the InteriorTrigger bounds still counts as inside.
            if (InteriorTrigger != null)
            {
                Vector3 localPosition = InteriorTrigger.transform.InverseTransformPoint(position);
                Bounds localBounds = new Bounds(InteriorTrigger.center, InteriorTrigger.size);
                // Shrink slightly so doorways do not produce false positives.
                localBounds.Expand(-0.5f);
                if (localBounds.Contains(localPosition))
                    return true;
            }

            return false;
        }

        // Is there a piece of this building directly overhead? Separates objects on the porch from genuinely indoor ones without demanding a floor; needs the clone open.
        public bool IsUnderInteriorRoof(Vector3 position, float originLift = ITEM_RAY_ORIGIN_LIFT)
        {
            if (MasterInterior == null || !MasterInterior.activeSelf) return false;

            if (InteriorTrigger != null && !IsPositionInVolume(position, RAY_EARLY_REJECT_PADDING))
                return false;

            return CheckDirectionForInterior(position + (Vector3.up * originLift), Vector3.up, 30f);
        }

        public bool IsPositionInsideRaycastOnly(Vector3 position, float originLift = 2.5f)
        {
            if (MasterInterior == null) return false;
            if (!MasterInterior.activeSelf) return false;

            // Generous pre-rejection; a reject test only, so it skips rays for distant points and does not break the "no bounds fallback" rule.
            if (InteriorTrigger != null && !IsPositionInVolume(position, RAY_EARLY_REJECT_PADDING))
                return false;

            Vector3 rayOrigin = position + (Vector3.up * originLift);
            bool roofHit = CheckDirectionForInterior(rayOrigin, Vector3.up, 30f);
            bool floorHit = CheckDirectionForInterior(rayOrigin, Vector3.down, 30f);
            return roofHit && floorHit;
        }

        // Ray lift for items: 0.15 m is enough that the downward ray does not start inside the item's collider and small enough not to clear the ceiling.
        public const float ITEM_RAY_ORIGIN_LIFT = 0.15f;

        private bool CheckDirectionForInterior(Vector3 origin, Vector3 direction, float maximumDistance)
        {
            // QueryTriggerInteraction.Ignore so invisible triggers are not hit.
            int hitCount = RayScan.Cast(origin, direction, maximumDistance,
                                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            if (hitCount <= 0) return false;   // nothing hit at all -> outside

            Transform masterTransform = MasterInterior.transform;
            Transform shellTransform = (ExteriorShell != null) ? ExteriorShell.transform : null;

            for (int step = 0; step < hitCount; step++)
            {
                int index = RayScan.NextClosest();
                if (index < 0) break;

                Collider collider = RayScan.Get(index).collider;
                if (collider == null) continue;

                Transform colliderTransform = collider.transform;

                // 1. Ignore the player's own body (capsule collider).
                if (PlayerRefs.IsPlayerRoot(colliderTransform.root))
                    continue;

                // 2. Pass through the exterior shell.
                if (shellTransform != null && colliderTransform.IsChildOf(shellTransform))
                    continue;

                // 3. Pass through dropped GearItems and Placeables (furniture).
                if (collider.GetComponentInParent<Il2Cpp.GearItem>() != null || collider.GetComponentInParent<Il2CppTLD.Placement.Placeable>() != null)
                    continue;

                // 4. And through what mods built in the world (an Architect wall): not the building's own geometry.
                if (SeamlessInteriorsMod.IsModOwnedRoot(colliderTransform.root))
                    continue;

                // Is the FIRST valid object hit part of MasterInterior?
                // If not we are outside it - either way this is the answer.
                return colliderTransform.IsChildOf(masterTransform);
            }

            // Only pass-through hits: treat as outside.
            return false;
        }
    }
}
