using MelonLoader;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Public surface for other mods: answers the indoor questions that vanilla scene checks cannot, since interiors live inside the region scene.
    public static class SeamlessInteriorsApi
    {
        public const int ApiVersion = 1;

        // Raised after the player enters a building and after the player leaves one; moving between buildings raises both, exit first.
        public static event Action<string> PlayerEnteredInterior;
        public static event Action<string> PlayerExitedInterior;

        public static bool IsPlayerInsideInterior
        {
            get { return PlayerLocation.PlayerInteriorId != null; }
        }

        public static string GetPlayerInteriorId()
        {
            return PlayerLocation.PlayerInteriorId;
        }

        public static string GetPlayerInteriorSceneName()
        {
            return GetInteriorSceneName(PlayerLocation.PlayerInteriorId);
        }

        // True for an interior scene this mod loads only to copy it into a clone; mods that react to scene loads should ignore it.
        public static bool IsCloneTemplateScene(string sceneName)
        {
            try { return InteriorQueries.IsInteriorLoadedAsCloneTemplate(sceneName); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] IsCloneTemplateScene failed", exception); return false; }
        }

        // The vanilla interior scene behind an id, or null when the id is not one of this mod's
        // buildings.
        public static string GetInteriorSceneName(string interiorId)
        {
            InteriorConfig config = FindConfig(interiorId);
            return config != null ? config.InteriorSceneBaseName : null;
        }

        // The region scene the building stands in ("LakeRegion"), or null for an unknown id.
        public static string GetInteriorRegionSceneName(string interiorId)
        {
            InteriorConfig config = FindConfig(interiorId);
            return config != null ? config.ExteriorSceneName : null;
        }

        // Every building this version of the mod clones, as interior ids.
        public static string[] GetInteriorIds()
        {
            try
            {
                var ids = new List<string>();
                foreach (var config in InteriorCatalog.SupportedInteriors)
                    if (config != null && !ids.Contains(config.ResolvedInstanceId)) ids.Add(config.ResolvedInstanceId);
                return ids.ToArray();
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] GetInteriorIds failed", exception); return new string[0]; }
        }

        // False while the mod is still building the interiors of the region that just loaded; scan only after it turns true.
        public static bool AreInteriorsReady
        {
            get
            {
                try { return !Safehouse.IsAnyCloningActive() && !SeamlessInteriorsMod.s_ScreenHeldBlack; }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[API] GetInteriorIds failed", exception); return true; }
            }
        }

        // True once the building's interior exists in the world and its saved state is restored.
        public static bool IsInteriorBuilt(string interiorId)
        {
            try
            {
                SeamlessInteriorInstance instance;
                return TryGetInstance(interiorId, out instance) && OnDemandBuild.IsBuiltAndReadyForPlay(instance);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] IsInteriorBuilt failed", exception); return false; }
        }

        // Builds the building ahead of the others; false when it cannot be built now (its region is not loaded). Poll IsInteriorBuilt for the result.
        public static bool RequestInteriorBuild(string interiorId)
        {
            try
            {
                SeamlessInteriorInstance instance;
                return TryGetInstance(interiorId, out instance) && OnDemandBuild.RequestPriorityBuild(instance);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] RequestInteriorBuild failed", exception); return false; }
        }

        public static bool IsInteriorOpen(string interiorId)
        {
            try
            {
                SeamlessInteriorInstance instance;
                return TryGetInstance(interiorId, out instance)
                       && instance.MasterInterior != null
                       && instance.MasterInterior.activeInHierarchy;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] IsInteriorOpen failed", exception); return false; }
        }

        // The root every object of the building hangs under, or null before it is built.
        public static GameObject GetInteriorRoot(string interiorId)
        {
            try
            {
                SeamlessInteriorInstance instance;
                return TryGetInstance(interiorId, out instance) ? instance.MasterInterior : null;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] GetInteriorRoot failed", exception); return null; }
        }

        // The building whose volume holds this world position, or null. Where volumes overlap
        // (a farmhouse above its basement) an open building wins over a closed one.
        public static string GetInteriorIdAt(Vector3 worldPosition)
        {
            try
            {
                string closedMatch = null;
                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    // Cheapest test first: the loaded-region check is a scene lookup, so it only
                    // runs for a building whose volume actually holds the position.
                    if (!IsBuiltAndNotParked(instance)) continue;
                    if (!instance.IsPositionInVolume(worldPosition)) continue;
                    if (!PlayerLocation.IsExteriorSceneLoaded(instance)) continue;

                    if (instance.MasterInterior.activeSelf) return instance.Config.ResolvedInstanceId;
                    if (closedMatch == null) closedMatch = instance.Config.ResolvedInstanceId;
                }
                return closedMatch;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] GetInteriorIdAt failed", exception); return null; }
        }

        // The building an object belongs to (its clone, or the building it stands in); null outdoors.
        public static string GetInteriorIdOf(GameObject gameObject)
        {
            if (gameObject == null) return null;
            try
            {
                SeamlessInteriorInstance owner = ModServices.InteriorRegistry.FindInstanceOwning(gameObject.transform);
                if (owner != null) return owner.Config.ResolvedInstanceId;

                return GetInteriorIdAt(gameObject.transform.position);
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] GetInteriorIdOf failed", exception); return null; }
        }

        // Part of a building whose clone is closed right now: its Update does not run and it is
        // not in the visible world, even though managers such as FireManager may still list it.
        public static bool IsInClosedInterior(GameObject gameObject)
        {
            if (gameObject == null) return false;
            try
            {
                SeamlessInteriorInstance owner = ModServices.InteriorRegistry.FindInstanceOwning(gameObject.transform);
                return owner != null && owner.MasterInterior != null && !owner.MasterInterior.activeInHierarchy;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[API] IsInClosedInterior failed", exception); return false; }
        }

        // ─── For this assembly ───

        internal static bool TryGetInstance(string interiorId, out SeamlessInteriorInstance instance)
        {
            instance = null;
            if (string.IsNullOrEmpty(interiorId)) return false;
            return ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(interiorId, out instance) && instance != null;
        }

        // Built, and not parked in DontDestroyOnLoad for another region.
        private static bool IsBuiltAndNotParked(SeamlessInteriorInstance instance)
        {
            return instance != null && instance.RunCompleted && !instance.InteriorPersisted
                   && instance.MasterInterior != null && instance.InteriorTrigger != null;
        }

        internal static bool IsInteriorInLoadedRegion(string interiorId)
        {
            SeamlessInteriorInstance instance;
            return TryGetInstance(interiorId, out instance)
                   && !instance.InteriorPersisted
                   && PlayerLocation.IsExteriorSceneLoaded(instance);
        }

        internal static void RaisePlayerEnteredInterior(string interiorId)
        {
            Raise(PlayerEnteredInterior, interiorId, "entered");
        }

        internal static void RaisePlayerExitedInterior(string interiorId)
        {
            Raise(PlayerExitedInterior, interiorId, "exited");
        }

        private static void Raise(Action<string> handlers, string interiorId, string what)
        {
            if (handlers == null) return;

            foreach (Delegate handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<string>)handler)(interiorId);
                }
                catch (Exception exception)
                {
                    string who = handler.Method.DeclaringType != null ? handler.Method.DeclaringType.Name + "." + handler.Method.Name : handler.Method.Name;
                    ModLogger.ErrorOnce($"[API] {interiorId}: a listener to the '{what}' event threw an error ({who})", exception);
                }
            }
        }

        // SupportedInteriors never changes after startup, so the id lookup is built once.
        private static Dictionary<string, InteriorConfig> s_ConfigsById;

        private static InteriorConfig FindConfig(string interiorId)
        {
            if (string.IsNullOrEmpty(interiorId)) return null;

            if (s_ConfigsById == null)
            {
                var map = new Dictionary<string, InteriorConfig>(StringComparer.Ordinal);
                foreach (var config in InteriorCatalog.SupportedInteriors)
                {
                    if (config == null || map.ContainsKey(config.ResolvedInstanceId)) continue;
                    map.Add(config.ResolvedInstanceId, config);
                }
                s_ConfigsById = map;
            }

            InteriorConfig found;
            return s_ConfigsById.TryGetValue(interiorId, out found) ? found : null;
        }
    }
}
