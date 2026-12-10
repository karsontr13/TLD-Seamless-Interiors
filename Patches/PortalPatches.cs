using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using System.Collections.Generic;

namespace SeamlessInteriors
{
    // The heart of the mod: every door that would trigger a scene load becomes a teleport inside the current region. This patch stops fall damage when arriving back from the mine, where the game spawns the player at a point the region lacks.
    [HarmonyLib.HarmonyPatch(typeof(FallDamage), nameof(FallDamage.ApplyFallDamage))]
    public class ArrivalFallDamagePatch
    {
        public static bool Prefix()
        {
            if (!SeamlessInteriorsMod.ArrivalProtected) return true;
            ModLogger.Info("[RETURN] Fall damage on arriving in the room was blocked.");
            return false;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(LoadingZone), nameof(LoadingZone.OnTriggerEnter))]
    public class LoadingZoneEnterPatch
    {
        public static void Prefix(LoadingZone __instance, Collider other)
        {
            if (__instance == null || other == null || !PlayerRefs.IsUnderPlayer(other.transform)) return;
            PortalMagicPatch.OnLoadingZone(__instance.m_PartnerLoadScene);
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(LoadingZone), nameof(LoadingZone.PerformInteraction))]
    public class LoadingZoneInteractPatch
    {
        public static void Prefix(LoadingZone __instance)
        {
            if (__instance != null) PortalMagicPatch.OnLoadingZone(__instance.m_PartnerLoadScene);
        }
    }

    // Walk-in transitions (the whaling ship's hull opening) fire from OnTriggerEnter and never
    // reach PerformInteraction; route the player's contact through the same door logic.
    [HarmonyLib.HarmonyPatch(typeof(LoadScene), nameof(LoadScene.OnTriggerEnter))]
    public class PortalContactPatch
    {
        public static bool Prefix(LoadScene __instance, Collider other)
        {
            if (__instance == null || other == null || !__instance.m_TransitionOnContact) return true;
            if (!PlayerRefs.IsUnderPlayer(other.transform)) return true;
            if (PortalMagicPatch.Prefix(__instance)) return true;

            // No click ended this one: drop the hovered trigger, or the clone's exit prompt stays on screen.
            GameManager.GetPlayerManagerComponent()?.ResetInteraction();
            return false;
        }
    }

    // A hold-to-use door (the whaling ship's hull) is finished by LoadScene.Update calling Activate itself,
    // never PerformInteraction; it loaded the original scene. Doors already decided this frame pass.
    [HarmonyLib.HarmonyPatch(typeof(LoadScene), nameof(LoadScene.Activate), new[] { typeof(bool) })]
    public class PortalActivatePatch
    {
        public static bool Prefix(LoadScene __instance)
        {
            if (__instance == null || PortalMagicPatch.DecidedThisFrame(__instance)) return true;
            if (PortalMagicPatch.Prefix(__instance)) return true;
            // In the game a scene load ends this wait; with none, Update used the door again every frame.
            __instance.m_ActivateWhenPlayerTouchGround = false;
            GameManager.GetPlayerManagerComponent()?.ResetInteraction();
            return false;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(LoadScene), nameof(LoadScene.PerformInteraction))]
    public class PortalMagicPatch
    {
        private static int s_DecidedFrame = -1;
        private static LoadScene s_DecidedDoor;

        internal static bool DecidedThisFrame(LoadScene door)
        {
            return s_DecidedFrame == Time.frameCount && s_DecidedDoor != null && s_DecidedDoor.Pointer == door.Pointer;
        }

        internal static void MarkDecided(LoadScene door)
        {
            s_DecidedFrame = Time.frameCount;
            s_DecidedDoor = door;
        }

        public static bool Prefix(LoadScene __instance)
        {
            MarkDecided(__instance);
            PlayerManager playerManager = GameManager.GetPlayerManagerComponent();
            if (playerManager == null) return true;

            // Back into a cloned building from a scene SI does not clone: load its region instead.
            if (TryRedirectIntoClone(__instance)) return true;

            // The lighting in force now is the side being left; see ParkedRoomDoorLighting.cs.
            SeamlessInteriorsMod.RememberLightingBeforeDoor();

            // Sub-interior link check: transition from inside one interior scene into another (the basement door inside FarmHouse, the doors inside Carter Dam); runs before the normal enter/exit logic.
            {
                var subResult = TryHandleSubInteriorLink(__instance);
                if (subResult.HasValue)
                    return subResult.Value; // true = let the game handle it, false = mod handled it
            }
            // ─── END SUB-INTERIOR LINK CHECK ───

            SeamlessInteriorInstance matchedInstance = null;
            bool isEntering = false;
            bool isExiting = false;

            // Does this door belong to one of the active buildings? Instances that are not ready yet must match too, or the game treats the door as an original scene transition.
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                bool isShellDoor = instance.ExteriorShell != null && __instance.transform.IsChildOf(instance.ExteriorShell.transform);
                bool isInteriorDoor = instance.MasterInterior != null && __instance.transform.IsChildOf(instance.MasterInterior.transform);

                if (isShellDoor || isInteriorDoor)
                {
                    // Entering: the door's target scene is this interior's scene.
                    if (__instance.m_SceneToLoad == instance.Config.InteriorSceneBaseName)
                    {
                        matchedInstance = instance;
                        isEntering = true;
                        break;
                    }
                    // A generated config's door on to another interior (the concentrator's mine shafts)
                    // is no way out: leave it to the game's own transition.
                    else if (isInteriorDoor && !LeadsToARegion(__instance.m_SceneToLoad)
                             && (instance.Config.DoorSpawnPoints == null || instance.Config.DoorSpawnPoints.Count == 0)
                             && instance.Config.ExitSpawnPosition == Vector3.zero)
                    {
                        NoteLeftThrough(instance, __instance);
                        continue;
                    }
                    // Exiting: the door is a child of MasterInterior and is not an entry.
                    else if (isInteriorDoor)
                    {
                        matchedInstance = instance;
                        isExiting = true;
                        break;
                    }
                    // Shell child door pointing at a different scene: it may be another instance's InteriorSceneBaseName (the basement's outer door on the FarmHouse shell), so redirect to that instance.
                    else if (isShellDoor)
                    {
                        // Several buildings can share that scene: take the one nearest the door, not the first.
                        float bestRedirectDistance = float.MaxValue;
                        foreach (var otherInstance in SeamlessInteriorsMod.ActiveInteriors.Values)
                        {
                            if (otherInstance == instance) continue;
                            if (__instance.m_SceneToLoad != otherInstance.Config.InteriorSceneBaseName) continue;

                            float redirectDistance = Vector3.Distance(__instance.transform.position, otherInstance.Config.FallbackPosition);
                            if (redirectDistance < bestRedirectDistance)
                            {
                                bestRedirectDistance = redirectDistance;
                                matchedInstance = otherInstance;
                                isEntering = true;
                            }
                        }
                        if (matchedInstance != null) break;

                        // No instance matched -> block it, so the original scene is not loaded.
                        matchedInstance = instance;
                        break;
                    }
                }
            }

