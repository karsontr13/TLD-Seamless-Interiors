using UnityEngine;

namespace SeamlessInteriors
{
    // Questions about which building, scene or owner an object belongs to.
    internal static class InteriorQueries
    {
        // Clone volume pre-filtering: shared helpers for "does this object fall inside the clone's volume" and "does answering need a ray test".

        // Which interior this scene belongs to ("CampOffice_SANDBOX" gives "CampOffice"), null when it is not one of the mod's interiors; there is deliberately no bare yes/no name test (use IsInteriorLoadedAsCloneTemplate).
        public static string GetInteriorBaseName(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return null;

            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                string baseName = config.InteriorSceneBaseName;
                if (string.IsNullOrEmpty(baseName)) continue;

                if (sceneName.Length < baseName.Length) continue;
                if (!sceneName.StartsWith(baseName, System.StringComparison.Ordinal)) continue;

                // Exact match, or one of the variant suffixes - never a different scene
                // that merely starts with the same letters.
                if (sceneName.Length == baseName.Length) return baseName;
                if (sceneName[baseName.Length] == '_') return baseName;
            }
            return null;
        }

        // Template, or the room the player is standing in? An interior scene is a template when the mod loads it additively next to a loaded region, and the real room when the active scene is the interior or no supported region is loaded.
        public static bool IsInteriorLoadedAsCloneTemplate(string sceneName)
        {
            string interiorBase = GetInteriorBaseName(sceneName);
            if (interiorBase == null) return false;

            if (!IsSupportedExteriorSceneLoaded()) return false;

            string activeBase = GetInteriorBaseName(
                VanillaView.RealSceneName(UnityEngine.SceneManagement.SceneManager.GetActiveScene()));

            return activeBase != interiorBase;
        }

        // Is a region the mod clones into currently loaded? Cached for the frame, since every placeable in a template asks as it wakes up.
        private static int s_ExteriorLoadedFrame = -1;
        private static bool s_ExteriorLoadedAnswer;

