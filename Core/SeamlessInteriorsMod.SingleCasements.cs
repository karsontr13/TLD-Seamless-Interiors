using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── SINGLE-PANE CASEMENTS ───
        // Owner, 2026-10-19 (Coastal House E): a square window of one pane opens as one casement, hinged on its left
        // jamb, on the window's own hold. It stands in the frame's reveal; the frame is the room's mesh around it.

        private static readonly string[] SINGLE_CASEMENT_MODELS = { "STR_GlassPaneSquare_Single" };
        private const float SINGLE_CASEMENT_BAR = 0.04f;
        // The frame is looked for this far round the glass, and this deep.
        private const float SINGLE_FRAME_REACH = 0.25f, SINGLE_FRAME_DEPTH = 0.12f;

        private static bool IsSingleCasementWindow(InteriorWindowOpening opening)
        {
            return opening.PaneRoot != null && IsWindowModel(opening, SINGLE_CASEMENT_MODELS);
        }

        private static List<WindowSash> BuildSingleCasement(InteriorWindowOpening opening, int index, out string why)
        {
            why = null;
            var glassMeshFilter = opening.PaneRoot.GetComponent<MeshFilter>();
            if (glassMeshFilter == null || glassMeshFilter.sharedMesh == null || !glassMeshFilter.sharedMesh.isReadable) { why = "no readable glass"; return null; }
            Vector4 reveal;
            var frameMeshFilter = FindRoomFrame(opening, glassMeshFilter, out reveal);
            if (frameMeshFilter == null) { why = "no frame found round the glass"; return null; }
            // The pane's mesh is the model's, worn by every such window: this one gets its own.
            if (!glassMeshFilter.sharedMesh.name.EndsWith("_SI"))
            {
                var copy = Object.Instantiate(glassMeshFilter.sharedMesh);
                copy.name = glassMeshFilter.sharedMesh.name + "_SI";
                glassMeshFilter.sharedMesh = copy;
            }
            // Textured from the frame's casing beside the left jamb.
            var sash = BuildHingedSash(opening, index, index, new List<Vector4> { reveal }, true, false, glassMeshFilter, frameMeshFilter,
                                       reveal.x - 0.06f, reveal.y, reveal.z, SINGLE_CASEMENT_BAR);
            if (sash == null) { why = "no sash could be built"; return null; }
            return new List<WindowSash> { sash };
        }

        // ─── RADAR STATION ───
        // Owner, 2026-10-19: the tall narrow windows' upper pane swings in from its left jamb; the small one under the
        // transom stays. The room's glass and frames are not readable: copies are read back from the GPU.

        private static readonly string[] RADAR_GLASS_MODELS = { "STR_RadarStation_InteriorWindowGlass" };
        private const string RADAR_FRAMES = "STR_RadarStation_InteriorMetalFrames";
        // The casing's front runs the window's height: the bars take it whole from near its bottom, without repeating.
        private const float RADAR_BAR_SPAN = 1.2f;

        // The tall narrow ones only, by their glass's proportions.
        private static bool IsRadarUpperCasement(InteriorWindowOpening opening)
        {
            return opening.PaneRoot != null && IsWindowModel(opening, RADAR_GLASS_MODELS) && opening.GlassHeight > opening.GlassWidth * 1.8f;
        }

        private static List<WindowSash> BuildRadarCasement(InteriorWindowOpening opening, int index, out string why)
        {
            why = null;
            var glassMeshFilter = opening.PaneRoot.GetComponent<MeshFilter>();
            MeshFilter frameMeshFilter = null;
            foreach (var meshFilter in opening.PaneRoot.root.GetComponentsInChildren<MeshFilter>(true)) if (meshFilter.name == RADAR_FRAMES) { frameMeshFilter = meshFilter; break; }
            if (glassMeshFilter == null || frameMeshFilter == null || !MakeReadable(glassMeshFilter) || !MakeReadable(frameMeshFilter)) { why = "glass or frame could not be read"; return null; }

            // The glass's two panes, stacked: the upper one, inside the frame's reveal and above the transom.
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float halfWidth = opening.GlassWidth * 0.5f, halfHeight = opening.GlassHeight * 0.5f;
            var glassWorld = WorldVerts(glassMeshFilter);
            int[] glassTris = SharedGlassBaseTriangles(OriginalGlassMesh(glassMeshFilter.sharedMesh));
            float seam = float.MaxValue, minimumRight = float.MaxValue, maximumRight = float.MinValue, maximumUp = float.MinValue;
            for (int triangleStart = 0; triangleStart + 2 < glassTris.Length; triangleStart += 3)
            {
                float triangleMinimumUp = float.MaxValue, triangleMaximumUp = float.MinValue, triangleMinimumRight = float.MaxValue, triangleMaximumRight = float.MinValue;
                bool own = true;
                for (int deepIndex = 0; deepIndex < 3 && own; deepIndex++)
                {
                    Vector3 cornerOffset = glassWorld[glassTris[triangleStart + deepIndex]] - glassCenter;
                    float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection);
                    own = Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) < 0.03f && Mathf.Abs(rightCoordinate) < halfWidth + 0.05f && Mathf.Abs(upCoordinate) < halfHeight + 0.05f;
                    triangleMinimumRight = Mathf.Min(triangleMinimumRight, rightCoordinate); triangleMaximumRight = Mathf.Max(triangleMaximumRight, rightCoordinate); triangleMinimumUp = Mathf.Min(triangleMinimumUp, upCoordinate); triangleMaximumUp = Mathf.Max(triangleMaximumUp, upCoordinate);
                }
                if (!own) continue;
                minimumRight = Mathf.Min(minimumRight, triangleMinimumRight); maximumRight = Mathf.Max(maximumRight, triangleMaximumRight); maximumUp = Mathf.Max(maximumUp, triangleMaximumUp);
                // The upper pane's triangles reach the top; their lowest point is the seam.
                if (triangleMaximumUp > halfHeight * 0.5f) seam = Mathf.Min(seam, triangleMinimumUp);
            }
            if (seam == float.MaxValue || seam < -halfHeight * 0.9f) { why = "its panes could not be read"; return null; }

            Vector4 reveal;
            if (FindRoomFrame(opening, glassMeshFilter, out reveal) != frameMeshFilter) reveal = new Vector4(minimumRight, maximumRight, seam, maximumUp);
            // The transom's top: the frame's highest point just round the seam.
            float transomTop = seam;
            foreach (var framePoint in WorldVerts(frameMeshFilter))
            {
                Vector3 cornerOffset = framePoint - glassCenter;
                float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection), outwardCoordinate = Vector3.Dot(cornerOffset, outwardDirection);
                if (Mathf.Abs(rightCoordinate) < halfWidth * 0.8f && Mathf.Abs(upCoordinate - seam) < 0.06f && outwardCoordinate > -0.06f && outwardCoordinate < 0.03f) transomTop = Mathf.Max(transomTop, upCoordinate);
            }
            var pane = new Vector4(Mathf.Max(minimumRight, reveal.x), Mathf.Min(maximumRight, reveal.y), transomTop, Mathf.Min(maximumUp, reveal.w));
            // Textured from the casing's flat front 9 cm out from the jamb: nearer, its chamfer streaked the bars.
            var sash = BuildHingedSash(opening, index, index, new List<Vector4> { pane }, true, false, glassMeshFilter, frameMeshFilter,
                                       pane.x - 0.11f, pane.y, -halfHeight, SINGLE_CASEMENT_BAR, RADAR_BAR_SPAN);
            if (sash == null) { why = "no sash could be built"; return null; }
            // The bars wear the frame's own material round this window, not its first one.
            var material = FrameMaterialNear(frameMeshFilter, glassCenter, rightDirection, upDirection, outwardDirection, halfWidth, halfHeight);
            if (material != null) SetSashMaterial(sash, material);
            return new List<WindowSash> { sash };
        }

        // A mesh read back from the GPU in place of one the game keeps unreadable (the room's own, shared by its windows).
        private static bool MakeReadable(MeshFilter meshFilter)
        {
            if (meshFilter.sharedMesh == null) return false;
            if (meshFilter.sharedMesh.isReadable) return true;
            var renderer = meshFilter.GetComponent<MeshRenderer>();
            var copy = ReadableCopyFromGpu(meshFilter.sharedMesh, renderer != null ? renderer.sharedMaterials.Length : 1);
            if (copy == null) return false;
            meshFilter.sharedMesh = copy;
            return true;
        }

        // The material of the submesh with the most triangles round the window.
        private static Material FrameMaterialNear(MeshFilter frameMeshFilter, Vector3 center, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection, float halfWidth, float halfHeight)
        {
            var renderer = frameMeshFilter.GetComponent<MeshRenderer>();
            if (renderer == null) return null;
            var materials = renderer.sharedMaterials;
            var world = WorldVerts(frameMeshFilter);
            int best = -1, bestCount = 0;
            for (int subMeshIndex = 0; subMeshIndex < frameMeshFilter.sharedMesh.subMeshCount && subMeshIndex < materials.Length; subMeshIndex++)
            {
                int count = 0;
                foreach (int index in frameMeshFilter.sharedMesh.GetTriangles(subMeshIndex))
                {
                    Vector3 cornerOffset = world[index] - center;
                    if (Mathf.Abs(Vector3.Dot(cornerOffset, rightDirection)) < halfWidth + 0.15f && Mathf.Abs(Vector3.Dot(cornerOffset, upDirection)) < halfHeight + 0.15f && Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) < 0.15f) count++;
                }
                if (count > bestCount) { bestCount = count; best = subMeshIndex; }
            }
            return best >= 0 ? materials[best] : null;
        }

        // The room's mesh with the most points round the glass, and its reveal: (left, right, bottom, top) from the
        // glass's centre, the innermost frame edges past the glass's middle on each side.
        private static MeshFilter FindRoomFrame(InteriorWindowOpening opening, MeshFilter glassMeshFilter, out Vector4 reveal)
        {
            reveal = Vector4.zero;
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float halfWidth = opening.GlassWidth * 0.5f, halfHeight = opening.GlassHeight * 0.5f;
            MeshFilter best = null;
            int bestCount = 0;
            Vector4 bestReveal = Vector4.zero;
            foreach (var meshFilter in opening.PaneRoot.root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (meshFilter == glassMeshFilter || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                var renderer = meshFilter.GetComponent<MeshRenderer>();
                if (renderer == null || !meshFilter.gameObject.activeInHierarchy) continue;
                string meshName = meshFilter.name;
                if (meshName.Contains("Glass") || meshName.Contains("Frost") || meshName.Contains("Snow") || meshName.Contains("Glow") || meshName.Contains("Shadow")) continue;
                if (!renderer.bounds.Intersects(new Bounds(glassCenter, new Vector3(halfWidth + halfHeight, halfWidth + halfHeight, halfWidth + halfHeight) * 2f))) continue;
                var world = WorldVerts(meshFilter);
                int count = 0;
                float left = float.MinValue, right = float.MaxValue, bottom = float.MinValue, top = float.MaxValue;
                foreach (var worldPoint in world)
                {
                    Vector3 cornerOffset = worldPoint - glassCenter;
                    float rightCoordinate = Vector3.Dot(cornerOffset, rightDirection), upCoordinate = Vector3.Dot(cornerOffset, upDirection), outwardCoordinate = Vector3.Dot(cornerOffset, outwardDirection);
                    if (Mathf.Abs(rightCoordinate) > halfWidth + SINGLE_FRAME_REACH || Mathf.Abs(upCoordinate) > halfHeight + SINGLE_FRAME_REACH || outwardCoordinate < -SINGLE_FRAME_DEPTH || outwardCoordinate > 0.02f) continue;
                    count++;
                    // The reveal: the innermost edges, beyond the middle half of the glass on each side.
                    if (Mathf.Abs(upCoordinate) < halfHeight)
                    {
                        if (rightCoordinate < -halfWidth * 0.5f) left = Mathf.Max(left, rightCoordinate);
                        if (rightCoordinate > halfWidth * 0.5f) right = Mathf.Min(right, rightCoordinate);
                    }
                    if (Mathf.Abs(rightCoordinate) < halfWidth)
                    {
                        if (upCoordinate < -halfHeight * 0.5f) bottom = Mathf.Max(bottom, upCoordinate);
                        if (upCoordinate > halfHeight * 0.5f) top = Mathf.Min(top, upCoordinate);
                    }
                }
                if (count <= bestCount || left == float.MinValue || right == float.MaxValue || bottom == float.MinValue || top == float.MaxValue) continue;
                best = meshFilter; bestCount = count; bestReveal = new Vector4(left, right, bottom, top);
            }
            reveal = bestReveal;
            return best;
        }
    }
}