            // A shell door was expected but nothing matched: door triggers can be root objects on the map, so they are matched to the instance by proximity to FallbackPosition; the m_SceneToLoad match is mandatory.
            if (matchedInstance == null)
            {
                float bestDistance = float.MaxValue;
                foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
                {
                    // Measured to the nearer half of the building, since a parked clone's exit doors are nowhere near FallbackPosition.
                    float distToFallback = instance.DistanceFrom(__instance.transform.position);
                    if (distToFallback < 30f && distToFallback < bestDistance)
                    {
                        bool canEnter = __instance.m_SceneToLoad == instance.Config.InteriorSceneBaseName;
                        bool canExit = instance.MasterInterior != null && __instance.transform.IsChildOf(instance.MasterInterior.transform);

                        // At least one must hold, otherwise this door is not this instance's.
                        if (!canEnter && !canExit) continue;

                        bestDistance = distToFallback;
                        matchedInstance = instance;
                        isEntering = canEnter;
                        isExiting = !canEnter && canExit;
                    }
                }
            }

            // A sprawling interior's far entrances (the mine concentrator's doors lie up to 130 m
            // from its clone): the region's only clone of that scene takes them.
            if (matchedInstance == null)
            {
                SeamlessInteriorInstance only = null;
                int count = 0;
                string doorRegion = SeamlessInteriorsMod.RealSceneName(__instance.gameObject.scene);
                foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
                {
                    if (instance.MasterInterior == null || !IsRegionScene(doorRegion, instance.Config.ExteriorSceneName)) continue;
                    if (__instance.m_SceneToLoad != instance.Config.InteriorSceneBaseName) continue;
                    only = instance;
                    count++;
                }
                if (count == 1)
                {
                    matchedInstance = only;
                    isEntering = true;
                }
            }

            if (matchedInstance == null)
            {
                // Transitioning into an original (unmodded) interior: save the clone data first so none of it is lost; the save functions open a clone scene only for a borderline candidate.
                SceneScan.Begin();
                try
                {
                    SeamlessInteriorsMod.SaveAllPlaceablePositions();
                    SeamlessInteriorsMod.SaveAllContainerData();
                    if (SeamlessInteriorsMod.s_DebugBounds)
                        ModLogger.Info("[PORTAL-SAVE] Placeable positions and container data were saved before the transition into the original interior.");
                }
                catch (System.Exception exception)
                {
                    ModLogger.Warning($"[PORTAL-SAVE] Error: {exception.Message}");
                }
                finally
                {
                    SceneScan.End();
                }

                return true;
            }

            // Matched but not built yet: the original scene must not load; the building is built behind a black screen and the door used again.
            if (!SeamlessInteriorsMod.IsBuiltAndReadyForPlay(matchedInstance))
            {
                BuildThenUseDoor(matchedInstance, __instance);
                return false;
            }

            if (SeamlessInteriorsMod.s_DebugBounds)
            {
                ModLogger.Info($"[DEBUG-PORTAL] Door: {__instance.gameObject.name} | Instance: {matchedInstance.Config.ResolvedInstanceId} | targetScene={__instance.m_SceneToLoad}");
            }

            // Through black first, when asked for: this call only starts the fade, and the door
            // is used again, for real, once the screen is black. See DeferDoorForFade.
            if (DeferDoorForFade(__instance)) return false;

            // Tells the visibility watchdog to stand back for a moment.
            SeamlessInteriorsMod.NotifyPortalUsed();

            // Door sound effect, as in the vanilla transition.
            SeamlessInteriorsMod.PlayDoorTransitionSound();

            if (isEntering)
            {
                EnterRoomAt(matchedInstance, () => GetDoorEntryPosition(matchedInstance, __instance), spawnPosition => FacingIntoRoom(matchedInstance, spawnPosition, GameManager.GetPlayerTransform().rotation), "entered by the door");
                return false;
            }

            if (isExiting)
            {
                LeaveRoomTo(matchedInstance, ResolveExitPoint(matchedInstance, __instance), GameManager.GetPlayerTransform().rotation, "exited by the door");
                return false;
            }

            return true;
        }

        // Everything the door does on the way in once the building is chosen; the spawn point is asked for after the player counts as inside.
        internal static void EnterRoomAt(SeamlessInteriorInstance instance, System.Func<Vector3> spawnAfterInside, System.Func<Vector3, Quaternion> facingAt, string reason)
        {
            // A shell left in a switched-off variant group would stay up around the player.
            SeamlessInteriorsMod.RevalidateExteriorShellAtDoor(instance);

            // Last chance to fill the building: content is normally restored by the prefetch, but a teleport or a save loaded on the doorstep skips it, so this call blocks until the room is real.
            long perf = SeamlessInteriorsMod.PerfProbe.Begin();
            SeamlessInteriorsMod.EnsureHydratedNow(instance, reason);
            SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.PortalHydrate, perf);

            if (instance.MasterInterior != null)
            {
                // Timed apart: SetActive is Unity walking the hierarchy and cannot be
                // avoided, the renderer sweep is this mod's own and might be.
                perf = SeamlessInteriorsMod.PerfProbe.Begin();
                instance.MasterInterior.SetActive(true);
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.PortalActivate, perf);

