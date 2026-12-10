using Il2Cpp;
using MelonLoader;
using System.Collections;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class InteriorWeather
    {
        // Margin added to the real interior bounds when building the ParticleKiller trigger (3 m extra on Y, 1 m on XZ); SeamlessInteriorInstance.TRIGGER_EXPANSION is its inverse and the two change together.
        internal static readonly Vector3 TRIGGER_PADDING = new Vector3(1.0f, 3.0f, 1.0f);

        // Padding for the weather kill volumes only, separate from TRIGGER_PADDING: blowing snow gets a much bigger catch volume than falling snow, as in the base game's own indoor spaces; Bounds.Expand adds to the total size, so these are twice the per-side figure.
        private static readonly Vector3 FALLING_KILLER_PADDING = new Vector3(2.5f, 3.0f, 2.5f);
        private static readonly Vector3 BLOWING_KILLER_PADDING = new Vector3(9.4f, 3.0f, 9.4f);

        // Below this much rotation the clone is axis-aligned with the world.
        private const float KILLER_ROTATION_EPSILON_DEGREES = 0.5f;

        // Builds this clone's weather kill volumes from the prefab's own measured bounds plus padding, not the floor-plan approximation, since a short volume is a hole snow falls through.
        private static void BuildParticleKillerSlices(SeamlessInteriorInstance instance,
                                                      GameObject particleKillerGameObject,
                                                      Bounds fallbackLocalBounds)
        {
            var uniStorm = SeamlessInteriorsMod.GetCachedUniStorm();

            // Remove the old set from the game's list before the set is rebuilt, otherwise a set in force is orphaned there for good.
            if (uniStorm != null && uniStorm.m_WeatherParticleManager != null)
            {
                var inForce = uniStorm.m_WeatherParticleManager.m_AllParticleKillers;
                foreach (var particleKiller in instance.CustomKillers) inForce.Remove(particleKiller);
            }
            instance.CustomKillers.Clear();

            if (uniStorm == null || uniStorm.m_WeatherParticleManager == null) return;

            if (instance.Config != null && instance.Config.IsParked)
            {
                return;   // no killer for a parked room: see "A PARKED ROOM GETS NO KILLER" below
            }

            Bounds localBounds;
            int meshesUsed, meshesSkipped;
            if (Environment.TryComputePrefabLocalBounds(instance.MasterInterior, out localBounds,
                                            out meshesUsed, out meshesSkipped))
            {
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[KILL-BOUNDS] {instance.Config.ResolvedInstanceId}: prefab extent {localBounds.size.x:F1} x {localBounds.size.y:F1} x {localBounds.size.z:F1} from {meshesUsed} meshes ({meshesSkipped} skipped); floor-plan approximation was {fallbackLocalBounds.size.x:F1} x {fallbackLocalBounds.size.y:F1} x {fallbackLocalBounds.size.z:F1}");
            }
            else
            {
                // No meshes at all is not a case worth inventing a number for; fall back to
                // what the caller measured rather than leaving the building uncovered.
                localBounds = fallbackLocalBounds;
                ModLogger.Warning($"[KILL-BOUNDS] {instance.Config.ResolvedInstanceId}: no usable meshes, falling back to the floor-plan bounds for the kill volumes.");
            }

            // Two families with different reach, as the base game does it: falling snow and blowing snow.
            AddKillerFamily(instance, particleKillerGameObject, localBounds, FALLING_KILLER_PADDING,
                            killsFalling: true, killsBlowing: false);
            AddKillerFamily(instance, particleKillerGameObject, localBounds, BLOWING_KILLER_PADDING,
                            killsFalling: false, killsBlowing: true);
        }

        private static void AddKillerFamily(SeamlessInteriorInstance instance,
                                            GameObject particleKillerGameObject,
                                            Bounds localBounds,
                                            Vector3 padding,
                                            bool killsFalling,
                                            bool killsBlowing)
        {
            Bounds expandedBounds = localBounds;
            expandedBounds.Expand(padding);

            Transform killerTransform = particleKillerGameObject.transform;

            // Why slice at all: a killer takes a world-space AABB, so a rotated clone is covered by a grid of slices; with no rotation one killer covers the box exactly.
            bool rotated = Quaternion.Angle(killerTransform.rotation, Quaternion.identity) > KILLER_ROTATION_EPSILON_DEGREES;

            int sliceCountX = 1;
            int sliceCountZ = 1;

            if (rotated)
            {
                // Slice on both Z and X, at most 2 x 2 per family, since the game runs at most 32 killers at once.
                sliceCountZ = 2;
                sliceCountX = Mathf.Max(1, Mathf.CeilToInt(expandedBounds.size.x / expandedBounds.size.z * sliceCountZ));
                if (sliceCountX > 2) sliceCountX = 2;   // cap the slice count
            }

            float sliceZ = expandedBounds.size.z / sliceCountZ;
            float sliceX = expandedBounds.size.x / sliceCountX;
            float startZ = expandedBounds.center.z - (expandedBounds.size.z / 2f) + (sliceZ / 2f);
            float startX = expandedBounds.center.x - (expandedBounds.size.x / 2f) + (sliceX / 2f);

            for (int sliceIndexX = 0; sliceIndexX < sliceCountX; sliceIndexX++)
            {
                for (int sliceIndexZ = 0; sliceIndexZ < sliceCountZ; sliceIndexZ++)
                {
                    var pki = new Il2CppTLD.WeatherParticle.WeatherParticleManager.ParticleKillerInstance();
                    pki.m_OwnerGameObject = particleKillerGameObject;
                    pki.m_KillsFallingSnow = killsFalling;
                    pki.m_KillsBlowingSnow = killsBlowing;

                    Vector3 sliceCenter = new Vector3(startX + (sliceIndexX * sliceX), expandedBounds.center.y, startZ + (sliceIndexZ * sliceZ));
                    Vector3 sliceExtents = new Vector3(sliceX / 2f, expandedBounds.size.y / 2f, sliceZ / 2f);

                    // Killers take world-space AABBs, so transform the eight corners
                    // and take their axis-aligned envelope.
                    Vector3 minimumCorner = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 maximumCorner = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                    for (int deepIndex = 0; deepIndex < 8; deepIndex++)
                    {
                        Vector3 corner = sliceCenter + new Vector3(
                            ((deepIndex & 1) == 0) ? sliceExtents.x : -sliceExtents.x,
                            ((deepIndex & 2) == 0) ? sliceExtents.y : -sliceExtents.y,
                            ((deepIndex & 4) == 0) ? sliceExtents.z : -sliceExtents.z);

                        Vector3 worldCorner = killerTransform.TransformPoint(corner);
                        minimumCorner = Vector3.Min(minimumCorner, worldCorner);
                        maximumCorner = Vector3.Max(maximumCorner, worldCorner);
                    }

                    Bounds sliceAABB = new Bounds();
                    sliceAABB.SetMinMax(minimumCorner, maximumCorner);
                    sliceAABB.Expand(0.5f);   // small overlap so no gap forms between slices

                    pki.m_Bounds = sliceAABB;
                    instance.CustomKillers.Add(pki);
                }
            }
        }

        // A parked room gets no killer: while the player is in it the snow is born at the ground and kept in a box moved down to the window cameras, so no flake exists at the room's height; rooms left in place still get the slices.

        // Rebuilds only the particle killers for an instance whose trigger object
        // already exists (used after a reload).
        internal static void SetupWeatherParticleKillersOnly(SeamlessInteriorInstance instance, Bounds localBounds)
        {
            if (instance.MasterInterior == null) return;

            var particleKillerTransform = instance.MasterInterior.transform.Find("ParticleKiller");
            if (particleKillerTransform == null) return;

            // The kill volumes apply their own padding now, so the raw bounds go in.
            BuildParticleKillerSlices(instance, particleKillerTransform.gameObject, localBounds);
        }

        // First-time setup: creates the ParticleKiller object, its trigger volume,
        // the particle killer slices and the building's vanilla indoor space.
        internal static void SetupWeatherAndParticles(SeamlessInteriorInstance instance, Bounds localBounds)
        {
            Bounds expandedBounds = localBounds;
            expandedBounds.Expand(TRIGGER_PADDING);

            GameObject particleKillerGameObject = new GameObject("ParticleKiller");
            particleKillerGameObject.transform.SetParent(instance.MasterInterior.transform, false);
            particleKillerGameObject.transform.localPosition = Vector3.zero;
            particleKillerGameObject.transform.localRotation = Quaternion.identity;
            particleKillerGameObject.layer = LayerMask.NameToLayer("TriggerIgnoreRaycast");

            // Trigger volume covering the whole interior; also used as the safehouse
            // collider and for inside/outside tests.
            BoxCollider triggerBox = particleKillerGameObject.AddComponent<BoxCollider>();
            triggerBox.isTrigger = true;
            triggerBox.center = expandedBounds.center;
            triggerBox.size = expandedBounds.size;
            instance.InteriorTrigger = triggerBox;

            // NOT expandedBounds: the kill volumes reach much further than the trigger box
            // and apply their own padding, so they take the raw interior bounds.
            BuildParticleKillerSlices(instance, particleKillerGameObject, localBounds);

            // The box stays a plain volume: the doors, not physics, move the player in and out.
            VanillaView.CreateVanillaIndoorSpace(instance);
        }

        // Unregisters an instance's particle killer from the weather manager.
        public static void ResetWeatherParticles(SeamlessInteriorInstance instance)
        {
            if (instance.ParticleKiller != null)
            {
                var uniStorm = SeamlessInteriorsMod.GetCachedUniStorm();
                if (uniStorm != null && uniStorm.m_WeatherParticleManager != null)
                {
                    uniStorm.m_WeatherParticleManager.m_AllParticleKillers.Remove(instance.ParticleKiller);
                }
                instance.ParticleKiller = null;
            }
        }

        // ─── Wind audio loop restart ───

        public static void ForceRestartWindAudio(Il2Cpp.Wind wind, string tag)
        {
            if (wind == null) return;

            uint before = wind.m_WindLoopAudioInstance;

            // Drop the stale / dead instance.
            wind.ForceStopAudioLoop();

            // ForceStopAudioLoop may have set the flag - clear it again.
            wind.m_WindAudioForceStopped = false;
            wind.m_WindLoopAudioInstance = 0;

            // Restart and STORE THE RETURNED ID (the step the old code skipped).
            wind.m_WindLoopAudioInstance = wind.PlayProceduralWindAudio();

            ModLogger.Info($"[WIND-RESTART:{tag}] loop id {before} -> {wind.m_WindLoopAudioInstance}, forceStopped={wind.m_WindAudioForceStopped}, occl=({SeamlessInteriorsMod.DescribeAudioOcclusion()})");
        }

        public static IEnumerator RestoreWindAudioAfterLoad()
        {
            // Let Wwise and the scene settle.
            yield return new WaitForSeconds(1.5f);

            var winds = UnityEngine.Object.FindObjectsOfType<Il2Cpp.Wind>();
            if (winds == null || winds.Length == 0)
            {
                ModLogger.Info("[WIND-RESTORE] No Wind found in the scene.");
                yield break;
            }

            ModLogger.Info($"[WIND-RESTORE] {winds.Length} Wind components found, insideClone={SeamlessInteriorsMod.s_IsPlayerInsideClone}, occl=({SeamlessInteriorsMod.DescribeAudioOcclusion()})");

            // Only restart a wind loop that is actually dead; restarting a healthy loop gave a silence followed by an abrupt gust.
            foreach (var wind in winds)
            {
                if (wind == null) continue;

                if (wind.m_WindLoopAudioInstance == 0)
                {
                    ForceRestartWindAudio(wind, "after-load");
                    continue;
                }

                ModLogger.Info($"[WIND-RESTORE] The running loop was left alone, id={wind.m_WindLoopAudioInstance}.");
            }

            // Then put the loop where the player's current inside/outside state says it belongs.
            SeamlessInteriorsMod.ApplyOutdoorWindForInsideState(SeamlessInteriorsMod.s_IsPlayerInsideClone, "after-load");

            // Diagnostics: watch for the state degrading over the next 10 seconds; verbose logging only.
            if (!ModLogger.IsVerbose) yield break;

            for (int index = 0; index < 5; index++)
            {
                yield return new WaitForSeconds(2f);
                var firstWind = UnityEngine.Object.FindObjectOfType<Il2Cpp.Wind>();
                if (firstWind == null) continue;
                ModLogger.Info($"[WIND-WATCH t+{(index + 1) * 2}s] id={firstWind.m_WindLoopAudioInstance} forceStopped={firstWind.m_WindAudioForceStopped} occluded={firstWind.m_PlayerOccluded} mph={firstWind.GetSpeedMPH():F1} occl=({SeamlessInteriorsMod.DescribeAudioOcclusion()})");
            }
        }

        // ─── Wind fix-up (after Run) ───

        internal static IEnumerator FixWindAfterRun(SeamlessInteriorInstance instance)
        {
            // Give the wind system a few frames to stabilise.
            yield return new WaitForSeconds(2f);

            var wind = GameManager.GetWindComponent();
            if (wind == null) yield break;

            Transform playerTransform = GameManager.GetPlayerTransform();
            if (playerTransform == null) yield break;

            bool playerInside = SeamlessInteriorsMod.s_IsPlayerInsideClone;

            // Fallback: if the flag was wrongly left false, trust the saved state only once it is corroborated by where the player actually is.
            if (!playerInside)
            {
                string savedId = SaveData.GetSavedPlayerInsideInstanceId();
                SeamlessInteriorInstance savedInstance = null;
                if (!string.IsNullOrEmpty(savedId))
                    SeamlessInteriorsMod.ActiveInteriors.TryGetValue(savedId, out savedInstance);

                bool reallyInside = savedInstance != null
                                    && savedInstance.MasterInterior != null
                                    && savedInstance.MasterInterior.activeInHierarchy
                                    && savedInstance.IsPositionInside(playerTransform.position);

                if (reallyInside)
                {
                    playerInside = true;
                    PlayerLocation.MarkPlayerInside(savedInstance, "wind check after load");
                    SeamlessInteriorsMod.SetAudioOcclusion(true);
                    if (ModLogger.IsVerbose) ModLogger.Info($"[WIND-POST-RUN] The flag was false but the player really is inside {savedId}, corrected.");
                }
                else if (!string.IsNullOrEmpty(savedId) && ModLogger.IsVerbose)
                {
                    ModLogger.Info($"[WIND-POST-RUN] The save says '{savedId}' but the player is not there - stale save, the flag was left alone.");
                }
            }

            // Outdoors: DO NOT touch wind, the game's own system is in charge.
            if (!playerInside)
            {
                if (ModLogger.IsVerbose) ModLogger.Info("[WIND-POST-RUN] The player is outside, the wind was left alone.");
                yield break;
            }

            // Indoors: make sure a wind loop exists; which loop plays is decided in RoomSound.MakeWindLoopFollowThePlayer.
            SeamlessInteriorsMod.ApplyOutdoorWindForInsideState(true, "post-run");

            if (ModLogger.IsVerbose) ModLogger.Info($"[WIND-POST-RUN] The player is inside; the outdoor wind loop was set by the indoor rule, id={wind.m_WindLoopAudioInstance}");
        }
    }
}