        public static bool IsSupportedExteriorSceneLoaded()
        {
            if (s_ExteriorLoadedFrame == Time.frameCount) return s_ExteriorLoadedAnswer;
            s_ExteriorLoadedFrame = Time.frameCount;
            s_ExteriorLoadedAnswer = false;

            try
            {
                int count = SceneRootView.RealSceneCount();
                for (int index = 0; index < count; index++)
                {
                    string name = VanillaView.RealSceneName(SceneRootView.RealSceneAt(index));
                    if (string.IsNullOrEmpty(name)) continue;

                    foreach (var config in InteriorCatalog.SupportedInteriors)
                    {
                        if (name == config.ExteriorSceneName) { s_ExteriorLoadedAnswer = true; return true; }
                    }
                }
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[UTILITY] Reading whether the exterior is loaded failed", exception); }

            return s_ExteriorLoadedAnswer;
        }

        public static bool TryGetWorldFilterBounds(SeamlessInteriorInstance instance, out Bounds bounds, float margin = 1.35f)
        {
            bounds = default(Bounds);
            if (instance == null || instance.InteriorTrigger == null) return false;

            Transform transform = instance.InteriorTrigger.transform;
            Vector3 worldCenter = transform.TransformPoint(instance.InteriorTrigger.center);

            // Apply the transform's scale by hand: the collider size is local.
            Vector3 lossyScale = transform.lossyScale;
            Vector3 size = instance.InteriorTrigger.size;
            Vector3 worldSize = new Vector3(
                size.x * Mathf.Abs(lossyScale.x),
                size.y * Mathf.Abs(lossyScale.y),
                size.z * Mathf.Abs(lossyScale.z)) * margin;

            bounds = new Bounds(worldCenter, worldSize);
            return true;
        }

        public static StrayVerdict ClassifyStray(SeamlessInteriorInstance instance, bool hasFilter, Bounds filter, Vector3 position, Transform candidate)
        {
            if (hasFilter && !filter.Contains(position)) return StrayVerdict.Outside;

            // A parked room hangs alone above its building: what stands in its box belongs to the room.
            if (instance.IsPositionInParkedRoom(position, 0f))
                return Spawning.BelongsToAnotherInstance(instance, candidate) ? StrayVerdict.Outside : StrayVerdict.Inside;

            // Purely geometric volume test: needs no colliders and works while the clone is off, shrunk slightly so doorway items are not swept in.
            if (!instance.IsPositionInVolume(position, -0.7f)) return StrayVerdict.Outside;

            // Passing the volume test no longer means "inside": everything the box accepts is verified with a ray by callers that batch the candidates.
            return StrayVerdict.NeedsRaycast;
        }

        public static Vector3 EnsureAboveGround(Vector3 position, SeamlessInteriorInstance instance)
        {
            if (instance.MasterInterior == null || !instance.MasterInterior.activeSelf)
                return position;

            // Start well above the position and cast downwards.
            Vector3 rayOrigin = new Vector3(position.x, position.y + 5.0f, position.z);
            float maximumDistance = 10.0f;

            int hitCount = ModServices.RayScan.Cast(rayOrigin, Vector3.down, maximumDistance,
                                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            Transform masterTransform = instance.MasterInterior.transform;
            float bestFloorY = float.MinValue;

            for (int index = 0; index < hitCount; index++)
            {
                RaycastHit hit = ModServices.RayScan.Get(index);
                Collider collider = hit.collider;
                if (collider == null || collider.isTrigger) continue;
                if (ModServices.PlayerRefs.IsPlayerRoot(collider.transform.root)) continue;

                // Only the clone scene's own floor counts.
                if (collider.transform.IsChildOf(masterTransform))
                {
                    // Highest surface that is not unreasonably far above the position.
                    if (hit.point.y > bestFloorY && hit.point.y <= position.y + 3.0f)
                    {
                        bestFloorY = hit.point.y;
                    }
                }
            }

            if (bestFloorY > float.MinValue)
            {
                // Floor found - place the player slightly above it.
                float safeY = bestFloorY + 0.15f;
                if (position.y < safeY)
                    return new Vector3(position.x, safeY, position.z);
            }

            return position;
        }

        // Name of the root the game parks every placed object under ("DesignPlaceables").
        // Read once: under IL2CPP each read of a static string property allocates.
        private static string s_PlacementRootName;

        internal static string PlacementRootName()
        {
            if (s_PlacementRootName != null) return s_PlacementRootName;

            string categoryName = null;
            try { categoryName = Il2CppTLD.Placement.PlaceableManager.CATEGORY_NAME; }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[UTILITY] Reading PlaceableManager.CATEGORY_NAME failed", exception); }

            s_PlacementRootName = string.IsNullOrEmpty(categoryName) ? "DesignPlaceables" : categoryName;
            return s_PlacementRootName;
        }

        // Is this object parked under the game's own placement root? Everything the player sets down lives there and the mod must never destroy it.
        public static bool IsUnderPlacementRoot(Transform transform)
        {
            if (transform == null) return false;

            string rootName = PlacementRootName();

            Transform current = transform;
            while (current != null)
            {
                if (current.name.IndexOf(rootName, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                current = current.parent;
            }
            return false;
        }

        public static bool IsPlayerOrInventory(Transform transform)
        {
            if (transform == null) return false;

            Transform root = transform.root;
            if (root != null)
            {
                // Player root: by cached InstanceID, without reading strings, since .name allocates under IL2CPP.
                if (ModServices.PlayerRefs.IsPlayerRoot(root)) return true;

                if (root.name.IndexOf("WorldView", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            string name = transform.name;
            if (name.IndexOf("WorldView", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("DesignPlaceable", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            // Objects moved to DontDestroyOnLoad belong to the player/UI, not the scene.
            if (transform.gameObject.scene.name == "DontDestroyOnLoad")
                return true;

            var placeable = transform.GetComponent<Il2CppTLD.Placement.Placeable>();
            if (placeable != null)
            {
                try
                {
                    var state = Il2CppTLD.Placement.PlaceableManager.GetPlacementState(placeable);
                    if (state == Il2CppTLD.Placement.PlacementState.OnPlayer)
                        return true;
                }
                catch (System.Exception exception) { ModLogger.ErrorOnce("[UTILITY] Reading a placeable's placement state failed", exception); }
            }

            return false;
        }
    }
}
