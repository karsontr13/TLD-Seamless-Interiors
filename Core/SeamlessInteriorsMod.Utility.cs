using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Clone volume pre-filtering: shared helpers for "does this object fall inside the clone's volume" and "does answering need a ray test".

        public enum StrayVerdict
        {
            Outside = 0,
            Inside = 1,
            NeedsRaycast = 2,
        }

        public static SeamlessInteriorInstance FindInstanceOwning(Transform transform)
        {
            if (transform == null) return null;

            Transform root = transform.root;
            if (root == null) return null;

            int rootId = root.gameObject.GetInstanceID();

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null) continue;

                GameObject master = instance.MasterInterior;
                if (master == null) continue;

                if (master.GetInstanceID() == rootId) return instance;
            }

            return null;
        }

        public static bool IsUnderAnyMasterInteriorPublic(Transform transform)
        {
            if (transform == null) return false;

            foreach (var instance in ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;
                if (transform.IsChildOf(instance.MasterInterior.transform)) return true;
            }
            return false;
        }

        // Which interior this scene belongs to ("CampOffice_SANDBOX" gives "CampOffice"), null when it is not one of the mod's interiors; there is deliberately no bare yes/no name test (use IsInteriorLoadedAsCloneTemplate).
        public static string GetInteriorBaseName(string sceneName)
        {
            if (string.IsNullOrEmpty(sceneName)) return null;

            foreach (var config in SupportedInteriors)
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
                RealSceneName(UnityEngine.SceneManagement.SceneManager.GetActiveScene()));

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
                int count = RealSceneCount();
                for (int index = 0; index < count; index++)
                {
                    string name = RealSceneName(RealSceneAt(index));
                    if (string.IsNullOrEmpty(name)) continue;

                    foreach (var config in SupportedInteriors)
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
                return BelongsToAnotherInstance(instance, candidate) ? StrayVerdict.Outside : StrayVerdict.Inside;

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

            int hitCount = RayScan.Cast(rayOrigin, Vector3.down, maximumDistance,
                                        Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            Transform masterTransform = instance.MasterInterior.transform;
            float bestFloorY = float.MinValue;

            for (int index = 0; index < hitCount; index++)
            {
                RaycastHit hit = RayScan.Get(index);
                Collider collider = hit.collider;
                if (collider == null || collider.isTrigger) continue;
                if (PlayerRefs.IsPlayerRoot(collider.transform.root)) continue;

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
                if (PlayerRefs.IsPlayerRoot(root)) return true;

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

        // The turned rectangles of a config: the single TerrainHoleYaw hole plus TerrainHoles.
        private static System.Collections.Generic.List<TerrainHoleRectangle> TurnedHoleRectangles(InteriorConfig config)
        {
            var list = new System.Collections.Generic.List<TerrainHoleRectangle>();
            if (config.TerrainHoleSize != Vector3.zero && config.TerrainHoleYaw.HasValue)
                list.Add(new TerrainHoleRectangle(config.TerrainHoleOffset, config.TerrainHoleSize, config.TerrainHoleYaw.Value));
            if (config.TerrainHoles != null) list.AddRange(config.TerrainHoles);
            return list;
        }

        // Backup of the terrain heights a hole overwrote, so it can be filled back in.
        public class TerrainHoleData
        {
            public int xBase;
            public int yBase;
            public int width;
            public int height;
            public float[] originalHeights;
        }

        public static System.Collections.Generic.Dictionary<string, TerrainHoleData> TerrainHoleCache = new System.Collections.Generic.Dictionary<string, TerrainHoleData>();
        public static System.Collections.Generic.Dictionary<string, bool> IsTerrainHoleActive = new System.Collections.Generic.Dictionary<string, bool>();

        // Is a terrain hole wanted for this instance (explicitly configured)? Computed once per building and cached.
        public static System.Collections.Generic.Dictionary<string, bool> TerrainHoleEnabled = new System.Collections.Generic.Dictionary<string, bool>();

        public static bool IsTerrainHoleWanted(SeamlessInteriorInstance instance)
        {
            if (instance == null) return false;

            string key = instance.Config.ResolvedInstanceId;
            bool wanted;
            if (TerrainHoleEnabled.TryGetValue(key, out wanted))
                return wanted;

            // Option 1: explicit size in the config.
            if (instance.Config.TerrainHoleSize != Vector3.zero || (instance.Config.TerrainHoles != null && instance.Config.TerrainHoles.Count > 0))
            {
                TerrainHoleEnabled[key] = true;
                return true;
            }

            // Option 2: a dedicated "TerrainHoleBox" object inside the prefab; if MasterInterior is not ready the question is neither decided nor cached.
            if (instance.MasterInterior == null) return false;

            bool hasBox = instance.MasterInterior.transform.Find("TerrainHoleBox") != null;
            TerrainHoleEnabled[key] = hasBox;
            return hasBox;
        }

        public static bool IsTerrainHoleOpen(SeamlessInteriorInstance instance)
        {
            if (instance == null) return false;
            bool open;
            return IsTerrainHoleActive.TryGetValue(instance.Config.ResolvedInstanceId, out open) && open;
        }

        private static readonly System.Collections.Generic.Dictionary<string, float> s_TerrainHoleNextProbe =
            new System.Collections.Generic.Dictionary<string, float>();
        private static readonly System.Collections.Generic.Dictionary<string, bool> s_TerrainHoleLastProbe =
            new System.Collections.Generic.Dictionary<string, bool>();

        // Door state first; otherwise the ray-based inside test, reused for a quarter second.
        public static bool IsPlayerInsideForTerrainHole(SeamlessInteriorInstance instance, Vector3 position)
        {
            string key = instance.Config.ResolvedInstanceId;

            if (PlayerInteriorId == key) return true;

            float now = Time.time;
            float next;
            bool last;
            if (s_TerrainHoleNextProbe.TryGetValue(key, out next) && now < next
                && s_TerrainHoleLastProbe.TryGetValue(key, out last))
                return last;

            last = instance.IsPositionInside(position);
            s_TerrainHoleNextProbe[key] = now + 0.25f;
            s_TerrainHoleLastProbe[key] = last;
            return last;
        }

        // Buildings whose terrain hole could not be read or written this session, so a failure is not repeated every frame.
        private static readonly System.Collections.Generic.HashSet<string> s_TerrainHoleFailed =
            new System.Collections.Generic.HashSet<string>();

        // Digs or fills the terrain hole under a building (cached, reversible).
        public static void SetTerrainHoleState(SeamlessInteriorInstance instance, bool makeHole)
        {
            if (instance == null) return;
            string key = instance.Config.ResolvedInstanceId;
            if (s_TerrainHoleFailed.Contains(key)) return;

            try
            {
                SetTerrainHoleStateCore(instance, key, makeHole);
            }
            catch (System.Exception exception)
            {
                DisableTerrainHole(key, exception.GetType().Name + ": " + exception.Message);
            }
        }

        private static void DisableTerrainHole(string key, string reason)
        {
            s_TerrainHoleFailed.Add(key);
            ModLogger.Warning($"[TERRAIN-HOLE] {key}: the terrain height could not be read or written ({reason}). The hole in the ground for this building is switched off for the rest of this session.");
        }

        private static void SetTerrainHoleStateCore(SeamlessInteriorInstance instance, string key, bool makeHole)
        {
            bool currentState;
            if (IsTerrainHoleActive.TryGetValue(key, out currentState) && currentState == makeHole)
                return;

            // Never dug means nothing to fill back in; this check comes before Terrain.activeTerrain so never-visited buildings do not pay an interop read per frame.
            TerrainHoleData cache;
            bool hasCache = TerrainHoleCache.TryGetValue(key, out cache);
            if (!hasCache && !makeHole) return;

            // Opt-in gate: never dig for buildings with no hole configured; the fill path stays outside the gate so a dug hole can always be filled.
            if (makeHole && !IsTerrainHoleWanted(instance)) return;

            // A parked room needs no hole in the ground, and one cannot be dug in the Airfield anyway (TerrainData.GetHeights throws); filling stays allowed.
            if (makeHole && instance.Config.IsParked) return;

            Terrain terrain = Terrain.activeTerrain;
            if (terrain == null || terrain.terrainData == null) return;
            TerrainData terrainData = terrain.terrainData;

            int xBase = 0, yBase = 0, width = 0, height = 0;

            // If a backup exists (the hole was dug before) reuse exactly the same
            // heightmap rect, even if the source object is now inactive.
            if (hasCache)
            {
                xBase = cache.xBase;
                yBase = cache.yBase;
                width = cache.width;
                height = cache.height;
            }
            else
            {
                Vector3 terrainPosition = terrain.transform.position;
                Bounds targetBounds;

                // For an exact hole shape: look for a hidden "TerrainHoleBox" object
                // inside the prefab.
                Transform customHoleTransform = null;
                if (instance.MasterInterior != null)
                     customHoleTransform = instance.MasterInterior.transform.Find("TerrainHoleBox");

                var rectangles = TurnedHoleRectangles(instance.Config);
                if (rectangles.Count > 0)
                {
                    // The heightmap block read back has to cover every turned rectangle.
                    float cell = 2f * terrainData.size.x / (terrainData.heightmapResolution - 1);   // rounding slack
                    targetBounds = default;
                    for (int deepIndex = 0; deepIndex < rectangles.Count; deepIndex++)
                    {
                        Vector3 size = rectangles[deepIndex].Size;
                        float yawRadians = rectangles[deepIndex].Yaw * Mathf.Deg2Rad;
                        float absoluteCosine = Mathf.Abs(Mathf.Cos(yawRadians)), asn = Mathf.Abs(Mathf.Sin(yawRadians));
                        var rectangleBounds = new Bounds(rectangles[deepIndex].Offset, new Vector3(absoluteCosine * size.x + asn * size.z + cell, 1f, asn * size.x + absoluteCosine * size.z + cell));
                        if (deepIndex == 0) targetBounds = rectangleBounds; else targetBounds.Encapsulate(rectangleBounds);
                    }
                }
                else if (instance.Config.TerrainHoleSize != Vector3.zero)
                {
                    // Option 1: the config gives world-space values directly.
                    // TerrainHoleOffset is used as the world-space centre here.
                    targetBounds = new Bounds(instance.Config.TerrainHoleOffset, instance.Config.TerrainHoleSize);
                    if (instance.Config.TerrainHoleYaw.HasValue)
                    {
                        // The heightmap block read back has to cover the turned rectangle.
                        Vector3 size = instance.Config.TerrainHoleSize;
                        float yawRadians = instance.Config.TerrainHoleYaw.Value * Mathf.Deg2Rad;
                        float absoluteCosine = Mathf.Abs(Mathf.Cos(yawRadians)), asn = Mathf.Abs(Mathf.Sin(yawRadians));
                        float cell = 2f * terrainData.size.x / (terrainData.heightmapResolution - 1);   // rounding slack
                        targetBounds = new Bounds(instance.Config.TerrainHoleOffset, new Vector3(absoluteCosine * size.x + asn * size.z + cell, size.y, asn * size.x + absoluteCosine * size.z + cell));
                    }
                }
                else if (customHoleTransform != null)
                {
                    BoxCollider box = customHoleTransform.GetComponent<BoxCollider>();
                    if (box != null) targetBounds = box.bounds;
                    else targetBounds = new Bounds(customHoleTransform.position, customHoleTransform.localScale);
                }
                else return; // unreachable: IsTerrainHoleWanted already filtered this out

                // World bounds -> normalized terrain coords -> heightmap indices.
                float normalizedXMinimum = (targetBounds.min.x - terrainPosition.x) / terrainData.size.x;
                float normalizedZMinimum = (targetBounds.min.z - terrainPosition.z) / terrainData.size.z;
                float normalizedXMaximum = (targetBounds.max.x - terrainPosition.x) / terrainData.size.x;
                float normalizedZMaximum = (targetBounds.max.z - terrainPosition.z) / terrainData.size.z;

                xBase = Mathf.RoundToInt(normalizedXMinimum * (terrainData.heightmapResolution - 1));
                yBase = Mathf.RoundToInt(normalizedZMinimum * (terrainData.heightmapResolution - 1));

                width = Mathf.RoundToInt((normalizedXMaximum - normalizedXMinimum) * (terrainData.heightmapResolution - 1));
                height = Mathf.RoundToInt((normalizedZMaximum - normalizedZMinimum) * (terrainData.heightmapResolution - 1));

                // Keep the rect inside the heightmap.
                xBase = Mathf.Clamp(xBase, 0, terrainData.heightmapResolution - 1);
                yBase = Mathf.Clamp(yBase, 0, terrainData.heightmapResolution - 1);
                width = Mathf.Clamp(width, 1, terrainData.heightmapResolution - xBase);
                height = Mathf.Clamp(height, 1, terrainData.heightmapResolution - yBase);
            }

            int totalElements = width * height;
            System.IntPtr heights = GetHeightsNative(terrainData, xBase, yBase, width, height);
            if (heights == System.IntPtr.Zero || Il2CppInterop.Runtime.IL2CPP.il2cpp_array_length(heights) < (uint)totalElements)
                throw new System.InvalidOperationException("TerrainData.GetHeights beklenen boyutta dizi dondurmedi");

            // The IL2CPP 2D float array is written through a raw pointer, since the managed wrapper would allocate and copy per element; the +32 offset skips the array header.
            unsafe
            {
                float* data = (float*)((byte*)heights + 32);

                if (makeHole)
                {
                    // Back up the original heights once, so the hole can be undone.
                    if (!hasCache)
                    {
                        float[] backup = new float[totalElements];
                        for (int index = 0; index < totalElements; index++)
                            backup[index] = data[index];

                        var newCache = new TerrainHoleData
                        {
                            xBase = xBase, yBase = yBase, width = width, height = height, originalHeights = backup
                        };
                        TerrainHoleCache[key] = newCache;
                    }

                    // Sink by 10m rather than a very deep -30f.
                    float targetNormalizedY = Mathf.Clamp01(((terrain.transform.position.y - 10f) - terrain.transform.position.y) / terrainData.size.y);

                    var rectangles = TurnedHoleRectangles(instance.Config);
                    if (rectangles.Count > 0)
                    {
                        // Turned rectangles, each sunk just below its floor: only the samples under the building.
                        Vector3 targetPoint = terrain.transform.position;
                        int resolution = terrainData.heightmapResolution;
                        foreach (var rectangle in rectangles)
                        {
                            Vector3 center = rectangle.Offset, size = rectangle.Size;
                            float yawRad = rectangle.Yaw * Mathf.Deg2Rad, cos = Mathf.Cos(yawRad), sin = Mathf.Sin(yawRad);
                            float floorNormalized = Mathf.Clamp01((center.y - targetPoint.y) / terrainData.size.y);
                            for (int row = 0; row < height; row++)
                                for (int columnIndex = 0; columnIndex < width; columnIndex++)
                                {
                                    float deltaX = targetPoint.x + (xBase + columnIndex) / (float)(resolution - 1) * terrainData.size.x - center.x;
                                    float deltaZ = targetPoint.z + (yBase + row) / (float)(resolution - 1) * terrainData.size.z - center.z;
                                    float localX = deltaX * cos - deltaZ * sin, localZ = deltaX * sin + deltaZ * cos;
                                    if (Mathf.Abs(localX) > size.x * 0.5f || Mathf.Abs(localZ) > size.z * 0.5f) continue;
                                    int index = row * width + columnIndex;
                                    if (data[index] > floorNormalized) data[index] = floorNormalized;
                                }
                        }
                    }
                    else
                    {
                        // Only lower - never raise ground that is already below the target.
                        for (int index = 0; index < totalElements; index++)
                        {
                            if (data[index] > targetNormalizedY) data[index] = targetNormalizedY;
                        }
                    }
                }
                else
                {
                    if (hasCache)
                    {
                        float[] backup = cache.originalHeights;
                        for (int index = 0; index < totalElements; index++)
                        {
                            data[index] = backup[index];
                        }
                    }
                }
            }

            SetHeightsDelayLODNative(terrainData, xBase, yBase, heights);
            terrain.ApplyDelayedHeightmapModification();
            IsTerrainHoleActive[key] = makeHole;
        }

        // TerrainData.GetHeights / SetHeightsDelayLOD are invoked on the native methods, with the heightmap handled only as a pointer, since not every Il2CppInterop version can wrap a 2D array.
        private static System.IntPtr s_TerrainGetHeights = System.IntPtr.Zero;
        private static System.IntPtr s_TerrainSetHeightsDelayLOD = System.IntPtr.Zero;

        private static System.IntPtr ResolveTerrainDataMethod(ref System.IntPtr cached, string name, int argCount)
        {
            if (cached == System.IntPtr.Zero)
            {
                cached = Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_method_from_name(
                    Il2CppInterop.Runtime.Il2CppClassPointerStore<TerrainData>.NativeClassPtr, name, argCount);
                if (cached == System.IntPtr.Zero)
                    throw new System.InvalidOperationException("TerrainData." + name + " not found");
            }
            return cached;
        }

        private static unsafe System.IntPtr GetHeightsNative(TerrainData terrainData, int xBase, int yBase, int width, int height)
        {
            System.IntPtr method = ResolveTerrainDataMethod(ref s_TerrainGetHeights, "GetHeights", 4);
            System.IntPtr* arguments = stackalloc System.IntPtr[4];
            arguments[0] = (System.IntPtr)(&xBase);
            arguments[1] = (System.IntPtr)(&yBase);
            arguments[2] = (System.IntPtr)(&width);
            arguments[3] = (System.IntPtr)(&height);

            System.IntPtr exceptionPointer = System.IntPtr.Zero;
            System.IntPtr result = Il2CppInterop.Runtime.IL2CPP.il2cpp_runtime_invoke(method, terrainData.Pointer, (void**)arguments, ref exceptionPointer);
            Il2CppInterop.Runtime.Il2CppException.RaiseExceptionIfNecessary(exceptionPointer);
            return result;
        }

        private static unsafe void SetHeightsDelayLODNative(TerrainData terrainData, int xBase, int yBase, System.IntPtr heights)
        {
            System.IntPtr method = ResolveTerrainDataMethod(ref s_TerrainSetHeightsDelayLOD, "SetHeightsDelayLOD", 3);
            System.IntPtr* arguments = stackalloc System.IntPtr[3];
            arguments[0] = (System.IntPtr)(&xBase);
            arguments[1] = (System.IntPtr)(&yBase);
            arguments[2] = heights;

            System.IntPtr exceptionPointer = System.IntPtr.Zero;
            Il2CppInterop.Runtime.IL2CPP.il2cpp_runtime_invoke(method, terrainData.Pointer, (void**)arguments, ref exceptionPointer);
            Il2CppInterop.Runtime.Il2CppException.RaiseExceptionIfNecessary(exceptionPointer);
        }
    }
}
