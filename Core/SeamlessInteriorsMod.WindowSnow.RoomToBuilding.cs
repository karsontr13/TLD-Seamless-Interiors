using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── WINDOW SNOW THAT IS PART OF THE FRAME'S MESH, LIFTED OUT AND SET ON THE OUTSIDE ───
        //
        // The room-to-building half of the window snow; WindowSnow.BuildingToRoom.cs is the other
        // direction (the building's snow carried in, and outdoor snow against the glass, for the views out).
        //
        // The drift outside a window is a copy of the snow inside it, and the mod knew that snow
        // only as an OBJECT named '...WindowSnow...'. Safe House A has none, so its windows got no
        // drifts and the log said "frost and snow set up" all the same. The owner, standing in the
        // room on 2026-09-19: "every window has snow drifts." They are a SUBMESH of each frame mesh
        // (Obj_WindowCabinAMain: 146 triangles of wood, 132 of material Obj_WindowCabinSnowA). The
        // probe that had reported "this room has none" counted objects.
        //
        // Such snow comes in up to TWO PARTS, told apart by the gap in height between them: a drift
        // on the sill, and snow that WRAPS the horizontal bar. They cannot be carried as one piece,
        // because the room's bar and the building's are not at the same height, and neither are
        // their depths. What follows is from the owner's sliders on all seven Safe House A windows
        // (_dev/ROADMAP.md 6zzzn, 6zzzo); each rule landed within 3 cm of his eye:
        //
        //   THE SILL PART sits on the sill as the copied slabs do, and is slid out until its front
        //   edge stands just behind the front of the building's sill ledge.
        //
        //   THE BAR PART is seated BAR TOP TO BAR TOP: the room's bar top, which lies inside the
        //   snow that wraps it, is carried onto the building's. Its BOTTOM edge is not a resting
        //   edge (the first live attempt seated it by that and he said "You went the wrong way").
        //   It is built only where the building's pane HAS a bar (Safe House A's upper small pane
        //   has none). In depth it is squashed to stand between the glass and the front face of
        //   the building's bar: that bar stands 5.5 cm out on one window and 1.2 to 1.6 on the
        //   rest, where the snow is 4.8 cm deep, and he thinned it to a skin at the bar's front
        //   rather than let it overhang ("doesn't seem to stick out enough").
        //
        // Built in world space on an identity transform, like the frost overlays, MIRRORED through
        // the glass so the faces modeled for the room look outward, winding reversed to match.
        private const float LIFTED_SNOW_PART_GAP = 0.05f;
        private const float LIFTED_SNOW_BEHIND_LEDGE_FRONT = 0.005f;
        private const float LIFTED_SNOW_BEHIND_BAR_FRONT = 0.0015f;
        private const float LIFTED_SNOW_PROUD_OF_GLASS = 0.002f;

        private static GameObject BuildLiftedWindowSnow(int apertureIndex, ShellAperture pane, Vector4 glass, Vector3[] shellWorld, int[] shellTriangles, out bool hasBarPart)
        {
            hasBarPart = false;
            if (apertureIndex >= s_OutsideInApertureOpenings.Count || shellWorld == null || shellTriangles == null) return null;
            var opening = s_OutsideInApertureOpenings[apertureIndex];
            if (opening.PaneRoot == null) return null;

            // The frame that carries a snow submesh.
            MeshFilter frame = null; MeshRenderer frameRenderer = null; int snowSubmesh = -1;
            var renderers = opening.PaneRoot.GetComponentsInChildren<MeshRenderer>(true);
            for (int index = 0; index < renderers.Length && frame == null; index++)
            {
                var meshRenderer = renderers[index];
                if (meshRenderer == null || meshRenderer.gameObject.name.StartsWith("SeamlessInteriors_", System.StringComparison.Ordinal)) continue;
                var filter = meshRenderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !filter.sharedMesh.isReadable) continue;
                Material[] materials = meshRenderer.sharedMaterials;
                if (materials.Length < 2) continue;
                for (int deepIndex = 0; deepIndex < materials.Length && deepIndex < filter.sharedMesh.subMeshCount; deepIndex++)
                {
                    if (materials[deepIndex] == null || materials[deepIndex].name.IndexOf("Snow", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    frame = filter; frameRenderer = meshRenderer; snowSubmesh = deepIndex;
                    break;
                }
            }
            if (frame == null) return null;

            Mesh source = frame.sharedMesh;
            Vector3[] vertices = source.vertices;
            Vector3[] normals = source.normals;
            Vector2[] uvs = source.uv;
            int[] snowTriangles = source.GetTriangles(snowSubmesh);
            if (snowTriangles == null || snowTriangles.Length < 3) return null;

            // The ROOM's frame for this window: level and upright whatever the building does.
            Vector3 roomOrigin = s_OutsideInApertureGlass[apertureIndex];
            Vector3 roomRight = pane.RoomRight, roomUp = Vector3.up, roomOut = pane.RoomOutward;
            Transform frameTransform = frame.transform;

            // Only the snow's own corners, in the room's window frame (across, up, out of the building).
            var indexOf = new Dictionary<int, int>();
            var room = new List<Vector3>(); var roomNormals = new List<Vector3>(); var outTextureCoordinates = new List<Vector2>();
            var triangles = new int[snowTriangles.Length];
            for (int innerIndex = 0; innerIndex < snowTriangles.Length; innerIndex++)
            {
                int old = snowTriangles[innerIndex], index;
                if (!indexOf.TryGetValue(old, out index))
                {
                    index = room.Count; indexOf[old] = index;
                    Vector3 roomPoint = frameTransform.TransformPoint(vertices[old]) - roomOrigin;
                    room.Add(new Vector3(Vector3.Dot(roomPoint, roomRight), Vector3.Dot(roomPoint, roomUp), Vector3.Dot(roomPoint, roomOut)));
                    Vector3 roomNormal = normals != null && normals.Length == vertices.Length ? frameTransform.TransformDirection(normals[old]) : roomUp;
                    roomNormals.Add(new Vector3(Vector3.Dot(roomNormal, roomRight), Vector3.Dot(roomNormal, roomUp), Vector3.Dot(roomNormal, roomOut)));
                    outTextureCoordinates.Add(uvs != null && uvs.Length == vertices.Length ? uvs[old] : Vector2.zero);
                }
                triangles[innerIndex] = index;
            }

            // Two parts where the heights have a gap.
            var heights = new float[room.Count];
            for (int index = 0; index < heights.Length; index++) heights[index] = room[index].y;
            System.Array.Sort(heights);
            float gap = LIFTED_SNOW_PART_GAP, upperFrom = float.MaxValue;
            for (int index = 1; index < heights.Length; index++)
                if (heights[index] - heights[index - 1] > gap) { gap = heights[index] - heights[index - 1]; upperFrom = heights[index] - 0.001f; }

            // Each part's extents in the room.
            float acrossLowest = float.MaxValue, acrossHighest = float.MinValue;
            float sillLowest = float.MaxValue, sillFront = float.MinValue;              // the sill part's bottom, and its face nearest the glass's far side once mirrored
            float barLowest = float.MaxValue, barHighest = float.MinValue, barBack = float.MaxValue, barFrontRoom = float.MinValue;
            for (int index = 0; index < room.Count; index++)
            {
                Vector3 roomPoint = room[index]; float outside = -roomPoint.z;      // mirrored through the glass
                acrossLowest = Mathf.Min(acrossLowest, roomPoint.x); acrossHighest = Mathf.Max(acrossHighest, roomPoint.x);
                if (roomPoint.y >= upperFrom) { barLowest = Mathf.Min(barLowest, roomPoint.y); barHighest = Mathf.Max(barHighest, roomPoint.y); barBack = Mathf.Min(barBack, outside); barFrontRoom = Mathf.Max(barFrontRoom, outside); }
                else { sillLowest = Mathf.Min(sillLowest, roomPoint.y); sillFront = Mathf.Max(sillFront, outside); }
            }
            if (acrossHighest - acrossLowest < 0.01f || sillLowest == float.MaxValue) return null;
            bool roomHasBarPart = barLowest != float.MaxValue;

            // The room's bar top: the highest long, up-looking face of the frame's own wood that lies
            // inside the snow wrapping it.
            float roomBarTop = float.MinValue;
            if (roomHasBarPart)
            {
                int[] all = source.triangles;
                var snowStart = source.GetSubMesh(snowSubmesh);
                for (int triangleStart = 0; triangleStart + 2 < all.Length; triangleStart += 3)
                {
                    if (triangleStart >= snowStart.indexStart && triangleStart < snowStart.indexStart + snowStart.indexCount) continue;
                    Vector3 firstPoint = frameTransform.TransformPoint(vertices[all[triangleStart]]) - roomOrigin, secondPoint = frameTransform.TransformPoint(vertices[all[triangleStart + 1]]) - roomOrigin, thirdPoint = frameTransform.TransformPoint(vertices[all[triangleStart + 2]]) - roomOrigin;
                    Vector3 faceNormal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (faceNormal.sqrMagnitude < 1e-10f || Vector3.Dot(faceNormal.normalized, roomUp) < 0.7f) continue;
                    float longest = Mathf.Max((firstPoint - secondPoint).magnitude, Mathf.Max((secondPoint - thirdPoint).magnitude, (firstPoint - thirdPoint).magnitude));
                    if (longest < (acrossHighest - acrossLowest) * 0.5f) continue;
                    float height = Vector3.Dot(firstPoint + secondPoint + thirdPoint, roomUp) / 3f;
                    if (height < barLowest || height > barHighest) continue;
                    if (height > roomBarTop) roomBarTop = height;
                }
            }

            // The building's bar: its top, and how far its front face stands out from the pane's plane.
            float shellBarLow, shellBarTop, shellBarFront = float.MinValue;
            bool shellHasBar = TryMeasureShellBar(pane, shellTriangles, shellWorld, out shellBarLow, out shellBarTop);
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
            hasBarPart = roomHasBarPart && roomBarTop != float.MinValue && shellHasBar && shellBarFront > LIFTED_SNOW_PROUD_OF_GLASS + 0.004f;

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

            // Across: as wide as what the frost covers (or the glass) plus the margin, centered on it.
            float slideRight = Vector3.Dot(pane.Center - pane.BaseCenter, pane.Right);
            float coverLeft = glass.x, coverRight = glass.y;
            if (apertureIndex < s_OutsideIn.FrostRectangles.Count && s_OutsideIn.FrostRectangles[apertureIndex].y - s_OutsideIn.FrostRectangles[apertureIndex].x > 0.01f)
            {
                coverLeft = s_OutsideIn.FrostRectangles[apertureIndex].x - slideRight;
                coverRight = s_OutsideIn.FrostRectangles[apertureIndex].y - slideRight;
            }
            float widthWanted = (coverRight - coverLeft) + 2f * (OUTSIDE_IN_DRIFT_PAST_GLASS + Mathf.Max(OutsideInDriftOverlap, 0f));
            float scaleAcross = widthWanted / (acrossHighest - acrossLowest);
            float acrossMiddleRoom = (acrossLowest + acrossHighest) * 0.5f, acrossMiddleShell = (coverLeft + coverRight) * 0.5f;

            Vector2 interiorSize = s_OutsideInApertureInteriorSize[apertureIndex];
            // By the pane AS MEASURED: the snow is fitted to the building's frame, which a picture set
            // taller by hand does not make any taller.
            float scaleUp = interiorSize.y > 0.01f ? (pane.BaseHeight > 0f ? pane.BaseHeight : pane.Height) / interiorSize.y : 1f;

            float lip, sillRise = 0f;
            if (TryMeasureSillLip(pane, glass, shellWorld, shellTriangles, out lip))
                sillRise = Mathf.Clamp(lip * OUTSIDE_IN_DRIFT_RISES_BY_SHARE_OF_SILL_LIP, 0f, 0.015f);

            // Sill part in depth: front edge just behind the ledge's front. Where no ledge can be
            // read, the rule the copied slabs use.
            float sillSlide;
            if (ledgeFront > 0.005f) sillSlide = (ledgeFront - LIFTED_SNOW_BEHIND_LEDGE_FRONT) - sillFront;
            else
            {
                float relief;
                sillSlide = TryMeasureWindowRelief(pane, glass, shellWorld, shellTriangles, out relief)
                          ? (relief - OUTSIDE_IN_DRIFT_BEHIND_RELIEF) - sillFront
                          : OUTSIDE_IN_DRIFT_LEGACY_OFFSET;
            }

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

            // Mirrored, so every triangle is wound the other way round. A triangle of a part that is
            // not built is dropped whole.
            var kept = new List<int>(triangles.Length);
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                if (!keep[triangles[triangleStart]] || !keep[triangles[triangleStart + 1]] || !keep[triangles[triangleStart + 2]]) continue;
                kept.Add(triangles[triangleStart]); kept.Add(triangles[triangleStart + 2]); kept.Add(triangles[triangleStart + 1]);
            }
            if (kept.Count == 0) return null;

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
            driftRenderer.sharedMaterial = frameRenderer.sharedMaterials[snowSubmesh];
            driftRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            drift.SetActive(false);
            return drift;
        }
    }
}
