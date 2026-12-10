using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class BuildingToRoomSnow
    {
        // Outdoor snow that touches a window, seen from inside: a fill piece in the building (seen by window cameras) and the drift's flattened back side in the room, built once per room, one window per frame.
        private static bool GlassSnow = true;

        internal const float GLASS_SNOW_GAP = 0.0005f;
        internal const float GLASS_SNOW_PAD_UP = 0.02f;
        internal const float GLASS_SNOW_MARGIN = 0.15f;
        internal const float GLASS_SNOW_REACH = 1.5f;
        private const float GLASS_SNOW_DRIFT_DEPTH = 0.35f;
        private const float GLASS_SNOW_DRIFT_SQUASH = 0.035f;
        // Where a drift seen from inside sits: outside the room's glass from half a millimetre to 2.5 mm, never nearer than half a millimetre to the view's start plane.
        private const float GLASS_SNOW_DRIFT_NEAREST = 0.0005f, GLASS_SNOW_DRIFT_FURTHEST = 0.0025f, GLASS_SNOW_DRIFT_BEFORE_VIEW = 0.0005f;
        internal const float GLASS_SNOW_TEXTURE_COORDINATE_PER_METRE_FALLBACK = 0.264f;
        internal const int GLASS_SNOW_GRID_X = 64, GLASS_SNOW_GRID_Y = 32, GLASS_SNOW_BUCKETS_X = 16, GLASS_SNOW_BUCKETS_Y = 8;

        private static readonly List<int> s_GlassSnowQueue = new List<int>();
        private static readonly List<GameObject> s_GlassSnowMade = new List<GameObject>();
        private static List<GlassSnowSource> s_GlassSnowSources;
        private static string s_GlassSnowFor;
        private static int s_GlassSnowFills, s_GlassSnowDrifts;

        // The building's snow meshes, read once per room: every readable mesh with a snow material
        // near the shell, outside the room, not the mod's own.
        internal static void QueueGlassSnow(SeamlessInteriorInstance instance, string instanceId)
        {
            TeardownGlassSnow();
            if (!GlassSnow || instance == null || instance.ExteriorShell == null || instance.Config == null) return;
            BuildingWindowOverride glassSnowRow;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out glassSnowRow) || !glassSnowRow.GlassSnow) return;

            s_GlassSnowSources = new List<GlassSnowSource>();
            Bounds area = new Bounds(ShellMatching.ShellPosition(instance), Vector3.zero);
            // Mesh renderers only: particle effects have bounds at the world origin while idle, which would stretch this box over half the region.
            foreach (var meshRenderer in instance.ExteriorShell.GetComponentsInChildren<MeshRenderer>(true)) area.Encapsulate(meshRenderer.bounds);
            area.Expand(8f);
            Transform room = instance.MasterInterior != null ? instance.MasterInterior.transform : null;

            // Switched-off or inactive renderers count too: what matters is where the snow is, not whether it is drawn this frame.
            foreach (var meshRenderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (meshRenderer == null || !area.Intersects(meshRenderer.bounds)) continue;
                string name = meshRenderer.gameObject.name;
                if (name.StartsWith("SeamlessInteriors_", System.StringComparison.Ordinal) || name.StartsWith("SI_", System.StringComparison.Ordinal)) continue;
                if (name.Contains("LOD1") || name.Contains("LOD2")) continue;
                if (room != null && meshRenderer.transform.IsChildOf(room)) continue;
                var filter = meshRenderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;

                Mesh mesh = filter.sharedMesh;
                Material[] materials = meshRenderer.sharedMaterials;
                Vector3[] meshVertices = mesh.vertices; Vector3[] meshNormals = mesh.normals; Vector2[] meshTextureCoordinates = mesh.uv;
                bool hasNormals = meshNormals != null && meshNormals.Length == meshVertices.Length, hasTextureCoordinates = meshTextureCoordinates != null && meshTextureCoordinates.Length == meshVertices.Length;
                Matrix4x4 localToWorld = meshRenderer.transform.localToWorldMatrix;
                for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount && subMeshIndex < materials.Length; subMeshIndex++)
                {
                    if (materials[subMeshIndex] == null || materials[subMeshIndex].name.IndexOf("Snow", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    int[] triangleIndices = mesh.GetTriangles(subMeshIndex);
                    int count = triangleIndices.Length / 3;
                    if (count == 0) continue;
                    var glassSnowSource = new GlassSnowSource
                    {
                        Material = materials[subMeshIndex],
                        FirstPoints = new Vector3[count], SecondPoints = new Vector3[count], ThirdPoints = new Vector3[count],
                        FirstNormals = new Vector3[count], SecondNormals = new Vector3[count], ThirdNormals = new Vector3[count],
                        FirstTextureCoordinates = new Vector2[count], SecondTextureCoordinates = new Vector2[count], ThirdTextureCoordinates = new Vector2[count],
                    };
                    var densities = new List<float>();
                    for (int deepIndex = 0; deepIndex < count; deepIndex++)
                    {
                        int firstIndex = triangleIndices[deepIndex * 3], secondIndex = triangleIndices[deepIndex * 3 + 1], thirdIndex = triangleIndices[deepIndex * 3 + 2];
                        glassSnowSource.FirstPoints[deepIndex] = localToWorld.MultiplyPoint3x4(meshVertices[firstIndex]); glassSnowSource.SecondPoints[deepIndex] = localToWorld.MultiplyPoint3x4(meshVertices[secondIndex]); glassSnowSource.ThirdPoints[deepIndex] = localToWorld.MultiplyPoint3x4(meshVertices[thirdIndex]);
                        glassSnowSource.FirstNormals[deepIndex] = hasNormals ? localToWorld.MultiplyVector(meshNormals[firstIndex]).normalized : Vector3.up;
                        glassSnowSource.SecondNormals[deepIndex] = hasNormals ? localToWorld.MultiplyVector(meshNormals[secondIndex]).normalized : Vector3.up;
                        glassSnowSource.ThirdNormals[deepIndex] = hasNormals ? localToWorld.MultiplyVector(meshNormals[thirdIndex]).normalized : Vector3.up;
                        if (hasTextureCoordinates)
                        {
                            glassSnowSource.FirstTextureCoordinates[deepIndex] = meshTextureCoordinates[firstIndex]; glassSnowSource.SecondTextureCoordinates[deepIndex] = meshTextureCoordinates[secondIndex]; glassSnowSource.ThirdTextureCoordinates[deepIndex] = meshTextureCoordinates[thirdIndex];
                            float edge = (glassSnowSource.SecondPoints[deepIndex] - glassSnowSource.FirstPoints[deepIndex]).magnitude;
                            if (edge > 0.05f && densities.Count < 400) densities.Add((meshTextureCoordinates[secondIndex] - meshTextureCoordinates[firstIndex]).magnitude / edge);
                        }
                    }
                    densities.Sort();
                    glassSnowSource.TextureCoordinatesPerMetre = densities.Count > 0 ? densities[densities.Count / 2] : GLASS_SNOW_TEXTURE_COORDINATE_PER_METRE_FALLBACK;
                    s_GlassSnowSources.Add(glassSnowSource);
                }
            }

            for (int index = 0; index < WindowPortals.s_WindowPortalOpenings.Count; index++) s_GlassSnowQueue.Add(index);
            FlattenRoomWindowDrifts();
            s_GlassSnowFor = instanceId;
            s_GlassSnowFills = 0; s_GlassSnowDrifts = 0;
        }

        // One window a frame, from TickWindowPortals.
        internal static void TickGlassSnow()
        {
            if (s_GlassSnowQueue.Count == 0 || s_GlassSnowSources == null) return;
            if (!GlassSnow) { TeardownGlassSnow(); return; }
            int index = s_GlassSnowQueue[s_GlassSnowQueue.Count - 1];
            s_GlassSnowQueue.RemoveAt(s_GlassSnowQueue.Count - 1);
            try { BuildGlassSnow(index); }
            catch (System.Exception exception) { ModLogger.ErrorOnce($"[GLASS-SNOW] Window {index} was skipped", exception); }

            if (s_GlassSnowQueue.Count == 0 && (s_GlassSnowFills > 0 || s_GlassSnowDrifts > 0))
                ModLogger.Info($"[GLASS-SNOW] {s_GlassSnowFor}: snow against the glass on {s_GlassSnowFills} window(s), a drift's back side on {s_GlassSnowDrifts}, of {WindowPortals.s_WindowPortalOpenings.Count}.");
        }

        internal static void TeardownGlassSnow()
        {
            for (int index = 0; index < s_GlassSnowMade.Count; index++)
                if (s_GlassSnowMade[index] != null)
                {
                    var filter = s_GlassSnowMade[index].GetComponent<MeshFilter>();
                    if (filter != null && filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
                    Object.Destroy(s_GlassSnowMade[index]);
                }
            s_GlassSnowMade.Clear();
            RestoreRoomWindowDrifts();
            s_GlassSnowQueue.Clear();
            s_GlassSnowSources = null;
            s_GlassSnowFor = null;
        }

        // The window's glass in the building: the room opening carried by the same offset its view uses.
        private static void BuildGlassSnow(int index)
        {
            if (index >= WindowPortals.s_WindowPortalOpenings.Count || index >= WindowPortals.s_WindowPortalDelta.Count) return;
            var opening = WindowPortals.s_WindowPortalOpenings[index];
            float viewStart = index < WindowPortals.s_WindowPortalViewStart.Count ? WindowPortals.s_WindowPortalViewStart[index] : WindowPortals.WINDOW_PORTAL_VIEW_STARTS_OUTSIDE_SHELL_GLASS;
            Vector3 toBuilding = WindowPortals.s_WindowPortalDelta[index] + opening.Outward * viewStart;
            Vector3 acrossAxis = opening.Right, upAxis = opening.Up, outward = opening.Outward;
            float glassWidth = opening.Width, glassHeight = opening.Height;
            Vector3 glassCorner = opening.PortalCenter + toBuilding - acrossAxis * (glassWidth * 0.5f) - upAxis * (glassHeight * 0.5f);

            var fill = new GlassSnowFill(glassCorner, acrossAxis, upAxis, outward, glassWidth, glassHeight, s_GlassSnowSources, GlassSnowDriftBuilt(glassCorner, acrossAxis, upAxis, outward, glassWidth, glassHeight));
            if (fill.Build(out Mesh fillMesh, out Material fillMaterial))
            {
                var gameObject = new GameObject("SeamlessInteriors_GlassSnowFill_" + index);
                gameObject.AddComponent<MeshFilter>().sharedMesh = fillMesh;
                var meshRenderer = gameObject.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterial = fillMaterial;
                meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                s_GlassSnowMade.Add(gameObject);
                s_GlassSnowFills++;
            }

            // Anchored to the room's glass rather than the view's start plane, and clamped to 2 mm in so it never reaches the pane's far side.
            float portalToGlass = Vector3.Dot(opening.PortalCenter - opening.GlassCenter, outward);
            Mesh driftMesh; Material driftMaterial;
            if (BuildGlassSnowDrift(glassCorner, acrossAxis, upAxis, outward, glassWidth, glassHeight, -toBuilding - outward * portalToGlass, portalToGlass, out driftMesh, out driftMaterial))
            {
                var gameObject = new GameObject("SeamlessInteriors_GlassSnowDrift_" + index);
                gameObject.AddComponent<MeshFilter>().sharedMesh = driftMesh;
                gameObject.AddComponent<MeshRenderer>().sharedMaterial = driftMaterial;
                s_GlassSnowMade.Add(gameObject);
                s_GlassSnowDrifts++;
            }
        }

        // Which snow the drift's back side takes: on this window's sill within reach outside the glass; the fill skips exactly these so the two never draw the same snow.
        internal static bool IsGlassSnowDriftTriangle(Vector3 firstPoint, Vector3 secondPoint, Vector3 thirdPoint, Vector3 glassCorner, Vector3 acrossAxis, Vector3 upAxis, Vector3 outward, float glassWidth, float glassHeight)
        {
            Vector3 centre = (firstPoint + secondPoint + thirdPoint) / 3f;
            float depth = Vector3.Dot(centre - glassCorner, outward);
            if (depth < -0.02f || depth > GLASS_SNOW_DRIFT_DEPTH) return false;
            float acrossCoordinate = Vector3.Dot(centre - glassCorner, acrossAxis), upCoordinate = Vector3.Dot(centre - glassCorner, upAxis);
            return acrossCoordinate >= -0.1f && acrossCoordinate <= glassWidth + 0.1f && upCoordinate >= -0.3f && upCoordinate <= glassHeight;
        }

        // The building's snow on this window, mirrored through the glass into the room and squashed.
        private static bool BuildGlassSnowDrift(Vector3 glassCorner, Vector3 acrossAxis, Vector3 upAxis, Vector3 outward, float glassWidth, float glassHeight, Vector3 toRoomGlass, float viewStartsOutside, out Mesh mesh, out Material material)
        {
            mesh = null; material = null;
            var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>(); var triangles = new List<int>();
            foreach (var glassSnowSource in s_GlassSnowSources)
            {
                for (int deepIndex = 0; deepIndex < glassSnowSource.FirstPoints.Length; deepIndex++)
                {
                    if (!IsGlassSnowDriftTriangle(glassSnowSource.FirstPoints[deepIndex], glassSnowSource.SecondPoints[deepIndex], glassSnowSource.ThirdPoints[deepIndex], glassCorner, acrossAxis, upAxis, outward, glassWidth, glassHeight)) continue;
                    if (material == null) material = glassSnowSource.Material;
                    if (glassSnowSource.Material != material) continue;   // one material per mesh
                    int firstVertexIndex = vertices.Count;
                    AddMirrored(glassSnowSource.FirstPoints[deepIndex], glassSnowSource.FirstNormals[deepIndex], glassSnowSource.FirstTextureCoordinates[deepIndex]); AddMirrored(glassSnowSource.SecondPoints[deepIndex], glassSnowSource.SecondNormals[deepIndex], glassSnowSource.SecondTextureCoordinates[deepIndex]); AddMirrored(glassSnowSource.ThirdPoints[deepIndex], glassSnowSource.ThirdNormals[deepIndex], glassSnowSource.ThirdTextureCoordinates[deepIndex]);
                    triangles.Add(firstVertexIndex); triangles.Add(firstVertexIndex + 2); triangles.Add(firstVertexIndex + 1);   // mirrored, so the winding turns round
                }
            }
            if (triangles.Count == 0) return false;

            mesh = new Mesh();
            mesh.vertices = vertices.ToArray(); mesh.normals = normals.ToArray(); mesh.uv = uvs.ToArray(); mesh.triangles = triangles.ToArray();
            mesh.RecalculateBounds();
            return true;

            void AddMirrored(Vector3 point, Vector3 normal, Vector2 textureCoordinate)
            {
                float depth = Vector3.Dot(point - glassCorner, outward);
                vertices.Add(point - outward * depth + outward * DriftDistanceOutside(depth, viewStartsOutside) + toRoomGlass);
                normals.Add(normal - outward * (2f * Vector3.Dot(normal, outward)));
                uvs.Add(textureCoordinate);
            }
        }

        // Where a drift point is shown, as a distance outside the room's glass: its depth squashed, starting half a millimetre out and clamped before the furthest plane and the view's start plane.
        private static float DriftDistanceOutside(float depth, float viewStartsOutside)
        {
            float furthest = Mathf.Min(GLASS_SNOW_DRIFT_FURTHEST, viewStartsOutside - GLASS_SNOW_DRIFT_BEFORE_VIEW);
            float nearest = furthest - (GLASS_SNOW_DRIFT_FURTHEST - GLASS_SNOW_DRIFT_NEAREST);
            return Mathf.Clamp(nearest + Mathf.Max(depth, 0f) * GLASS_SNOW_DRIFT_SQUASH, nearest, furthest);
        }

        // The room's own window drifts are pressed flat the same way: each gets a flattened mesh copy while the views out are up, and its own mesh back when they come down.
        private static readonly List<MeshFilter> s_FlattenedRoomDrifts = new List<MeshFilter>();
        private static readonly List<Mesh> s_FlattenedRoomDriftMeshes = new List<Mesh>();

        private static void FlattenRoomWindowDrifts()
        {
            for (int index = 0; index < WindowPortals.s_WindowPortalOpenings.Count; index++)
            {
                var opening = WindowPortals.s_WindowPortalOpenings[index];
                if (opening.PaneRoot == null) continue;
                float viewStartsOutside = Vector3.Dot(opening.PortalCenter - opening.GlassCenter, opening.Outward);
                foreach (var meshRenderer in opening.PaneRoot.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (meshRenderer == null || meshRenderer.gameObject.name.IndexOf("WindowSnow", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var filter = meshRenderer.GetComponent<MeshFilter>();
                    if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable || s_FlattenedRoomDrifts.Contains(filter)) continue;
                    Mesh original = filter.sharedMesh;
                    Mesh flat = Object.Instantiate(original);
                    Vector3[] localVertices = flat.vertices;
                    Matrix4x4 localToWorld = meshRenderer.transform.localToWorldMatrix, worldToLocal = meshRenderer.transform.worldToLocalMatrix;
                    for (int deepIndex = 0; deepIndex < localVertices.Length; deepIndex++)
                    {
                        Vector3 worldPoint = localToWorld.MultiplyPoint3x4(localVertices[deepIndex]);
                        float depth = Vector3.Dot(opening.GlassCenter - worldPoint, opening.Outward);   // into the room from the glass
                        localVertices[deepIndex] = worldToLocal.MultiplyPoint3x4(worldPoint + opening.Outward * (depth + DriftDistanceOutside(depth, viewStartsOutside)));
                    }
                    flat.vertices = localVertices;
                    flat.RecalculateBounds();
                    s_FlattenedRoomDrifts.Add(filter);
                    s_FlattenedRoomDriftMeshes.Add(original);
                    filter.sharedMesh = flat;
                }
            }
        }

        private static void RestoreRoomWindowDrifts()
        {
            for (int index = 0; index < s_FlattenedRoomDrifts.Count; index++)
            {
                var filter = s_FlattenedRoomDrifts[index];
                if (filter == null) continue;
                Mesh flat = filter.sharedMesh;
                filter.sharedMesh = s_FlattenedRoomDriftMeshes[index];
                if (flat != null && flat != s_FlattenedRoomDriftMeshes[index]) Object.Destroy(flat);
            }
            s_FlattenedRoomDrifts.Clear();
            s_FlattenedRoomDriftMeshes.Clear();
        }

        // Whether this window gets a drift's back side at all (only then does the fill leave its snow alone).
        private static bool GlassSnowDriftBuilt(Vector3 glassCorner, Vector3 acrossAxis, Vector3 upAxis, Vector3 outward, float glassWidth, float glassHeight)
        {
            foreach (var glassSnowSource in s_GlassSnowSources)
                for (int deepIndex = 0; deepIndex < glassSnowSource.FirstPoints.Length; deepIndex++)
                    if (IsGlassSnowDriftTriangle(glassSnowSource.FirstPoints[deepIndex], glassSnowSource.SecondPoints[deepIndex], glassSnowSource.ThirdPoints[deepIndex], glassCorner, acrossAxis, upAxis, outward, glassWidth, glassHeight)) return true;
            return false;
        }
    }
}