                // Force every structural renderer on (they can get lost across an
                // activate/deactivate cycle).
                perf = SeamlessInteriorsMod.PerfProbe.Begin();
                SeamlessInteriorsMod.ShowCloneRenderers(instance);
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.PortalForceRenderers, perf);

                // Renderers forced on means colliders must be too, otherwise items are
                // visible but non-interactive (Interactivity.cs).
                perf = SeamlessInteriorsMod.PerfProbe.Begin();
                SeamlessInteriorsMod.RestoreInteriorItemColliders(instance);
                SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.PortalColliders, perf);
            }
            if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(false);

            // SUB-INTERIOR FIX: if the entered instance has no shell (a sub-interior),
            // also close the parent instance's shell and MasterInterior.
            if (instance.ExteriorShell == null)
            {
                foreach (var parentInstance in SeamlessInteriorsMod.ActiveInteriors.Values)
                {
                    if (parentInstance.Config.SubInteriorLinks == null) continue;
                    foreach (var link in parentInstance.Config.SubInteriorLinks)
                    {
                        if (link.TargetInstanceId == instance.Config.ResolvedInstanceId)
                        {
                            if (parentInstance.ExteriorShell != null) parentInstance.ExteriorShell.SetActive(false);
                            SeamlessInteriorsMod.HideInteriorCompletely(parentInstance);
                            break;
                        }
                    }
                }
            }

            // Hiding outside-world objects: applied once, after ALL activity changes
            // are done, and independently of order.
            perf = SeamlessInteriorsMod.PerfProbe.Begin();
            SeamlessInteriorsMod.SyncExternalHiddenObjects();
            SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.PortalHideSync, perf);

            perf = SeamlessInteriorsMod.PerfProbe.Begin();
            SeamlessInteriorsMod.SetInteriorItemsVisible(instance, true);
            SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.PortalItemsVisible, perf);

            perf = SeamlessInteriorsMod.PerfProbe.Begin();
            SeamlessInteriorsMod.SetAudioOcclusion(true);
            SeamlessInteriorsMod.MarkPlayerInside(instance, reason);

            Vector3 spawnPosition = SnapToGround(spawnAfterInside());
            GameManager.GetPlayerManagerComponent().TeleportPlayer(spawnPosition, facingAt(spawnPosition));
            SeamlessInteriorsMod.LeaveRegionIndoorSpacesNotAt(spawnPosition);
            SeamlessInteriorsMod.PerfProbe.End(SeamlessInteriorsMod.PerfProbe.Section.PortalMarkInside, perf);

            // After the teleport the player is already in the building: apply the particle killers on the spot, since the watchdog stands back after NotifyPortalUsed.
            SeamlessInteriorsMod.ApplyParticleKillers(instance, true);

            // A parked room is switched over in this frame, not the next: the stand-in eye and the fog, snow and snow planes that key on it are otherwise set by the next OnUpdate, one frame late.
            SeamlessInteriorsMod.TickParkedCullEye();
            SeamlessInteriorsMod.TickParkedRoomFog(GameManager.GetMainCamera());

            // Its small objects were culled from 80 m away; they appear now, not faded in.
            SeamlessInteriorsMod.ArriveWithoutCrossFade(instance);
            SeamlessInteriorsMod.LightDoorFrameForArrival(instance, true);

        }

        // Everything the door does on the way out, ending with the player at the given point outside.
        internal static void LeaveRoomTo(SeamlessInteriorInstance instance, Vector3 spawnPosition, Quaternion facing, string reason)
        {
            // Order matters: close the building first (hide the items, deactivate MasterInterior, bring the shell back); teleporting before that lets the still-active clone colliders fling the player upwards.
            SeamlessInteriorsMod.ExitInteriorState(instance, reason, true);

            // Ground is resolved and the teleport performed LAST, so the outside
            // world's ground is the reference.
            spawnPosition = SnapToGround(spawnPosition);
            GameManager.GetPlayerManagerComponent().TeleportPlayer(spawnPosition, facing);
            SeamlessInteriorsMod.LeaveRegionIndoorSpacesNotAt(spawnPosition);

            SeamlessInteriorsMod.ApplyParticleKillers(instance, false);

            // And switched back in this frame on the way out, so the first frames outside do not keep the room's state (the fog pass off).
            SeamlessInteriorsMod.TickParkedCullEye();
            SeamlessInteriorsMod.TickParkedRoomFog(GameManager.GetMainCamera());
            SeamlessInteriorsMod.TickParkedSnowEmitters();
            SeamlessInteriorsMod.TickParkedSnowPlanes();
            SeamlessInteriorsMod.LightDoorFrameForArrival(instance, false);
        }

        // Arriving indoors, the player faces into the room: the direction is from the room door to the landing spot; with no door within reach the facing is left as it was.
        private const float ENTRY_FACING_DOOR_REACH = 3f;

        private static Quaternion FacingIntoRoom(SeamlessInteriorInstance instance, Vector3 spawnPos, Quaternion asWas)
        {
            if (instance == null || instance.MasterInterior == null) return asWas;
            Vector3 best = Vector3.zero; float bestSquaredDistance = ENTRY_FACING_DOOR_REACH * ENTRY_FACING_DOOR_REACH;
            foreach (var door in instance.MasterInterior.GetComponentsInChildren<LoadScene>(true))
            {
                if (door == null) continue;
                Vector3 away = spawnPos - door.transform.position;
                away.y = 0f;
                float squaredDistance = away.sqrMagnitude;
                if (squaredDistance < bestSquaredDistance && squaredDistance > 0.01f) { bestSquaredDistance = squaredDistance; best = away; }
            }
            if (best == Vector3.zero) return asWas;
            return Quaternion.LookRotation(best.normalized, Vector3.up);
        }

        // Resolves the interior spawn point for the door that was used.
        private static Vector3 GetDoorEntryPosition(SeamlessInteriorInstance instance, LoadScene door)
        {
            Vector3 clickedDoorPosition = door.transform.position;

            if (instance.Config.DoorSpawnPoints != null && instance.Config.DoorSpawnPoints.Count > 0)
            {
                DoorSpawnPoint closestDoor = null;
                float minimumDistance = float.MaxValue;

                foreach (var dsp in instance.Config.DoorSpawnPoints)
                {
                    // The name check was dropped entirely, since the clicked trigger's name usually differs from the prefab name; matching is on XZ distance only.
                    float distance = Vector2.Distance(new Vector2(clickedDoorPosition.x, clickedDoorPosition.z), new Vector2(dsp.DoorTransformPosition.x, dsp.DoorTransformPosition.z));

                    if (distance < minimumDistance)
                    {
                        minimumDistance = distance;
                        closestDoor = dsp;
                    }
                }

                // A wide 15m tolerance: it will certainly find the nearest door.
                if (closestDoor != null && minimumDistance < 15.0f)
                {
                    if (SeamlessInteriorsMod.s_DebugBounds)
                        ModLogger.Info($"[DEBUG-DOOR] ENTRY OK - clicked object: {door.gameObject.name}, matched door: {closestDoor.DoorName}, distance: {minimumDistance}");

                    // The config coordinates are carried to the parked room, since they were authored against a clone standing on its shell; positions read from objects in the clone have already moved with it.
                    return SeamlessInteriorsMod.ParkedInteriorPoint(instance, closestDoor.EntryPosition);
                }
            }

            // Fallback
            if (instance.Config.EntrySpawnPosition != Vector3.zero) return SeamlessInteriorsMod.ParkedInteriorPoint(instance, instance.Config.EntrySpawnPosition);

            // No hand-measured point (generated configs): the clone's copy of the vanilla
            // spawn point this door names, e.g. "CoastalHouseAEnterPoint".
            if (instance.MasterInterior != null)
            {
                Transform enter = FindNamedNearest(instance.MasterInterior.transform, door.m_ExitPointName, clickedDoorPosition);
                if (enter != null) return enter.position;
            }

            Transform spawnPoint = door.transform.Find("SpawnPoint");
            return spawnPoint != null ? spawnPoint.position : door.transform.position;
        }

        // The outdoor point a clone door lets the player out at, before it is snapped to the ground.
        // Also asked by the save (SafeSavePositionPatch), so a save made in a parked room stands there.
        internal static Vector3 ResolveExitPoint(SeamlessInteriorInstance instance, LoadScene door)
        {
            Vector3 spawnPosition = GetDoorExitPosition(instance, door, out bool vanillaExitPoint);

            // Dynamic elevation correction: if the author raised ExitPosition by hand instead of using YOffset, the spawn point would hang in the air; the game's own exit points are already on the ground.
            if (!vanillaExitPoint && instance.ExteriorShell != null && instance.MasterInterior != null)
            {
                float yDelta = instance.MasterInterior.transform.position.y - instance.ExteriorShell.transform.position.y;

                if (Mathf.Abs(yDelta) > 1.0f)
                {
                    float distToHigh = Mathf.Abs(spawnPosition.y - instance.MasterInterior.transform.position.y);
                    float distToLow = Mathf.Abs(spawnPosition.y - instance.ExteriorShell.transform.position.y);

                    // Closer to the raised clone scene (MasterInterior) means that lift (yDelta) is baked into spawnPos, so it is subtracted to reach the shell's ground level.
                    if (distToHigh < distToLow)
                    {
                        spawnPosition.y -= yDelta;
                        if (SeamlessInteriorsMod.s_DebugBounds)
                            ModLogger.Info($"[PORTAL-FIX] The exit Y axis was corrected automatically. Height removed: {yDelta}");
                    }
                }
            }
            return spawnPosition;
        }

        // Is this clone door a way out into the region (not into another interior)?
        internal static bool IsDoorToRegion(LoadScene door)
        {
            return door != null && LeadsToARegion(door.m_SceneToLoad);
        }

        // Resolves the outdoor spawn point for the door that was used.
        // vanillaPoint: the position is the game's own exit point, already on the outside ground.
        private static Vector3 GetDoorExitPosition(SeamlessInteriorInstance instance, LoadScene door, out bool vanillaPoint)
        {
            vanillaPoint = false;
            Vector3 clickedDoorPosition = door.transform.position;

            if (instance.Config.DoorSpawnPoints != null && instance.Config.DoorSpawnPoints.Count > 0)
            {
                DoorSpawnPoint closestDoor = null;
                float minimumDistance = float.MaxValue;

                foreach (var dsp in instance.Config.DoorSpawnPoints)
                {
                    // When exiting, the player is inside, so the clicked door is compared against the interior 'EntryPosition' (moved along with the parked clone), not the outdoor 'DoorTransformPosition'.
                    Vector3 entryPosition = SeamlessInteriorsMod.ParkedInteriorPoint(instance, dsp.EntryPosition);
                    float distance = Vector2.Distance(new Vector2(clickedDoorPosition.x, clickedDoorPosition.z), new Vector2(entryPosition.x, entryPosition.z));

                    if (distance < minimumDistance)
                    {
                        minimumDistance = distance;
                        closestDoor = dsp;
                    }
                }

                if (closestDoor != null && minimumDistance < 15.0f)
                {
                    if (SeamlessInteriorsMod.s_DebugBounds)
                        ModLogger.Info($"[DEBUG-DOOR] EXIT OK - clicked object: {door.gameObject.name}, matched door: {closestDoor.DoorName}, distance: {minimumDistance}");

                    return closestDoor.ExitPosition;
                }
            }

            // Fallback
            if (instance.Config.ExitSpawnPosition != Vector3.zero) return instance.Config.ExitSpawnPosition;

            // No hand-measured point (generated configs): the vanilla exit point this clone door
            // names, e.g. "CoastalHouseAExitPoint" - a child of the shell or of its variant group.
            if (instance.ExteriorShell != null)
            {
                Transform search = instance.ExteriorShell.transform;
                for (int level = 0; level < 3 && search != null; level++, search = search.parent)
                {
                    Transform exit = FindNamedNearest(search, door.m_ExitPointName, clickedDoorPosition);
                    if (exit == null) continue;
                    vanillaPoint = true;
                    return OnTheGround(instance, exit.position);
                }
            }

            // Entrances outside the shell keep their exit point elsewhere in the region (and in its sub-scenes, such as MiningRegion_SANDBOX); a whole-scene search, once per exit.
            if (!string.IsNullOrEmpty(door.m_ExitPointName))
            {
                // Measured from where the door stands outdoors: a parked clone's door is ParkOffset up.
                Vector3 outdoorDoorPosition = clickedDoorPosition - instance.Config.ParkOffset;
                Transform best = null;
                float bestDistance = 30f * 30f;
                for (int sceneIndex = 0; sceneIndex < UnityEngine.SceneManagement.SceneManager.sceneCount; sceneIndex++)
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(sceneIndex);
                    if (!scene.isLoaded || !IsRegionScene(SeamlessInteriorsMod.RealSceneName(scene), instance.Config.ExteriorSceneName)) continue;
                    foreach (GameObject root in SeamlessInteriorsMod.RealRootObjects(scene))
                    {
                        if (root == null || (instance.MasterInterior != null && root == instance.MasterInterior)) continue;
                        Transform transform = FindNamedNearest(root.transform, door.m_ExitPointName, outdoorDoorPosition);
                        if (transform == null) continue;
                        float squaredDistance = (transform.position - outdoorDoorPosition).sqrMagnitude;
                        if (squaredDistance < bestDistance) { bestDistance = squaredDistance; best = transform; }
                    }
                }
                if (best != null)
                {
                    vanillaPoint = true;
                    return OnTheGround(instance, best.position);
                }
            }

            Transform spawnPoint = door.transform.Find("SpawnPoint");
            Vector3 fallbackPosition = spawnPoint != null ? spawnPoint.position : door.transform.position;
            // On the way out the door lives in the clone scene, so it is raised on Y.
            // Subtract YOffset to spawn at the outside world's door level.
            fallbackPosition.y -= instance.Config.YOffset;
            // Same reason, for a clone that is parked away from its shell: this position
            // came off an object inside it, and the target is outdoors.
            fallbackPosition -= instance.Config.ParkOffset;
            return fallbackPosition;
        }

        // A vanilla exit point set on the ground below it (Orca store 0.6-1.2 m, warehouse back door 3 m). The shell is
        // switched on for the ray, or the Riken's deck point dropped to the ground under the ship (issue #8).
        private static Vector3 OnTheGround(SeamlessInteriorInstance instance, Vector3 point)
        {
            GameObject shell = instance?.ExteriorShell;
            bool shellWasOff = shell != null && !shell.activeSelf;
            RaycastHit[] hits;
            try
            {
                if (shellWasOff) { shell.SetActive(true); Physics.SyncTransforms(); }
                hits = Physics.RaycastAll(point + Vector3.up * 0.5f, Vector3.down, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            }
            finally { if (shellWasOff) shell.SetActive(false); }
            float best = float.MaxValue;
            Vector3 result = point;
            foreach (var hit in hits)
            {
                if (hit.collider == null || hit.distance >= best) continue;
                if (SeamlessInteriorsMod.IsUnderAnyMasterInteriorPublic(hit.collider.transform)) continue;
                best = hit.distance;
                result = hit.point + Vector3.up * 0.05f;
            }
            return result;
        }

        // The building whose door the player last left through into a scene SI does not clone.
        private static string s_LeftThroughInstance;
        private static string s_LeftThroughRegionPoint;

        // The region spawn point of the clone's way out nearest a door, so a load into the region lands by the building.
        // Remembered so the way back from there returns into this clone.
        private static void NoteLeftThrough(SeamlessInteriorInstance instance, LoadScene door)
        {
            s_LeftThroughInstance = instance.Config.ResolvedInstanceId;
            s_LeftThroughRegionPoint = NearestRegionExitPoint(instance, door.transform.position);
            if (!string.IsNullOrEmpty(s_LeftThroughRegionPoint)) PlayerPrefs.SetString("SI_RegionPoint_" + s_LeftThroughInstance, s_LeftThroughRegionPoint);
        }

        // A LoadingZone (the concentrator's conveyor crawl) loads its partner door's scene without PerformInteraction.
        internal static void OnLoadingZone(LoadScene door)
        {
            if (door == null || string.IsNullOrEmpty(door.m_SceneToLoad)) return;
            var instance = SeamlessInteriorsMod.FindInstanceOwning(door.transform);
            // Marked only where the game should load the scene: marked always, the Riken's hull zones sent its
            // doors in and out to the game, loading the original ship or the region again.
            if (instance == null) { if (TryRedirectIntoClone(door)) MarkDecided(door); return; }
            if (!LeadsToARegion(door.m_SceneToLoad) && door.m_SceneToLoad != instance.Config.InteriorSceneBaseName
                && (instance.Config.DoorSpawnPoints == null || instance.Config.DoorSpawnPoints.Count == 0)
                && instance.Config.ExitSpawnPosition == Vector3.zero)
            {
                MarkDecided(door);
                NoteLeftThrough(instance, door);
            }
        }

        private static string NearestRegionExitPoint(SeamlessInteriorInstance instance, Vector3 near)
        {
            string best = null; float bestDistance = float.MaxValue;
            foreach (var loadScene in instance.MasterInterior.GetComponentsInChildren<LoadScene>(true))
            {
                if (loadScene == null || !LeadsToARegion(loadScene.m_SceneToLoad) || string.IsNullOrEmpty(loadScene.m_ExitPointName)) continue;
                float distanceToDoor = Vector3.Distance(loadScene.transform.position, near);
                if (distanceToDoor < bestDistance) { bestDistance = distanceToDoor; best = loadScene.m_ExitPointName; }
            }
            return best;
        }

        // In a scene of its own (the mine), a door back to a cloned building's interior scene loads the
        // building's region instead; SI then puts the player at that door's enter point inside the clone.
        internal static bool TryRedirectIntoClone(LoadScene door)
        {
            string target = door.m_SceneToLoad;
            if (string.IsNullOrEmpty(target) || LeadsToARegion(target)) return false;

            string here = SeamlessInteriorsMod.RealSceneName(door.gameObject.scene);
            // only from an interior scene: a region (or its _SANDBOX part) keeps its own doors
            if (string.IsNullOrEmpty(here) || LeadsToARegion(here.Split('_')[0])) return false;
            InteriorConfig pick = null;
            int candidates = 0;
            foreach (var config in SeamlessInteriorsMod.SupportedInteriors)
            {
                if (config.InteriorSceneBaseName != target || IsRegionScene(here, config.ExteriorSceneName)) continue;
                candidates++;
                // the building the player came from wins when several share the interior
                if (pick == null || config.ResolvedInstanceId == s_LeftThroughInstance) pick = config;
            }
            if (pick == null || (candidates > 1 && pick.ResolvedInstanceId != s_LeftThroughInstance)) return false;

            SeamlessInteriorsMod.s_PendingArrivalInstance = pick.ResolvedInstanceId;
            SeamlessInteriorsMod.s_PendingArrivalPoint = door.m_ExitPointName;
            door.m_SceneToLoad = pick.ExteriorSceneName;
            // the interior's point does not exist in the region: the game would drop the player under the map
            // after a load in the mine the door is unknown: the point remembered from the last time through
            string regionPoint = pick.ResolvedInstanceId == s_LeftThroughInstance ? s_LeftThroughRegionPoint : null;
            if (string.IsNullOrEmpty(regionPoint)) regionPoint = PlayerPrefs.GetString("SI_RegionPoint_" + pick.ResolvedInstanceId, "");
            if (!string.IsNullOrEmpty(regionPoint)) door.m_ExitPointName = regionPoint;
            ModLogger.Info($"[RETURN] The door '{here}' -> '{target}' was pointed at region {pick.ExteriorSceneName}, arriving at: {pick.ResolvedInstanceId} / {SeamlessInteriorsMod.s_PendingArrivalPoint}, region point {door.m_ExitPointName}");
            return true;
        }

        // A shared interior's exit names whichever region it was built for (TrailerB's says LakeRegion
        // wherever it stands), so any region counts; MiningRegionMine or HouseBasementC do not.
        private static bool LeadsToARegion(string scene)
        {
            return !string.IsNullOrEmpty(scene)
                && (scene.EndsWith("Region", System.StringComparison.Ordinal) || scene.Contains("Zone"));
        }

        // The region scene or one of its sub-scenes (MiningRegion_SANDBOX, AshCanyonRegion_EastRidge...).
        private static bool IsRegionScene(string sceneName, string region)
        {
            return !string.IsNullOrEmpty(sceneName) && !string.IsNullOrEmpty(region)
                && (sceneName == region || sceneName.StartsWith(region + "_", System.StringComparison.Ordinal));
        }

        // The transform with this exact name under root (inactive ones too) nearest to near; null if none.
        private static Transform FindNamedNearest(Transform root, string name, Vector3 near)
        {
            if (root == null || string.IsNullOrEmpty(name)) return null;

            Transform best = null;
            float bestDistance = float.MaxValue;
            foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (transform == null || transform.name != name) continue;
                float squaredDistance = (transform.position - near).sqrMagnitude;
                if (squaredDistance < bestDistance) { bestDistance = squaredDistance; best = transform; }
            }
            return best;
        }

        private const float SNAP_LIFT = 0f;

        internal static Vector3 SnapToGround(Vector3 pos)
        {
            Vector3 rayOrigin = pos + Vector3.up * 0.5f;
            float maximumDrop = 2.5f;

            RaycastHit[] hits = Physics.RaycastAll(rayOrigin, Vector3.down, maximumDrop + 0.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            RaycastHit? bestHit = null;
            float bestDistance = float.MaxValue;

            // Nearest non-trigger surface that is not the player themselves.
            foreach (var hit in hits)
            {
                if (hit.collider == null) continue;
                if (hit.collider.isTrigger) continue;
                if (hit.collider.transform.root.name.Contains("CHARACTER_FPSPlayer")) continue;

                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    bestHit = hit;
                }
            }

            // The landing is exactly on the surface with no margin: a margin of centimetres made the player visibly drop on arrival, and zero never read below the surface.
            if (bestHit.HasValue)
                return new Vector3(pos.x, bestHit.Value.point.y + SNAP_LIFT, pos.z);

            return pos;
        }

        // Through black at the door: a short fade to black, hold and fade back (0.25 s each) wherever this mod moves the player itself; the first use of the door starts the fade and the fade then uses it again with s_DoorFadeThrough set.
        private const float DOOR_FADE_OUT_SECONDS = 0.25f, DOOR_FADE_HOLD_SECONDS = 0.25f, DOOR_FADE_IN_SECONDS = 0.25f;
        private static bool s_DoorFadeThrough, s_DoorFadeBusy;

        private static bool DeferDoorForFade(LoadScene door)
        {
            if (s_DoorFadeThrough || !SeamlessInteriorsMod.IsDoorFadeEnabled) return false;
            if (s_DoorFadeBusy) return true;
            s_DoorFadeBusy = true;
            MelonCoroutines.Start(ThroughBlackRoutine(() =>
            {
                s_DoorFadeThrough = true;
                try { if (door != null) door.PerformInteraction(); }
                finally { s_DoorFadeThrough = false; }
            }));
            return true;
        }

        // The same fade around any move this mod makes itself; with the fade turned off the move happens at once.
        internal static void ThroughBlack(System.Action move)
        {
            if (!SeamlessInteriorsMod.IsDoorFadeEnabled) { move(); return; }
            if (s_DoorFadeBusy) return;
            s_DoorFadeBusy = true;
            MelonCoroutines.Start(ThroughBlackRoutine(move));
        }

        private static System.Collections.IEnumerator ThroughBlackRoutine(System.Action move)
        {
            bool dark = true;
            try { CameraFade.FadeOut(DOOR_FADE_OUT_SECONDS, 0f, null); }
            catch (System.Exception exception) { dark = false; ModLogger.Warning($"[DOOR-FADE] The fade to black failed, the door is used without it: {exception.Message}"); }

            float until = Time.realtimeSinceStartup + DOOR_FADE_OUT_SECONDS;
            while (dark && Time.realtimeSinceStartup < until) yield return null;

            try { move(); }
            catch (System.Exception exception) { ModLogger.Warning($"[DOOR-FADE] The door failed behind the fade: {exception.Message}"); }

            until = Time.realtimeSinceStartup + DOOR_FADE_HOLD_SECONDS;
            while (dark && Time.realtimeSinceStartup < until) yield return null;

            try { CameraFade.FadeIn(DOOR_FADE_IN_SECONDS, 0f, null); }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[DOOR-FADE] The fade back failed, the screen is cleared at once: {exception.Message}");
                try { CameraFade.FadeIn(0f, 0f, null); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[DOOR-BUILD] CameraFade.FadeIn failed", cleanupException); }
            }
            s_DoorFadeBusy = false;
        }

        // A door to a building that is not built yet: black screen with the loading text, the building is built first, then the door is used again.
        private const float DOOR_BUILD_FADE_OUT_SECONDS = 0.25f, DOOR_BUILD_FADE_IN_SECONDS = 0.5f;
        private const float DOOR_BUILD_MAXIMUM_WAIT_SECONDS = 30f, DOOR_BUILD_FIRE_WAIT_SECONDS = 3f;
        private static bool s_DoorBuildBusy;

        private static void BuildThenUseDoor(SeamlessInteriorInstance instance, LoadScene door)
        {
            if (s_DoorBuildBusy || SeamlessInteriorsMod.s_ScreenHeldBlack) return;
            if (!SeamlessInteriorsMod.RequestPriorityBuild(instance))
            {
                ModLogger.Warning($"[DOOR-BUILD] {instance.Config.ResolvedInstanceId} cannot be built now, the door stays shut.");
                return;
            }
            s_DoorBuildBusy = true;
            MelonCoroutines.Start(BuildThenUseDoorRoutine(instance, door));
        }

        private static System.Collections.IEnumerator BuildThenUseDoorRoutine(SeamlessInteriorInstance instance, LoadScene door)
        {
            string instanceId = instance.Config.ResolvedInstanceId;
            string region = SeamlessInteriorsMod.RealSceneName(door.gameObject.scene);
            float startedAt = Time.realtimeSinceStartup;
            ModLogger.Info($"[DOOR-BUILD] {instanceId} is not built yet: building it behind a black screen before the door is used.");

            try { CameraFade.FadeOut(DOOR_BUILD_FADE_OUT_SECONDS, 0f, null); }
            catch (System.Exception exception) { ModLogger.Warning($"[DOOR-BUILD] The fade to black failed: {exception.Message}"); }
            float until = Time.realtimeSinceStartup + DOOR_BUILD_FADE_OUT_SECONDS;
            while (Time.realtimeSinceStartup < until) yield return null;
            SeamlessInteriorsMod.SetDoorBuildHoldingScreen(true);

            float giveUpAt = Time.realtimeSinceStartup + DOOR_BUILD_MAXIMUM_WAIT_SECONDS;
            while (!SeamlessInteriorsMod.IsBuiltAndReadyForPlay(instance) && Time.realtimeSinceStartup < giveUpAt)
            {
                if (door == null || SeamlessInteriorsMod.RealSceneName(door.gameObject.scene) != region) break;
                yield return null;
            }

            // The saved fires are put back by the fire restore within a few polls; the room is entered after it so nothing lights up on arrival.
            float fireGiveUpAt = Time.realtimeSinceStartup + DOOR_BUILD_FIRE_WAIT_SECONDS;
            while (SeamlessInteriorsMod.IsBuiltAndReadyForPlay(instance) && !instance.FiresRestored && Time.realtimeSinceStartup < fireGiveUpAt)
                yield return null;
            yield return null;

            SeamlessInteriorsMod.SetDoorBuildHoldingScreen(false);
            s_DoorBuildBusy = false;

            // The region changed under the wait: the new region's own loading screen owns the fade.
            if (door == null || SeamlessInteriorsMod.RealSceneName(door.gameObject.scene) != region) yield break;

            bool built = SeamlessInteriorsMod.IsBuiltAndReadyForPlay(instance);
            if (built)
            {
                ModLogger.Info($"[DOOR-BUILD] {instanceId} built in {(Time.realtimeSinceStartup - startedAt) * 1000f:F0} ms, using the door.");
                s_DoorFadeThrough = true;
                try { door.PerformInteraction(); }
                catch (System.Exception exception) { ModLogger.Warning($"[DOOR-BUILD] The door failed after the build: {exception.Message}"); }
                finally { s_DoorFadeThrough = false; }
            }
            else
            {
                ModLogger.Warning($"[DOOR-BUILD] {instanceId} was not built within {DOOR_BUILD_MAXIMUM_WAIT_SECONDS:F0} seconds, the door stays shut.");
            }

            try { CameraFade.FadeIn(DOOR_BUILD_FADE_IN_SECONDS, 0f, null); }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[DOOR-BUILD] The fade back failed, the screen is cleared at once: {exception.Message}");
                try { CameraFade.FadeIn(0f, 0f, null); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[DOOR-BUILD] CameraFade.FadeIn failed", cleanupException); }
            }
        }

        private static bool? TryHandleSubInteriorLink(LoadScene door)
        {
            Vector3 doorPosition = door.transform.position;
            string sceneToLoad = door.m_SceneToLoad;

            // 1) Parent to child: the player is inside the parent instance going down; the door's m_SceneToLoad must point at the child scene and the door must be a child of the parent MasterInterior.
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (!instance.RunCompleted) continue;
                if (instance.Config.SubInteriorLinks == null || instance.Config.SubInteriorLinks.Count == 0) continue;
                if (instance.MasterInterior == null) continue;

                bool isDoorInParent = door.transform.IsChildOf(instance.MasterInterior.transform);
                if (!isDoorInParent) continue;

                foreach (var link in instance.Config.SubInteriorLinks)
                {
                    var targetInstance = FindInstance(link.TargetInstanceId);
                    if (targetInstance == null) continue;

                    // Is the door loading the child scene?
                    if (sceneToLoad != targetInstance.Config.InteriorSceneBaseName) continue;

                    // Position check (there can be several SubInteriorLinks).
                    float distance = Vector2.Distance(
                        new Vector2(doorPosition.x, doorPosition.z),
                        new Vector2(link.ParentDoorPosition.x, link.ParentDoorPosition.z));
                    if (distance > 15f) continue;

                    if (!SeamlessInteriorsMod.IsBuiltAndReadyForPlay(targetInstance))
                    {
                        BuildThenUseDoor(targetInstance, door);
                        return false;
                    }

                    if (SeamlessInteriorsMod.s_DebugBounds)
                        ModLogger.Info($"[SUB-LINK] PARENT→CHILD: {instance.Config.ResolvedInstanceId} → {link.TargetInstanceId} (door={door.gameObject.name}, m_SceneToLoad={sceneToLoad})");

                    if (DeferDoorForFade(door)) return false;

                    SeamlessInteriorsMod.NotifyPortalUsed();

                    SeamlessInteriorsMod.PlayDoorTransitionSound();

                    // Same point of no return as the ordinary entry door: the child scene
                    // (a basement, an upper floor) has to be filled before it is shown.
                    SeamlessInteriorsMod.EnsureHydratedNow(targetInstance, "sub-space transition");

                    // Activate the child and force all of its renderers on.
                    if (targetInstance.MasterInterior != null)
                    {
                        targetInstance.MasterInterior.SetActive(true);
                        SeamlessInteriorsMod.ShowCloneRenderers(targetInstance);

                        SeamlessInteriorsMod.RestoreInteriorItemColliders(targetInstance);
                    }
                    if (targetInstance.ExteriorShell != null) targetInstance.ExteriorShell.SetActive(false);

                    // Order matters: close the parent first, then show the child's items, since the parent's closing step also covers the child's items in nested buildings.
                    SeamlessInteriorsMod.HideInteriorCompletely(instance);
                    if (instance.ExteriorShell != null) instance.ExteriorShell.SetActive(false);

                    SeamlessInteriorsMod.SyncExternalHiddenObjects();

                    SeamlessInteriorsMod.SetInteriorItemsVisible(targetInstance, true);

                    // Teleport the player to the child spawn point.
                    Vector3 spawnPosition = SnapToGround(SeamlessInteriorsMod.ParkedInteriorPoint(targetInstance, link.ChildSpawnPosition));
                    GameManager.GetPlayerManagerComponent().TeleportPlayer(spawnPosition, GameManager.GetPlayerTransform().rotation);

                    SeamlessInteriorsMod.ApplyParticleKillers(instance, false);
                    SeamlessInteriorsMod.ApplyParticleKillers(targetInstance, true);

                    SeamlessInteriorsMod.SetAudioOcclusion(true);
                    SeamlessInteriorsMod.MarkPlayerInside(targetInstance, "sub-space transition");

                    return false;
                }
            }

            // 2) Child to parent: the player is inside the child going back up; the door's m_SceneToLoad must point at the parent scene (the basement's outside door points at the region and does not match).
            foreach (var parentInstance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (!parentInstance.RunCompleted) continue;
                if (parentInstance.Config.SubInteriorLinks == null || parentInstance.Config.SubInteriorLinks.Count == 0) continue;

                foreach (var link in parentInstance.Config.SubInteriorLinks)
                {
                    var childInstance = FindInstance(link.TargetInstanceId);
                    if (childInstance == null || !childInstance.RunCompleted) continue;
                    if (childInstance.MasterInterior == null) continue;

                    // Is the door loading the parent scene?
                    if (sceneToLoad != parentInstance.Config.InteriorSceneBaseName) continue;

                    // The door MUST be a child of the child MasterInterior.
                    bool isDoorInChild = door.transform.IsChildOf(childInstance.MasterInterior.transform);
                    if (!isDoorInChild) continue;

                    if (SeamlessInteriorsMod.s_DebugBounds)
                        ModLogger.Info($"[SUB-LINK] CHILD→PARENT: {link.TargetInstanceId} → {parentInstance.Config.ResolvedInstanceId} (door={door.gameObject.name}, m_SceneToLoad={sceneToLoad})");

                    if (DeferDoorForFade(door)) return false;

                    SeamlessInteriorsMod.NotifyPortalUsed();

                    SeamlessInteriorsMod.PlayDoorTransitionSound();

                    // Coming back up: the parent may never have been filled or may have been rebuilt, so make sure of it before it is shown again.
                    SeamlessInteriorsMod.EnsureHydratedNow(parentInstance, "return from sub-space");

                    // Activate the parent and force all of its renderers on.
                    if (parentInstance.MasterInterior != null)
                    {
                        parentInstance.MasterInterior.SetActive(true);
                        SeamlessInteriorsMod.ShowCloneRenderers(parentInstance);

                        SeamlessInteriorsMod.RestoreInteriorItemColliders(parentInstance);
                    }
                    if (parentInstance.ExteriorShell != null) parentInstance.ExteriorShell.SetActive(false);

                    // ORDER MATTERS: close the child FIRST, then show the parent's items
                    // (same reason as the downward transition above).
                    SeamlessInteriorsMod.HideInteriorCompletely(childInstance);
                    if (childInstance.ExteriorShell != null) childInstance.ExteriorShell.SetActive(true);

                    // Outside-world objects: the child's hide list overlaps the parent's, so the decision is made in one place based on which clones are currently open.
                    SeamlessInteriorsMod.SyncExternalHiddenObjects();

                    SeamlessInteriorsMod.SetInteriorItemsVisible(parentInstance, true);

                    // Teleport the player to the parent spawn point.
                    Vector3 spawnPosition = SnapToGround(SeamlessInteriorsMod.ParkedInteriorPoint(parentInstance, link.ParentSpawnPosition));
                    GameManager.GetPlayerManagerComponent().TeleportPlayer(spawnPosition, GameManager.GetPlayerTransform().rotation);

                    SeamlessInteriorsMod.ApplyParticleKillers(childInstance, false);
                    SeamlessInteriorsMod.ApplyParticleKillers(parentInstance, true);

                    SeamlessInteriorsMod.SetAudioOcclusion(true);
                    SeamlessInteriorsMod.MarkPlayerInside(parentInstance, "return from sub-space");

                    return false;
                }
            }

            return null; // no SubInteriorLink matched
        }

        private static SeamlessInteriorInstance FindInstance(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            SeamlessInteriorsMod.ActiveInteriors.TryGetValue(instanceId, out var instance);
            return instance;
        }
    }
}
