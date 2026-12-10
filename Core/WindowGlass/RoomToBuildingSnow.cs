using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class RoomToBuildingSnow
    {
        // Room-to-building half of the window snow: snow that is a submesh of the frame is lifted out in sill and bar parts and set on the outside, mirrored through the glass.
        private const float LIFTED_SNOW_PART_GAP = 0.05f;
        private const float LIFTED_SNOW_BEHIND_LEDGE_FRONT = 0.005f;
        private const float LIFTED_SNOW_BEHIND_BAR_FRONT = 0.0015f;
        private const float LIFTED_SNOW_PROUD_OF_GLASS = 0.002f;

        internal static GameObject BuildLiftedWindowSnow(int apertureIndex, ShellAperture pane, Vector4 glass, Vector3[] shellWorld, int[] shellTriangles, out bool hasBarPart)
        {
            hasBarPart = false;
            if (apertureIndex >= OutsideInPortals.s_OutsideInApertureOpenings.Count || shellWorld == null || shellTriangles == null) return null;
            var opening = OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex];
            if (opening.PaneRoot == null) return null;

            MeshFilter frame = FindWindowSnowFrame(opening.PaneRoot, out MeshRenderer frameRenderer, out int snowSubmesh);
            if (frame == null) return null;

            Mesh source = frame.sharedMesh;
            Vector3[] vertices = source.vertices;
            Vector3[] normals = source.normals;
            Vector2[] frameTextureCoordinates = source.uv;
            int[] snowTriangles = source.GetTriangles(snowSubmesh);
            if (snowTriangles == null || snowTriangles.Length < 3) return null;

            // The ROOM's frame for this window: level and upright whatever the building does.
            Vector3 roomOrigin = OutsideInPortals.s_OutsideInApertureGlass[apertureIndex];
            Vector3 roomRight = pane.RoomRight, roomOut = pane.RoomOutward;
            Transform frameTransform = frame.transform;

            int[] triangles = ReadSnowInRoomAxes(frameTransform, vertices, normals, frameTextureCoordinates, snowTriangles, roomOrigin, roomRight, roomOut, out List<Vector3> room, out List<Vector3> roomNormals, out List<Vector2> outTextureCoordinates);

            float upperFrom = FindUpperSnowStart(room);

            MeasureSnowParts(room, upperFrom, out float acrossLowest, out float acrossHighest, out float sillLowest, out float sillFront, out float barLowest, out float barHighest, out float barBack, out float barFrontRoom);
            if (acrossHighest - acrossLowest < 0.01f || sillLowest == float.MaxValue) return null;
            bool roomHasBarPart = barLowest != float.MaxValue;

            float roomBarTop = FindRoomBarTop(source, snowSubmesh, frameTransform, vertices, roomOrigin, roomHasBarPart, barLowest, barHighest, acrossHighest - acrossLowest);

            bool shellHasBar = MeasureShellBarAndFront(pane, shellTriangles, shellWorld, out float shellBarTop, out float shellBarFront);
            hasBarPart = roomHasBarPart && roomBarTop != float.MinValue && shellHasBar && shellBarFront > LIFTED_SNOW_PROUD_OF_GLASS + 0.004f;

            float ledgeFront = FindSillLedgeFront(pane, glass, shellWorld, shellTriangles);

            FitSnowAcross(apertureIndex, pane, glass, acrossLowest, acrossHighest, out float scaleAcross, out float acrossMiddleRoom, out float acrossMiddleShell);

            Vector2 interiorSize = OutsideInPortals.s_OutsideInApertureInteriorSize[apertureIndex];
            // By the pane AS MEASURED: the snow is fitted to the building's frame, which a picture set
            // taller by hand does not make any taller.
            float scaleUp = interiorSize.y > 0.01f ? (pane.BaseHeight > 0f ? pane.BaseHeight : pane.Height) / interiorSize.y : 1f;

            float lip, sillRise = 0f;
            if (OutsideInPortals.TryMeasureSillLip(pane, glass, shellWorld, shellTriangles, out lip))
                sillRise = Mathf.Clamp(lip * OutsideInPortals.OUTSIDE_IN_DRIFT_RISES_BY_SHARE_OF_SILL_LIP, 0f, 0.015f);

            float sillSlide = FindSillSlide(pane, glass, shellWorld, shellTriangles, ledgeFront, sillFront);

            // Bar part in depth: from just behind the bar's front face back toward the glass, never
            // deeper than it was modeled and never behind the glass.
            float barFrontWanted = 0f, barBackWanted = 0f, barDepthRoom = barFrontRoom - barBack;
            if (hasBarPart)
            {
                barFrontWanted = shellBarFront - LIFTED_SNOW_BEHIND_BAR_FRONT;
                barBackWanted = Mathf.Max(LIFTED_SNOW_PROUD_OF_GLASS, barFrontWanted - barDepthRoom);
            }

            var world = new Vector3[room.Count];
            var worldNormals = new Vector3[room.Count];
            var keep = new bool[room.Count];
            for (int index = 0; index < room.Count; index++)
            {
                Vector3 roomPoint = room[index]; bool upper = roomPoint.y >= upperFrom;
                if (upper && !hasBarPart) continue;
                keep[index] = true;

                float across = acrossMiddleShell + (roomPoint.x - acrossMiddleRoom) * scaleAcross;
                float outside = -roomPoint.z, up, depth;
                if (upper)
                {
                    up = shellBarTop + (roomPoint.y - roomBarTop) * scaleUp;
                    depth = barDepthRoom > 0.0005f ? barBackWanted + (outside - barBack) * ((barFrontWanted - barBackWanted) / barDepthRoom) : barFrontWanted;
                }
                else
                {
                    up = glass.z + sillRise + (roomPoint.y - sillLowest) * scaleUp;
                    depth = outside + sillSlide;
                }
                world[index] = pane.Center + pane.Right * across + pane.Up * up + pane.Outward * depth;

                Vector3 roomNormal = roomNormals[index];
                worldNormals[index] = (pane.Right * roomNormal.x + pane.Up * roomNormal.y - pane.Outward * roomNormal.z).normalized;
            }

            List<int> kept = MirrorKeptTriangles(triangles, keep);
            if (kept.Count == 0) return null;

            return CreateLiftedSnowObject(apertureIndex, world, worldNormals, outTextureCoordinates, kept, frameRenderer.sharedMaterials[snowSubmesh]);
        }

        // The window's frame mesh that carries a snow submesh, or null.
        private static MeshFilter FindWindowSnowFrame(Transform paneRoot, out MeshRenderer frameRenderer, out int snowSubmesh)
        {
            // The frame that carries a snow submesh.
            MeshFilter frame = null;
            frameRenderer = null;
            snowSubmesh = -1;
            var renderers = paneRoot.GetComponentsInChildren<MeshRenderer>(true);
            for (int index = 0; index < renderers.Length && frame == null; index++)
            {
                var meshRenderer = renderers[index];
                if (meshRenderer == null || meshRenderer.gameObject.name.StartsWith("SeamlessInteriors_", System.StringComparison.Ordinal)) continue;
                var filter = meshRenderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Material[] materials = meshRenderer.sharedMaterials;
                if (materials.Length < 2) continue;
                for (int materialIndex = 0; materialIndex < materials.Length && materialIndex < filter.sharedMesh.subMeshCount; materialIndex++)
                {
                    if (materials[materialIndex] == null || materials[materialIndex].name.IndexOf("Snow", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    frame = filter; frameRenderer = meshRenderer; snowSubmesh = materialIndex;
                    break;
                }
            }
            return frame;
        }

        // Copies the snow's corners into the room window's own axes and returns the renumbered triangles.
        private static int[] ReadSnowInRoomAxes(Transform frameTransform, Vector3[] vertices, Vector3[] normals, Vector2[] frameTextureCoordinates, int[] snowTriangles, Vector3 roomOrigin, Vector3 roomRight, Vector3 roomOut, out List<Vector3> room, out List<Vector3> roomNormals, out List<Vector2> outTextureCoordinates)
        {
            Vector3 roomUp = Vector3.up;
            // Only the snow's own corners, in the room's window frame (across, up, out of the building).
            var indexOf = new Dictionary<int, int>();
            room = new List<Vector3>(); roomNormals = new List<Vector3>(); outTextureCoordinates = new List<Vector2>();
            var triangles = new int[snowTriangles.Length];
            for (int innerIndex = 0; innerIndex < snowTriangles.Length; innerIndex++)
            {
                int sourceIndex = snowTriangles[innerIndex], index;
                if (!indexOf.TryGetValue(sourceIndex, out index))
                {
                    index = room.Count; indexOf[sourceIndex] = index;
                    Vector3 roomPoint = frameTransform.TransformPoint(vertices[sourceIndex]) - roomOrigin;
                    room.Add(new Vector3(Vector3.Dot(roomPoint, roomRight), Vector3.Dot(roomPoint, roomUp), Vector3.Dot(roomPoint, roomOut)));
                    Vector3 roomNormal = normals != null && normals.Length == vertices.Length ? frameTransform.TransformDirection(normals[sourceIndex]) : roomUp;
                    roomNormals.Add(new Vector3(Vector3.Dot(roomNormal, roomRight), Vector3.Dot(roomNormal, roomUp), Vector3.Dot(roomNormal, roomOut)));
                    outTextureCoordinates.Add(frameTextureCoordinates != null && frameTextureCoordinates.Length == vertices.Length ? frameTextureCoordinates[sourceIndex] : Vector2.zero);
                }
                triangles[innerIndex] = index;
            }
            return triangles;
        }

        // The height from which the snow belongs to the bar: above the widest gap, if there is one.
        private static float FindUpperSnowStart(List<Vector3> room)
        {
            // Two parts where the heights have a gap.
            var heights = new float[room.Count];
            for (int index = 0; index < heights.Length; index++) heights[index] = room[index].y;
            System.Array.Sort(heights);
            float gap = LIFTED_SNOW_PART_GAP, upperFrom = float.MaxValue;
            for (int index = 1; index < heights.Length; index++)
                if (heights[index] - heights[index - 1] > gap) { gap = heights[index] - heights[index - 1]; upperFrom = heights[index] - 0.001f; }
            return upperFrom;
        }

        // The width of the snow and the extents of its sill and bar parts.
        private static void MeasureSnowParts(List<Vector3> room, float upperFrom, out float acrossLowest, out float acrossHighest, out float sillLowest, out float sillFront, out float barLowest, out float barHighest, out float barBack, out float barFrontRoom)
        {
            // Each part's extents in the room.
            acrossLowest = float.MaxValue; acrossHighest = float.MinValue;
            sillLowest = float.MaxValue; sillFront = float.MinValue;              // the sill part's bottom, and its face nearest the glass's far side once mirrored
            barLowest = float.MaxValue; barHighest = float.MinValue; barBack = float.MaxValue; barFrontRoom = float.MinValue;
            for (int index = 0; index < room.Count; index++)
            {
                Vector3 roomPoint = room[index]; float outside = -roomPoint.z;      // mirrored through the glass
                acrossLowest = Mathf.Min(acrossLowest, roomPoint.x); acrossHighest = Mathf.Max(acrossHighest, roomPoint.x);
                if (roomPoint.y >= upperFrom) { barLowest = Mathf.Min(barLowest, roomPoint.y); barHighest = Mathf.Max(barHighest, roomPoint.y); barBack = Mathf.Min(barBack, outside); barFrontRoom = Mathf.Max(barFrontRoom, outside); }
                else { sillLowest = Mathf.Min(sillLowest, roomPoint.y); sillFront = Mathf.Max(sillFront, outside); }
            }
        }

        // The highest long, up-looking face of the frame's wood inside the snow wrapping the bar.
        private static float FindRoomBarTop(Mesh source, int snowSubmesh, Transform frameTransform, Vector3[] vertices, Vector3 roomOrigin, bool roomHasBarPart, float barLowest, float barHighest, float snowWidth)
        {
            Vector3 roomUp = Vector3.up;
            // The room's bar top: the highest long, up-looking face of the frame's own wood that lies
            // inside the snow wrapping it.
            float roomBarTop = float.MinValue;
            if (roomHasBarPart)
            {
                int[] allTriangles = source.triangles;
                var snowStart = source.GetSubMesh(snowSubmesh);
                for (int triangleStart = 0; triangleStart + 2 < allTriangles.Length; triangleStart += 3)
                {
                    if (triangleStart >= snowStart.indexStart && triangleStart < snowStart.indexStart + snowStart.indexCount) continue;
                    Vector3 firstPoint = frameTransform.TransformPoint(vertices[allTriangles[triangleStart]]) - roomOrigin, secondPoint = frameTransform.TransformPoint(vertices[allTriangles[triangleStart + 1]]) - roomOrigin, thirdPoint = frameTransform.TransformPoint(vertices[allTriangles[triangleStart + 2]]) - roomOrigin;
                    Vector3 faceNormal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (faceNormal.sqrMagnitude < 1e-10f || Vector3.Dot(faceNormal.normalized, roomUp) < 0.7f) continue;
                    float longest = Mathf.Max((firstPoint - secondPoint).magnitude, Mathf.Max((secondPoint - thirdPoint).magnitude, (firstPoint - thirdPoint).magnitude));
                    if (longest < snowWidth * 0.5f) continue;
                    float height = Vector3.Dot(firstPoint + secondPoint + thirdPoint, roomUp) / 3f;
                    if (height < barLowest || height > barHighest) continue;
                    if (height > roomBarTop) roomBarTop = height;
                }
            }
            return roomBarTop;
        }

        // Measures the building's bar: its top and how far its front stands out from the pane.
        private static bool MeasureShellBarAndFront(ShellAperture pane, int[] shellTriangles, Vector3[] shellWorld, out float shellBarTop, out float shellBarFront)
        {
            // The building's bar: its top, and how far its front face stands out from the pane's plane.
            float shellBarLow;
            shellBarFront = float.MinValue;
            bool shellHasBar = OutsideInPortals.TryMeasureShellBar(pane, shellTriangles, shellWorld, out shellBarLow, out shellBarTop);
            if (shellHasBar)
            {
                for (int triangleStart = 0; triangleStart + 2 < shellTriangles.Length; triangleStart += 3)
                {
                    Vector3 firstPoint = shellWorld[shellTriangles[triangleStart]] - pane.Center, secondPoint = shellWorld[shellTriangles[triangleStart + 1]] - pane.Center, thirdPoint = shellWorld[shellTriangles[triangleStart + 2]] - pane.Center;
                    Vector3 faceNormal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (faceNormal.sqrMagnitude < 1e-10f || Vector3.Dot(faceNormal.normalized, pane.Outward) < 0.7f) continue;
                    Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                    float height = Vector3.Dot(middle, pane.Up), depth = Vector3.Dot(middle, pane.Outward);
                    if (height < shellBarLow - 0.002f || height > shellBarTop + 0.002f) continue;
                    if (Mathf.Abs(Vector3.Dot(middle, pane.Right)) > pane.Width * 0.5f || depth < 0.002f || depth > 0.15f) continue;
                    if (depth > shellBarFront) shellBarFront = depth;
                }
            }
            return shellHasBar;
        }

        // How far out the front of the building's sill ledge stands at the glass's bottom edge.
        private static float FindSillLedgeFront(ShellAperture pane, Vector4 glass, Vector3[] shellWorld, int[] shellTriangles)
        {
            // The front of the building's sill ledge: up-looking faces at the glass's bottom edge.
            float ledgeFront = float.MinValue;
            for (int triangleStart = 0; triangleStart + 2 < shellTriangles.Length; triangleStart += 3)
            {
                Vector3 firstPoint = shellWorld[shellTriangles[triangleStart]] - pane.Center, secondPoint = shellWorld[shellTriangles[triangleStart + 1]] - pane.Center, thirdPoint = shellWorld[shellTriangles[triangleStart + 2]] - pane.Center;
                Vector3 faceNormal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                if (faceNormal.sqrMagnitude < 1e-10f || Vector3.Dot(faceNormal.normalized, pane.Up) < 0.7f) continue;
                Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                float across = Vector3.Dot(middle, pane.Right);
                if (across < glass.x || across > glass.y) continue;
                if (Mathf.Abs(Vector3.Dot(middle, pane.Up) - glass.z) > 0.03f) continue;
                for (int cornerIndex = 0; cornerIndex < 3; cornerIndex++)
                {
                    float depth = Vector3.Dot(cornerIndex == 0 ? firstPoint : cornerIndex == 1 ? secondPoint : thirdPoint, pane.Outward);
                    if (depth > 0.3f || depth < -0.05f) continue;
                    if (depth > ledgeFront) ledgeFront = depth;
                }
            }
            return ledgeFront;
        }

        // Makes the snow as wide as the frost or glass plus the margin, centered on it.
        private static void FitSnowAcross(int apertureIndex, ShellAperture pane, Vector4 glass, float acrossLowest, float acrossHighest, out float scaleAcross, out float acrossMiddleRoom, out float acrossMiddleShell)
        {
            // Across: as wide as what the frost covers (or the glass) plus the margin, centered on it.
            float slideRight = Vector3.Dot(pane.Center - pane.BaseCenter, pane.Right);
            float coverLeft = glass.x, coverRight = glass.y;
            if (apertureIndex < OutsideInBuildings.s_OutsideIn.FrostRectangles.Count && OutsideInBuildings.s_OutsideIn.FrostRectangles[apertureIndex].y - OutsideInBuildings.s_OutsideIn.FrostRectangles[apertureIndex].x > 0.01f)
            {
                coverLeft = OutsideInBuildings.s_OutsideIn.FrostRectangles[apertureIndex].x - slideRight;
                coverRight = OutsideInBuildings.s_OutsideIn.FrostRectangles[apertureIndex].y - slideRight;
            }
            float widthWanted = (coverRight - coverLeft) + 2f * (OutsideInPortals.OUTSIDE_IN_DRIFT_PAST_GLASS + Mathf.Max(OutsideInPortals.OutsideInDriftOverlap, 0f));
            scaleAcross = widthWanted / (acrossHighest - acrossLowest);
            acrossMiddleRoom = (acrossLowest + acrossHighest) * 0.5f;
            acrossMiddleShell = (coverLeft + coverRight) * 0.5f;
        }

        // Moves the sill snow's front edge just behind the ledge's front, or by the window's relief.
        private static float FindSillSlide(ShellAperture pane, Vector4 glass, Vector3[] shellWorld, int[] shellTriangles, float ledgeFront, float sillFront)
        {
            // Sill part in depth: front edge just behind the ledge's front. Where no ledge can be
            // read, the rule the copied slabs use.
            float sillSlide;
            if (ledgeFront > 0.005f) sillSlide = (ledgeFront - LIFTED_SNOW_BEHIND_LEDGE_FRONT) - sillFront;
            else
            {
                float relief;
                sillSlide = OutsideInPortals.TryMeasureWindowRelief(pane, glass, shellWorld, shellTriangles, out relief)
                          ? (relief - OutsideInPortals.OUTSIDE_IN_DRIFT_BEHIND_RELIEF) - sillFront
                          : OutsideInPortals.OUTSIDE_IN_DRIFT_LEGACY_OFFSET;
            }
            return sillSlide;
        }

        // The triangles of the built parts, wound the other way round because the snow is mirrored.
        private static List<int> MirrorKeptTriangles(int[] triangles, bool[] keep)
        {
            // Mirrored, so every triangle is wound the other way round. A triangle of a part that is
            // not built is dropped whole.
            var kept = new List<int>(triangles.Length);
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                if (!keep[triangles[triangleStart]] || !keep[triangles[triangleStart + 1]] || !keep[triangles[triangleStart + 2]]) continue;
                kept.Add(triangles[triangleStart]); kept.Add(triangles[triangleStart + 2]); kept.Add(triangles[triangleStart + 1]);
            }
            return kept;
        }

        // Makes the hidden snow object from the finished mesh data.
        private static GameObject CreateLiftedSnowObject(int apertureIndex, Vector3[] world, Vector3[] worldNormals, List<Vector2> outTextureCoordinates, List<int> kept, Material snowMaterial)
        {
            var mesh = new Mesh();
            mesh.name = "SeamlessInteriors_LiftedWindowSnowMesh";
            mesh.vertices = world;
            mesh.normals = worldNormals;
            mesh.uv = outTextureCoordinates.ToArray();
            mesh.triangles = kept.ToArray();
            mesh.RecalculateBounds();

            var drift = new GameObject("SeamlessInteriors_LedgeDrift_" + apertureIndex);
            drift.AddComponent<MeshFilter>().sharedMesh = mesh;
            var driftRenderer = drift.AddComponent<MeshRenderer>();
            driftRenderer.sharedMaterial = snowMaterial;
            driftRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            drift.SetActive(false);
            return drift;
        }
    }
}
