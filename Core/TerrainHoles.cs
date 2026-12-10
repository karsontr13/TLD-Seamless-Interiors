using UnityEngine;

namespace SeamlessInteriors
{
    // The hole cut or sunk in the terrain under a building.
    internal static class TerrainHoles
    {
        // The turned rectangles of a config: the single TerrainHoleYaw hole plus TerrainHoles.
        private static System.Collections.Generic.List<TerrainHoleRectangle> TurnedHoleRectangles(InteriorConfig config)
        {
            var list = new System.Collections.Generic.List<TerrainHoleRectangle>();
            if (config.TerrainHoleSize != Vector3.zero && config.TerrainHoleYaw.HasValue)
                list.Add(new TerrainHoleRectangle(config.TerrainHoleOffset, config.TerrainHoleSize, config.TerrainHoleYaw.Value));
            if (config.TerrainHoles != null) list.AddRange(config.TerrainHoles);
            return list;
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

            if (PlayerLocation.PlayerInteriorId == key) return true;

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
                if (!TryComputeTerrainHoleRect(terrain, instance, terrainData, ref xBase, ref yBase, ref width, ref height)) return;
            }

            int totalElements = width * height;
            System.IntPtr heights = GetHeightsNative(terrainData, xBase, yBase, width, height);
            if (heights == System.IntPtr.Zero || Il2CppInterop.Runtime.IL2CPP.il2cpp_array_length(heights) < (uint)totalElements)
                throw new System.InvalidOperationException("TerrainData.GetHeights did not return an array of the expected size");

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

                    SinkTerrainUnderBuilding(terrain, terrainData, instance, height, width, xBase, yBase, data, totalElements);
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

        // The block of the heightmap that the building's hole covers.
        private static bool TryComputeTerrainHoleRect(Terrain terrain, SeamlessInteriorInstance instance, TerrainData terrainData, ref int xBase, ref int yBase, ref int width, ref int height)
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
                    float absoluteCosine = Mathf.Abs(Mathf.Cos(yawRadians)), absoluteSine = Mathf.Abs(Mathf.Sin(yawRadians));
                    var rectangleBounds = new Bounds(rectangles[deepIndex].Offset, new Vector3(absoluteCosine * size.x + absoluteSine * size.z + cell, 1f, absoluteSine * size.x + absoluteCosine * size.z + cell));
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
                    float absoluteCosine = Mathf.Abs(Mathf.Cos(yawRadians)), absoluteSine = Mathf.Abs(Mathf.Sin(yawRadians));
                    float cell = 2f * terrainData.size.x / (terrainData.heightmapResolution - 1);   // rounding slack
                    targetBounds = new Bounds(instance.Config.TerrainHoleOffset, new Vector3(absoluteCosine * size.x + absoluteSine * size.z + cell, size.y, absoluteSine * size.x + absoluteCosine * size.z + cell));
                }
            }
            else if (customHoleTransform != null)
            {
                BoxCollider box = customHoleTransform.GetComponent<BoxCollider>();
                if (box != null) targetBounds = box.bounds;
                else targetBounds = new Bounds(customHoleTransform.position, customHoleTransform.localScale);
            }
            else return false; // unreachable: IsTerrainHoleWanted already filtered this out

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
            return true;
        }

        // Lowers the heights under the building, by its turned rectangles when it has them.
        private static unsafe void SinkTerrainUnderBuilding(Terrain terrain, TerrainData terrainData, SeamlessInteriorInstance instance, int height, int width, int xBase, int yBase, float* data, int totalElements)
        {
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
