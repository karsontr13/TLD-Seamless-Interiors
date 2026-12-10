using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class GarageWindows
    {
        // Quonset garage windows: the square two-by-two windows open as a pair of casements from their outer jambs; each casement carries its half of the transom.

        private static readonly string[] GARAGE_GLASS_MODELS = { "STR_GarageWindowsGlass" };
        private const string GARAGE_FRAMES = "STR_GarageWindowsDoors_Prefab";
        // The casements' own bars are thinner than the hall's: the glass runs to the jambs here.
        private const float GARAGE_SASH_BAR = 0.03f;
        // The mullion's face is clear this far up from where the bars take their texture.
        internal const float GARAGE_BAR_SPAN = 0.4f;
        // The transom lies within this of the glass's row seam, on the room side.
        private const float GARAGE_TRANSOM_REACH = 0.07f, GARAGE_TRANSOM_DEPTH = 0.05f;
        // Its top and bottom faces run this far out past the glass; left in the frame, they showed as a thin line across an open window.
        private const float GARAGE_TRANSOM_FRONT_REACH = 0.03f;
        // How far a transom half may run past its column's outer glass edge into the jamb.
        private const float GARAGE_TRANSOM_OUTER_REACH = 0.03f;

        // Windows on one pane are told apart by their glass centre, to the centimetre.
        private const float GARAGE_KEY_STEPS_PER_METER = 100f;
        private static readonly Dictionary<(int, int, int, int), bool> s_GarageWindowKnown = new Dictionary<(int, int, int, int), bool>();

        internal static bool IsGarageWindow(InteriorWindowOpening opening)
        {
            if (!WindowSashes.IsWindowModel(opening, GARAGE_GLASS_MODELS)) return false;
            // Asked every frame from outside; the panes are measured once a window.
            Vector3 glassCenter = opening.GlassCenter;
            var key = (opening.PaneRoot.GetInstanceID(), Mathf.RoundToInt(glassCenter.x * GARAGE_KEY_STEPS_PER_METER),
                Mathf.RoundToInt(glassCenter.y * GARAGE_KEY_STEPS_PER_METER), Mathf.RoundToInt(glassCenter.z * GARAGE_KEY_STEPS_PER_METER));
            bool known;
            if (s_GarageWindowKnown.TryGetValue(key, out known)) return known;
            MeshFilter glassMeshFilter;
            Vector4 left, right;
            float seam;
            known = GaragePanes(opening, out glassMeshFilter, out left, out right, out seam);
            s_GarageWindowKnown[key] = known;
            return known;
        }

        // The hall's and the garage's windows: hinged sashes on shared glass.
        internal static bool IsHingedWindow(InteriorWindowOpening opening) { return HallWindows.IsHallWindow(opening) || IsGarageWindow(opening) || SingleCasements.IsSingleCasementWindow(opening) || SingleCasements.IsRadarUpperCasement(opening); }
        // The hinged windows that open all their glass at once.
        internal static bool OpensWhole(InteriorWindowOpening opening) { return IsGarageWindow(opening) || SingleCasements.IsSingleCasementWindow(opening); }

        // The window's two columns of glass, (left, right, bottom, top) from its centre, and the height where each
        // column's two panes meet. Only a window of four panes, two to a column, counts.
        private static bool GaragePanes(InteriorWindowOpening opening, out MeshFilter glassMeshFilter, out Vector4 left, out Vector4 right, out float seam)
        {
            left = right = Vector4.zero; seam = 0f;
            glassMeshFilter = opening.PaneRoot != null ? opening.PaneRoot.GetComponent<MeshFilter>() : null;
            if (glassMeshFilter == null || glassMeshFilter.sharedMesh == null || !glassMeshFilter.sharedMesh.isReadable) return false;
            var mesh = SlideUpSashes.OriginalGlassMesh(glassMeshFilter.sharedMesh);
            var world = WindowSashes.WorldVerts(glassMeshFilter);
            var triangles = HallWindows.SharedGlassBaseTriangles(mesh);
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float halfWidth = opening.GlassWidth * 0.5f + 0.05f, halfHeight = opening.GlassHeight * 0.5f + 0.05f;
            var rectangles = new List<Vector4>();
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
                bool own = true;
                for (int deepIndex = 0; deepIndex < 3; deepIndex++)
                {
                    Vector3 cornerOffset = world[triangles[triangleStart + deepIndex]] - glassCenter;
                    float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection);
                    if (Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) > 0.03f || Mathf.Abs(rightCoordinate) > halfWidth || Mathf.Abs(upCoordinate) > halfHeight) { own = false; break; }
                    minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                }
                if (!own) continue;
                var box = new Vector4(minimumRight, maximumRight, minimumUp, maximumUp);
                bool merged = false;
                for (int innerIndex = 0; innerIndex < rectangles.Count; innerIndex++)
                {
                    var existingRectangle = rectangles[innerIndex];
                    if (Mathf.Abs(existingRectangle.x - box.x) < 0.05f && Mathf.Abs(existingRectangle.y - box.y) < 0.05f && Mathf.Abs(existingRectangle.z - box.z) < 0.05f && Mathf.Abs(existingRectangle.w - box.w) < 0.05f)
                    { rectangles[innerIndex] = new Vector4(Mathf.Min(existingRectangle.x, box.x), Mathf.Max(existingRectangle.y, box.y), Mathf.Min(existingRectangle.z, box.z), Mathf.Max(existingRectangle.w, box.w)); merged = true; break; }
                }
                if (!merged) rectangles.Add(box);
            }
            if (rectangles.Count != 4) return false;
            var leftRectangles = new List<Vector4>(); var rightRectangles = new List<Vector4>();
            foreach (var rectangle in rectangles) ((rectangle.x + rectangle.y) * 0.5f < 0f ? leftRectangles : rightRectangles).Add(rectangle);
            if (leftRectangles.Count != 2 || rightRectangles.Count != 2) return false;
            left = new Vector4(Mathf.Min(leftRectangles[0].x, leftRectangles[1].x), Mathf.Max(leftRectangles[0].y, leftRectangles[1].y), Mathf.Min(leftRectangles[0].z, leftRectangles[1].z), Mathf.Max(leftRectangles[0].w, leftRectangles[1].w));
            right = new Vector4(Mathf.Min(rightRectangles[0].x, rightRectangles[1].x), Mathf.Max(rightRectangles[0].y, rightRectangles[1].y), Mathf.Min(rightRectangles[0].z, rightRectangles[1].z), Mathf.Max(rightRectangles[0].w, rightRectangles[1].w));
            if (left.y >= right.x) return false;
            // Each column's panes meet at one height: the lower one's top.
            seam = (Mathf.Min(leftRectangles[0].w, leftRectangles[1].w) + Mathf.Min(rightRectangles[0].w, rightRectangles[1].w)) * 0.5f;
            return true;
        }

        internal static List<WindowSash> BuildGarageSashes(InteriorWindowOpening opening, int index, out string why)
        {
            why = null;
            MeshFilter glassMeshFilter;
            Vector4 left, right;
            float seam;
            if (!GaragePanes(opening, out glassMeshFilter, out left, out right, out seam)) { why = "its four panes could not be read"; return null; }
            MeshFilter frameMeshFilter = null;
            foreach (var meshFilter in opening.PaneRoot.root.GetComponentsInChildren<MeshFilter>(true)) if (meshFilter.name == GARAGE_FRAMES) { frameMeshFilter = meshFilter; break; }
            if (frameMeshFilter == null || frameMeshFilter.sharedMesh == null || !frameMeshFilter.sharedMesh.isReadable) { why = "no readable frame"; return null; }
            // A copy of the building's frame, so the transom can be taken out of this room only.
            if (!frameMeshFilter.sharedMesh.name.EndsWith("_SI"))
            {
                var copy = Object.Instantiate(frameMeshFilter.sharedMesh);
                copy.name = frameMeshFilter.sharedMesh.name + "_SI";
                frameMeshFilter.sharedMesh = copy;
            }

            var sashes = new List<WindowSash>();
            foreach (bool onRight in new[] { false, true })
            {
                var column = onRight ? right : left;
                // Textured from the mullion's room face, low down.
                var sash = HallWindows.BuildHingedSash(opening, index, index, new List<Vector4> { column }, true, onRight, glassMeshFilter, frameMeshFilter,
                                           left.y, right.x, left.z, GARAGE_SASH_BAR);
                if (sash == null) continue;
                CarryTransomHalf(sash, opening, frameMeshFilter, column, (left.y + right.x) * 0.5f, seam);
                sashes.Add(sash);
            }
            if (sashes.Count == 0) why = "no sash could be built";
            return sashes;
        }

        // The frame's transom over this column moves onto the sash: a piece of its own on the sash, its triangles
        // left out of the frame while the sash stands.
        private static void CarryTransomHalf(WindowSash sash, InteriorWindowOpening opening, MeshFilter frameMeshFilter, Vector4 column, float windowMiddle, float seam)
        {
            // The half runs from the window's middle to just past the column's outer glass edge.
            bool leftColumn = column.y < windowMiddle;
            float halfStart = leftColumn ? column.x - GARAGE_TRANSOM_OUTER_REACH : windowMiddle;
            float halfEnd = leftColumn ? windowMiddle : column.y + GARAGE_TRANSOM_OUTER_REACH;
            var mesh = frameMeshFilter.sharedMesh;
            var world = WindowSashes.WorldVerts(frameMeshFilter);
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            Vector2[] sourceTextureCoordinates = mesh.uv;
            Vector2[] sourceSecondTextureCoordinates = mesh.uv2;
            Transform paneRoot = sash.PaneRoot;
            var renderer = frameMeshFilter.GetComponent<MeshRenderer>();
            var hidden = new Dictionary<int, HashSet<int>>();
            for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount; subMeshIndex++)
            {
                int[] triangles = FrameBaseTriangles(mesh, subMeshIndex);
                var vertices = new List<Vector3>();
                var uvs = new List<Vector2>();
                var pieceSecondTextureCoordinateList = new List<Vector2>();
                var own = new HashSet<int>();
                for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
                {
                    bool inside = true;
                    for (int deepIndex = 0; deepIndex < 3 && inside; deepIndex++)
                    {
                        Vector3 cornerOffset = world[triangles[triangleStart + deepIndex]] - glassCenter;
                        float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection), outwardCoordinate = Vector3.Dot(cornerOffset, outwardDirection);
                        inside = rightCoordinate > halfStart && rightCoordinate < halfEnd && Mathf.Abs(upCoordinate - seam) < GARAGE_TRANSOM_REACH
                              && outwardCoordinate < GARAGE_TRANSOM_FRONT_REACH && outwardCoordinate > -GARAGE_TRANSOM_DEPTH;
                    }
                    if (!inside) continue;
                    own.Add(triangleStart);
                    for (int deepIndex = 0; deepIndex < 3; deepIndex++)
                    {
                        int index = triangles[triangleStart + deepIndex];
                        vertices.Add(paneRoot.InverseTransformPoint(world[index]));
                        uvs.Add(index < sourceTextureCoordinates.Length ? sourceTextureCoordinates[index] : Vector2.zero);
                        pieceSecondTextureCoordinateList.Add(index < sourceSecondTextureCoordinates.Length ? sourceSecondTextureCoordinates[index] : Vector2.zero);
                    }
                }
                if (own.Count == 0) continue;
                hidden[subMeshIndex] = own;
                var piece = new Mesh { name = "SI_SashTransom" };
                piece.vertices = vertices.ToArray();
                piece.uv = uvs.ToArray();
                if (sourceSecondTextureCoordinates.Length > 0) piece.uv2 = pieceSecondTextureCoordinateList.ToArray();
                var order = new int[vertices.Count];
                for (int innerIndex = 0; innerIndex < order.Length; innerIndex++) order[innerIndex] = innerIndex;
                piece.triangles = order;
                piece.RecalculateNormals();
                piece.RecalculateBounds();
                var gameObject = new GameObject("SI_SashTransom");
                gameObject.layer = sash.GameObject.layer;
                gameObject.transform.SetParent(sash.GameObject.transform, false);
                gameObject.AddComponent<MeshFilter>().sharedMesh = piece;
                var pieceRenderer = gameObject.AddComponent<MeshRenderer>();
                var materials = renderer != null ? renderer.sharedMaterials : null;
                if (materials != null && subMeshIndex < materials.Length) pieceRenderer.sharedMaterial = materials[subMeshIndex];
                if (renderer != null)
                {
                    pieceRenderer.lightProbeUsage = renderer.lightProbeUsage;
                    pieceRenderer.lightmapIndex = renderer.lightmapIndex;
                    pieceRenderer.lightmapScaleOffset = renderer.lightmapScaleOffset;
                    // The sash's bars wear the transom's material: the frame's first one may be another part's.
                    if (materials != null && subMeshIndex < materials.Length) HallWindows.SetSashMaterial(sash, materials[subMeshIndex]);
                }
            }
            if (hidden.Count > 0) HideFrameTriangles(mesh, sash, hidden);
        }

        // The building's own transom becomes a piece of its own, shown while the casements are shut.
        private const float GARAGE_SHELL_TRANSOM_BAND = 0.08f, GARAGE_SHELL_TRANSOM_OUT = 0.1f;

        internal static void SplitGarageShellTransoms(SeamlessInteriorInstance instance, List<ShellAperture> apertures, List<int> roomWindows, List<InteriorWindowOpening> roomOpenings)
        {
            try
            {
                if (instance == null || instance.ExteriorShell == null) return;
                int split = 0;
                for (int apertureIndex = 0; apertureIndex < apertures.Count && apertureIndex < roomWindows.Count; apertureIndex++)
                {
                    int room = roomWindows[apertureIndex];
                    if (room < 0 || room >= roomOpenings.Count || !IsGarageWindow(roomOpenings[room])) continue;
                    var aperture = apertures[apertureIndex];
                    foreach (var meshFilter in instance.ExteriorShell.GetComponentsInChildren<MeshFilter>(true))
                    {
                        var renderer = meshFilter.GetComponent<MeshRenderer>();
                        if (meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable || renderer == null) continue;
                        if (!renderer.bounds.Contains(aperture.Center)) continue;
                        var made = meshFilter.transform.Find(HallWindowSquaring.MULLION_TOP + apertureIndex);
                        if (made != null) { HallWindowSquaring.s_HallMullionTops[HallWindowSquaring.MullionTopKey(instance, apertureIndex)] = made.gameObject; split++; break; }
                        if (SplitShellTransom(meshFilter, renderer, aperture, apertureIndex, HallWindowSquaring.MullionTopKey(instance, apertureIndex))) { split++; break; }
                    }
                }
                if (split > 0 && ModLogger.IsVerbose)
                    ModLogger.Info($"[GARAGE-WINDOW] The transom of {split} windows split off on the shell.");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[GARAGE-WINDOW] Shell", exception);
            }
        }

        private static bool SplitShellTransom(MeshFilter meshFilter, MeshRenderer renderer, ShellAperture otherAperture, int aperture, string key)
        {
            var mesh = meshFilter.sharedMesh;
            var world = WindowSashes.WorldVerts(meshFilter);
            float halfWidth = otherAperture.Width * 0.5f + 0.02f;
            var taken = new Dictionary<int, List<int>>();
            var kept = new Dictionary<int, List<int>>();
            for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount; subMeshIndex++)
            {
                int[] triangles = mesh.GetTriangles(subMeshIndex);
                var mine = new List<int>();
                var rest = new List<int>(triangles.Length);
                for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
                {
                    bool inside = true;
                    for (int deepIndex = 0; deepIndex < 3 && inside; deepIndex++)
                    {
                        Vector3 cornerOffset = world[triangles[triangleStart + deepIndex]] - otherAperture.Center;
                        float rightCoordinate = Vector3.Dot(cornerOffset, otherAperture.Right), upCoordinate = Vector3.Dot(cornerOffset, otherAperture.Up), outwardCoordinate = Vector3.Dot(cornerOffset, otherAperture.Outward);
                        inside = Mathf.Abs(rightCoordinate) < halfWidth && Mathf.Abs(upCoordinate) < GARAGE_SHELL_TRANSOM_BAND && outwardCoordinate > -0.01f && outwardCoordinate < GARAGE_SHELL_TRANSOM_OUT;
                    }
                    var targetTriangles = inside ? mine : rest;
                    targetTriangles.Add(triangles[triangleStart]); targetTriangles.Add(triangles[triangleStart + 1]); targetTriangles.Add(triangles[triangleStart + 2]);
                }
                if (mine.Count > 0) taken[subMeshIndex] = mine;
                kept[subMeshIndex] = rest;
            }
            if (taken.Count == 0) return false;

            // On a copy: the scene's mesh stays the game's.
            if (!mesh.name.EndsWith("_SI"))
            {
                var copy = Object.Instantiate(mesh);
                copy.name = mesh.name + "_SI";
                meshFilter.sharedMesh = copy;
                mesh = copy;
            }
            foreach (var pair in kept) mesh.SetTriangles(pair.Value.ToArray(), pair.Key);

            Vector3[] local = mesh.vertices;
            Vector2[] sourceTextureCoordinates = mesh.uv;
            Vector2[] sourceSecondTextureCoordinates = mesh.uv2;
            var holder = new GameObject(HallWindowSquaring.MULLION_TOP + aperture);
            holder.layer = meshFilter.gameObject.layer;
            holder.transform.SetParent(meshFilter.transform, false);
            var materials = renderer.sharedMaterials;
            foreach (var pair in taken)
            {
                var vertices = new Vector3[pair.Value.Count];
                var uvs = new Vector2[vertices.Length];
                var pieceSecondTextureCoordinates = new Vector2[vertices.Length];
                var order = new int[vertices.Length];
                for (int innerIndex = 0; innerIndex < vertices.Length; innerIndex++)
                {
                    int vertexIndex = pair.Value[innerIndex];
                    vertices[innerIndex] = local[vertexIndex];
                    if (vertexIndex < sourceTextureCoordinates.Length) uvs[innerIndex] = sourceTextureCoordinates[vertexIndex];
                    if (vertexIndex < sourceSecondTextureCoordinates.Length) pieceSecondTextureCoordinates[innerIndex] = sourceSecondTextureCoordinates[vertexIndex];
                    order[innerIndex] = innerIndex;
                }
                var piece = new Mesh { name = "SI_ShellTransom" };
                piece.vertices = vertices;
                piece.uv = uvs;
                if (sourceSecondTextureCoordinates.Length > 0) piece.uv2 = pieceSecondTextureCoordinates;
                piece.triangles = order;
                piece.RecalculateNormals();
                piece.RecalculateBounds();
                var gameObject = new GameObject("SI_ShellTransom_" + pair.Key);
                gameObject.layer = meshFilter.gameObject.layer;
                gameObject.transform.SetParent(holder.transform, false);
                gameObject.AddComponent<MeshFilter>().sharedMesh = piece;
                var pieceRenderer = gameObject.AddComponent<MeshRenderer>();
                if (pair.Key < materials.Length) pieceRenderer.sharedMaterial = materials[pair.Key];
                pieceRenderer.lightProbeUsage = renderer.lightProbeUsage;
                pieceRenderer.lightmapIndex = renderer.lightmapIndex;
                pieceRenderer.lightmapScaleOffset = renderer.lightmapScaleOffset;
            }
            HallWindowSquaring.s_HallMullionTops[key] = holder;
            return true;
        }

        // ─── FRAME TRIANGLES TAKEN BY SASHES ───
        // As the shared glass, but per submesh: the garage frame holds two.

        private static readonly Dictionary<Mesh, FrameCutRecord> s_FrameCuts = new Dictionary<Mesh, FrameCutRecord>();

        private static int[] FrameBaseTriangles(Mesh mesh, int submesh)
        {
            FrameCutRecord cut;
            if (s_FrameCuts.TryGetValue(mesh, out cut) && submesh < cut.Base.Length) return cut.Base[submesh];
            return mesh.GetTriangles(submesh);
        }

        private static void HideFrameTriangles(Mesh mesh, WindowSash sash, Dictionary<int, HashSet<int>> triangles)
        {
            FrameCutRecord cut;
            if (!s_FrameCuts.TryGetValue(mesh, out cut))
            {
                cut = new FrameCutRecord { Base = new int[mesh.subMeshCount][] };
                for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount; subMeshIndex++) cut.Base[subMeshIndex] = mesh.GetTriangles(subMeshIndex);
                s_FrameCuts[mesh] = cut;
            }
            cut.Hidden[sash] = triangles;
            ApplyFrameCut(mesh, cut);
        }

        internal static void ShowFrameTriangles(WindowSash sash)
        {
            Mesh done = null;
            foreach (var pair in s_FrameCuts)
            {
                if (!pair.Value.Hidden.Remove(sash)) continue;
                if (pair.Key != null) ApplyFrameCut(pair.Key, pair.Value);
                if (pair.Value.Hidden.Count == 0) done = pair.Key;
                break;
            }
            if (done != null) s_FrameCuts.Remove(done);
        }

        private static void ApplyFrameCut(Mesh mesh, FrameCutRecord cut)
        {
            for (int subMeshIndex = 0; subMeshIndex < cut.Base.Length; subMeshIndex++)
            {
                var kept = new List<int>(cut.Base[subMeshIndex].Length);
                for (int triangleStart = 0; triangleStart + 2 < cut.Base[subMeshIndex].Length; triangleStart += 3)
                {
                    bool hidden = false;
                    foreach (var sets in cut.Hidden.Values)
                    {
                        HashSet<int> set;
                        if (sets.TryGetValue(subMeshIndex, out set) && set.Contains(triangleStart)) { hidden = true; break; }
                    }
                    if (!hidden) { kept.Add(cut.Base[subMeshIndex][triangleStart]); kept.Add(cut.Base[subMeshIndex][triangleStart + 1]); kept.Add(cut.Base[subMeshIndex][triangleStart + 2]); }
                }
                mesh.SetTriangles(kept.ToArray(), subMeshIndex);
            }
        }
    }
}
