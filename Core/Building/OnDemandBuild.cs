using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class OnDemandBuild
    {
        // A building is built at load and during play once the player is this close (a setting); 0 builds it only at its door.
        internal const float MINIMUM_BUILD_RANGE = 0f;
        internal const float MAXIMUM_BUILD_RANGE = 500f;
        // The settings page's slider moves in steps of 10 m across the range.
        internal const int BUILD_RANGE_SLIDER_STEPS = 51;
        internal static float OnDemandBuildRange => Mathf.Clamp(SeamlessInteriorsMod.s_PrefInteriorBuildRange?.Value ?? SeamlessInteriorsMod.DEFAULT_BUILD_RANGE, MINIMUM_BUILD_RANGE, MAXIMUM_BUILD_RANGE);
        private const float ON_DEMAND_BUILD_CHECK_INTERVAL = 0.5f;
        private static float s_NextOnDemandBuildCheck;
        private const float MILLISECONDS_PER_SECOND = 1000f;

        // One building can jump the queue: the others wait for the scene load lock until it has taken it.
        private static SeamlessInteriorInstance s_PriorityBuildInstance;
        private static bool s_PriorityBuildTookLock;
        private static float s_PriorityBuildRequestedAt;

        // A building is shown on screen while it is built behind the black screen of a door.
        internal static bool s_DoorBuildHeldBlack;

        public static bool IsDoorBuildHoldingScreen => s_DoorBuildHeldBlack;

        // Builds this building before any other that has not started loading its scene; true when it is built or being built.
        public static bool RequestPriorityBuild(SeamlessInteriorInstance instance)
        {
            if (instance == null || instance.Config == null) return false;
            if (instance.InteriorPersisted) return instance.RunCompleted;
            if (instance.RunCompleted && !instance.IsCloningRoutineActive) return true;
            if (!PlayerLocation.IsExteriorSceneLoaded(instance) || VanillaView.s_Instance == null) return false;

            if (!ReferenceEquals(s_PriorityBuildInstance, instance))
            {
                s_PriorityBuildInstance = instance;
                s_PriorityBuildTookLock = false;
                s_PriorityBuildRequestedAt = Time.realtimeSinceStartup;
                ModLogger.Info($"[PRIORITY-BUILD] {instance.Config.ResolvedInstanceId} is built before the remaining buildings.");
            }

            if (!instance.IsCloningRoutineActive)
            {
                instance.BuildQueued = true;
                MelonCoroutines.Start(InteriorBuilder.Run(instance));
            }
            return true;
        }

        // Every house type of the region with a building not built yet is loaded once behind the loading screen, so a build during play
        // copies a kept template instead of loading scenes, whose arrival took one frame of 100-175 ms.
        internal static bool s_TemplatePrewarmPending;
        private static string s_PrewarmingBaseName;

        public static bool IsTemplatePrewarmPending => s_TemplatePrewarmPending;

        public static bool IsPrewarmingTemplate(string baseName)
        {
            return baseName != null && baseName == s_PrewarmingBaseName;
        }

        internal static IEnumerator PrewarmRegionTemplates(string regionSceneName)
        {
            s_TemplatePrewarmPending = true;
            LegacyImport.PrimeLegacyRegionSave(regionSceneName);
            float startedAt = Time.realtimeSinceStartup;
            int loaded = 0;
            var seen = new HashSet<string>();
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (config == null || config.ExteriorSceneName != regionSceneName) continue;
                string baseName = config.InteriorSceneBaseName;
                if (string.IsNullOrEmpty(baseName) || !seen.Add(baseName)) continue;
                if (Environment.s_PristineTemplates.TryGetValue(baseName, out GameObject existing) && existing != null) continue;
                if (!NeedsTemplate(regionSceneName, baseName)) continue;

                while (SeamlessInteriorsMod.IsLoadingInteriorScene) yield return null;
                if (!SceneRootView.RealSceneByName(regionSceneName).isLoaded) break;
                // A build of this type took the lock first and keeps its own copy.
                if (Environment.s_PristineTemplates.TryGetValue(baseName, out existing) && existing != null) continue;

                SeamlessInteriorsMod.TakeSceneLoadLock();
                s_PrewarmingBaseName = baseName;
                yield return InteriorTemplates.LoadPristineTemplate(baseName, regionSceneName);
                s_PrewarmingBaseName = null;
                SeamlessInteriorsMod.ReleaseSceneLoadLock();
                HallWindowSquaring.PrepareTemplateHallWindows(config, baseName);
                loaded++;
            }
            s_TemplatePrewarmPending = false;
            if (loaded > 0)
                ModLogger.Info($"[ON-DEMAND] {loaded} house types were prepared behind the loading screen in {(Time.realtimeSinceStartup - startedAt) * MILLISECONDS_PER_SECOND:F0} ms; buildings built later copy them.");
        }

        // A building of this type is left for later and no build of it is running to keep a copy.
        private static bool NeedsTemplate(string regionSceneName, string baseName)
        {
            bool waiting = false;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.Config.ExteriorSceneName != regionSceneName) continue;
                if (instance.Config.InteriorSceneBaseName != baseName) continue;
                if (instance.BuildQueued || instance.IsCloningRoutineActive) return false;
                if (!instance.RunCompleted && !instance.InteriorPersisted) waiting = true;
            }
            return waiting;
        }

        // The mask is emptied instead of the light being disabled, because the room's own scripts switch lights back on.
        internal static void HoldLightsOffWhileBuilding(SeamlessInteriorInstance instance)
        {
            instance.LightsHeldOffWhileBuilding.Clear();
            instance.HeldLightMasks.Clear();
            if (instance.MasterInterior == null) return;
            foreach (var light in instance.MasterInterior.GetComponentsInChildren<Light>(true))
            {
                if (light == null || light.cullingMask == 0) continue;
                instance.LightsHeldOffWhileBuilding.Add(light);
                instance.HeldLightMasks.Add(light.cullingMask);
                light.cullingMask = 0;
            }
        }

        // After the building's first visibility pass, which closes it when the player is outside.
        internal static void ReleaseLightsHeldOffWhileBuilding(SeamlessInteriorInstance instance)
        {
            var lights = instance.LightsHeldOffWhileBuilding;
            for (int index = 0; index < lights.Count && index < instance.HeldLightMasks.Count; index++)
                if (lights[index] != null && lights[index].cullingMask == 0) lights[index].cullingMask = instance.HeldLightMasks[index];
            lights.Clear();
            instance.HeldLightMasks.Clear();
        }

        // The longest frame seen while a building is built during play, reported when it is done.
        private static float s_LongestFrameWhileBuilding;

        // The nearest unbuilt building within range is built; one at a time, so a build during play costs one building's frames.
        public static void TickOnDemandBuilds(Vector3 playerPosition)
        {
            if (Environment.IsRegionBatchDone && Safehouse.IsAnyCloningActive() && Time.unscaledDeltaTime > s_LongestFrameWhileBuilding)
                s_LongestFrameWhileBuilding = Time.unscaledDeltaTime;

            if (!SeamlessInteriorsMod.IsOnDemandBuildEnabled || SeamlessInteriorsMod.s_ScreenHeldBlack || VanillaView.s_Instance == null) return;
            if (Time.time < s_NextOnDemandBuildCheck) return;
            s_NextOnDemandBuildCheck = Time.time + ON_DEMAND_BUILD_CHECK_INTERVAL;

            SeamlessInteriorInstance nearest = null;
            float nearestDistance = float.MaxValue;
            bool nearestIsAwaited = false;
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.InteriorPersisted) continue;
                if (!PlayerLocation.IsExteriorSceneLoaded(instance)) continue;
                if (instance.BuildQueued || instance.IsCloningRoutineActive) return;
                if (instance.RunCompleted) continue;

                // A building whose furniture another room waits for is built at any distance, before the others.
                bool awaited = IsBuildingTypeAwaited(instance.Config.InteriorSceneBaseName);
                if (nearestIsAwaited && !awaited) continue;
                float distance = instance.DistanceFrom(playerPosition);
                if (!awaited && distance > OnDemandBuildRange) continue;
                if (awaited == nearestIsAwaited && distance > nearestDistance) continue;
                nearestDistance = distance;
                nearestIsAwaited = awaited;
                nearest = instance;
            }
            if (nearest == null) return;

            nearest.BuildQueued = true;
            s_LongestFrameWhileBuilding = 0f;
            ModLogger.Info($"[ON-DEMAND] {nearest.Config.ResolvedInstanceId} is {nearestDistance:F0} m away, building it.");
            MelonCoroutines.Start(InteriorBuilder.Run(nearest));
        }

        // The kept template of a house type tells which furniture comes from it. A hidden record shows nothing,
        // so only furniture that should be visible calls for its building.
        private static bool IsBuildingTypeAwaited(string baseName)
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.InteriorPersisted || instance.WaitingMoves.Count == 0 || !PlayerLocation.IsExteriorSceneLoaded(instance)) continue;
                foreach (var entry in instance.WaitingMoves.Values)
                    if (entry.active && !RoomPlaceableSave.IsOfOwnHouseType(instance, entry.guid) && HouseTypeHoldsPlaceable(baseName, entry.guid)) return true;
            }
            return false;
        }

        // A built house of the type knows its guids; a template copied before its room was ever switched on has none.
        internal static bool HouseTypeHoldsPlaceable(string baseName, string guid)
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                if (instance != null && instance.Config != null && instance.Config.InteriorSceneBaseName == baseName
                    && instance.OwnPlaceableGuids.Contains(guid)) return true;
            return TemplateHoldsPlaceable(baseName, guid);
        }

        // Each template's furniture guids, read once it has them.
        internal static readonly Dictionary<string, HashSet<string>> s_TemplatePlaceableGuids = new Dictionary<string, HashSet<string>>();

        internal static bool TemplateHoldsPlaceable(string baseName, string guid)
        {
            HashSet<string> guids;
            if (!s_TemplatePlaceableGuids.TryGetValue(baseName, out guids))
            {
                GameObject template;
                if (!Environment.s_PristineTemplates.TryGetValue(baseName, out template) || template == null) return false;
                guids = new HashSet<string>();
                foreach (var placeable in template.GetComponentsInChildren<Il2CppTLD.Placement.Placeable>(true))
                    if (placeable != null && !string.IsNullOrEmpty(placeable.m_Guid)) guids.Add(placeable.m_Guid);
                if (guids.Count > 0) s_TemplatePlaceableGuids[baseName] = guids;
            }
            return guids.Contains(guid);
        }

        // A building built after the region's load batch: its share of that batch, without the region-wide environment reset the batch does.
        internal static void FinishBuildAfterLoad(SeamlessInteriorInstance instance)
        {
            Hydration.GuardedCall(() => ShellMatching.RevalidateExteriorShell(instance, "built on demand"), instance.Config.ResolvedInstanceId, "shell check after an on-demand build");
            FixPlaceableManagerSerializeInventoryPatch.PruneCloneEntries("built on demand");
            ModLogger.Info($"[ON-DEMAND] {instance.Config.ResolvedInstanceId} built; the longest frame while it was built took {s_LongestFrameWhileBuilding * MILLISECONDS_PER_SECOND:F0} ms.");
            s_LongestFrameWhileBuilding = 0f;
        }

        // Another building asked to go first and has not loaded its scene yet; a request older than the lock cap is ignored.
        internal static bool IsWaitingBehindPriorityBuild(SeamlessInteriorInstance instance)
        {
            SeamlessInteriorInstance priority = s_PriorityBuildInstance;
            if (priority == null || ReferenceEquals(priority, instance) || s_PriorityBuildTookLock) return false;
            return Time.realtimeSinceStartup - s_PriorityBuildRequestedAt <= SeamlessInteriorsMod.SCENE_LOAD_LOCK_MAXIMUM_SECONDS;
        }

        private static bool IsPriorityBuild(SeamlessInteriorInstance instance)
        {
            return instance != null && ReferenceEquals(s_PriorityBuildInstance, instance);
        }

        // A building asked for first, or one the player is already close enough to see into, is built with the short waits.
        internal static bool IsUrgentBuild(SeamlessInteriorInstance instance)
        {
            if (IsPriorityBuild(instance)) return true;
            Vector3 playerPosition;
            if (instance == null || !RegionLifecycle.TryGetPlacedPlayerPosition(out playerPosition)) return false;
            return instance.DistanceFrom(playerPosition) <= OutsideInPortals.OUTSIDE_IN_DRESSING_RANGE;
        }

        internal static void NotePriorityBuildTookLock(SeamlessInteriorInstance instance)
        {
            if (IsPriorityBuild(instance)) s_PriorityBuildTookLock = true;
        }

        internal static void FinishPriorityBuild(SeamlessInteriorInstance instance)
        {
            if (IsPriorityBuild(instance)) s_PriorityBuildInstance = null;
        }

        internal static void ResetPriorityBuild()
        {
            s_PriorityBuildInstance = null;
            s_PriorityBuildTookLock = false;
            s_DoorBuildHeldBlack = false;
            s_TemplatePrewarmPending = false;
            s_PrewarmingBaseName = null;
        }

        // Holds the loading text over a door's black screen while its building is built.
        public static void SetDoorBuildHoldingScreen(bool holding)
        {
            if (holding && !s_DoorBuildHeldBlack) LoadingScreen.ShowLoadingOverlay();
            s_DoorBuildHeldBlack = holding;
            if (!holding) LoadingScreen.HideLoadingOverlay();
        }

        public static bool IsBuiltAndReadyForPlay(SeamlessInteriorInstance instance)
        {
            return instance != null && RegionLifecycle.IsBuiltForPlay(instance);
        }
    }
}
