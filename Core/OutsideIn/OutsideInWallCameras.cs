using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class OutsideInWallCameras
    {
        // One camera per wall for the views into a room; off uses one camera per pane.
        internal static void RegisterPreferences(MelonPreferences_Category category)
        {
            s_PrefOutsideInWallCameras = category.CreateEntry<bool>(
                "OutsideInWallCameras",
                true,
                "One Camera Per Wall From Outside",
                "Looking into a building from outside, draw all the windows on one wall with one camera instead of one camera per window, so more of them show the room at once. Off uses one camera per window."
            );
        }

        // One camera per wall for the views into a room too: panes whose carry maps agree within tight allowances share a camera that draws from the eye, hiding the room's pieces on the viewer's side.

        private const float OUTSIDE_IN_WALL_SAME_FIT = 0.01f;
        // Tighter allowances than the views out (2 cm sideways and up, 5 cm along the view), since a view in shows the room's frame right behind the building's; live levers in meters.
        private static float OutsideInWallSameAcross = 0.02f;
        private static float OutsideInWallSameAlong = 0.05f;

        // The picture starts at the nearest glass, a cut square to the gaze, so room pieces reaching past its windows are not drawn; false draws from the eye.
        private static bool OutsideInWallCutAtGlass = true;

        // The plane camera: one camera looking square at a plane with an off-axis frustum whose near plane is the plane; mode 1 is the screen-aligned rollback.
        private static int OutsideInWallMode = 0;     // 0 plane camera, 1 screen-aligned (a1ffc65 to 6712d91)

        // Groups made by hand per building (ViewInGroups) are drawn by the screen-aligned camera in the late postfix; false uses the rules alone.
        private static bool OutsideInHandGroups = true;
        private static readonly List<MeshRenderer> s_OutsideInPlaneShown = new List<MeshRenderer>();
        private static readonly List<int> s_OutsideInPlaneOnScreen = new List<int>();

        // Called at the top of the tick's drawing: last frame's plane-camera quads off.
        internal static void BeginOutsideInPlaneFrame()
        {
            for (int index = 0; index < s_OutsideInPlaneShown.Count; index++) if (s_OutsideInPlaneShown[index] != null) s_OutsideInPlaneShown[index].enabled = false;
            s_OutsideInPlaneShown.Clear();
        }

        private static OutsideInWallGrid EnsureOutsideInPlaneQuad(OutsideInBuildings.OutsideInBuilding outsideInBuilding, int index)
        {
            var grid = outsideInBuilding.WallGrids[index];
            if (grid != null && grid.Quad != null && grid.Plain) return grid;
            if (grid != null)
            {
                if (grid.Mesh != null) Object.Destroy(grid.Mesh);
                if (grid.Quad != null) Object.Destroy(grid.Quad);
            }
            grid = new OutsideInWallGrid { Plain = true };
            grid.Mesh = new Mesh();
            grid.Mesh.vertices = new Vector3[4];
            grid.Mesh.uv = new Vector2[4];
            grid.Mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
            grid.Mesh.MarkDynamic();
            grid.Quad = new GameObject("SI_OutsideInPlaneQuad");
            grid.Quad.layer = WindowPortals.WINDOW_PORTAL_QUAD_LAYER;
            grid.Quad.AddComponent<MeshFilter>().sharedMesh = grid.Mesh;
            grid.Renderer = grid.Quad.AddComponent<MeshRenderer>();
            grid.Renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            grid.Renderer.receiveShadows = false;
            grid.Renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;
            grid.Renderer.enabled = false;
            outsideInBuilding.WallGrids[index] = grid;
            return grid;
        }

        // Draws the group into the slot now. False when nothing of it is on screen.
        private static bool RenderOutsideInPlaneGroup(OutsideInBuildings.OutsideInBuilding outsideInBuilding, OutsideInWallGroup group, int slot, Camera main, Vector3 eye)
        {
            // The plane's frame: the first member's. Members stand within WallCameras.WallSamePlane of it.
            var reference = OutsideInViewOf(outsideInBuilding.Apertures[group.Members[0]]);
            Vector3 right = reference.Right, up = reference.Up, outward = reference.Outward;
            float recess = Mathf.Max(OutsideInPortals.OutsideInWindowRecess, 0f);
            Vector3 origin = reference.Center - outward * recess;

            float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
            s_OutsideInPlaneOnScreen.Clear();
            foreach (int memberIndex in group.Members)
            {
                var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                if (Vector3.Dot(eye - shellAperture.Center, shellAperture.Outward) <= OutsideInPortals.OUTSIDE_IN_MINIMUM_EYE_DISTANCE) continue;
                if (!OutsideInPaneOnScreen(shellAperture)) continue;
                s_OutsideInPlaneOnScreen.Add(memberIndex);
                for (int pointIndex = 0; pointIndex < WindowPortals.s_WindowPortalPoly.Count; pointIndex++)
                {
                    Vector3 offset = WindowPortals.s_WindowPortalPoly[pointIndex] - origin;
                    float rightCoordinate = Vector3.Dot(offset, right), upCoordinate = Vector3.Dot(offset, up);
                    if (rightCoordinate < minimumRight) minimumRight = rightCoordinate; if (rightCoordinate > maximumRight) maximumRight = rightCoordinate;
                    if (upCoordinate < minimumUp) minimumUp = upCoordinate; if (upCoordinate > maximumUp) maximumUp = upCoordinate;
                }
            }
            if (s_OutsideInPlaneOnScreen.Count == 0 || maximumRight - minimumRight < 0.005f || maximumUp - minimumUp < 0.005f) return false;
            float marginRight = Mathf.Max((maximumRight - minimumRight) * OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN, OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            float marginUp = Mathf.Max((maximumUp - minimumUp) * OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN, OutsideInPortals.OUTSIDE_IN_SUBRECT_MARGIN_FLOOR);
            minimumRight -= marginRight; maximumRight += marginRight; minimumUp -= marginUp; maximumUp += marginUp;

            Vector3 firstPoint = origin + right * minimumRight + up * minimumUp, secondPoint = origin + right * maximumRight + up * minimumUp, thirdPoint = origin + right * minimumRight + up * maximumUp;
            Vector3 firstVector = firstPoint - eye, secondVector = secondPoint - eye, thirdVector = thirdPoint - eye;
            Vector3 forward = -outward;
            float near = Vector3.Dot(firstVector, forward);
            if (near <= OutsideInPortals.OUTSIDE_IN_MINIMUM_EYE_DISTANCE) return false;

            int width, height;
            WindowPortals.ComputeWindowPortalPixelSize(firstPoint, secondPoint, thirdPoint, main, out width, out height);
            if (!OutsideInPortals.EnsureOutsideInSlot(slot, main, width, height)) return false;
            var slotQuad = OutsideInPortals.s_OutsideInQuads[slot];
            if (slotQuad != null) { var meshRenderer = slotQuad.GetComponent<MeshRenderer>(); if (meshRenderer != null) meshRenderer.enabled = false; }

            // Exactly RenderOutsideInPane's frustum and carry, over the group's rectangle.
            float fitAcross = group.FitAcross, fitUp = group.FitUp;
            float left = Vector3.Dot(right, firstVector) * fitAcross, rightExtent = Vector3.Dot(right, secondVector) * fitAcross;
            float bottom = Vector3.Dot(up, firstVector) * fitUp, top = Vector3.Dot(up, thirdVector) * fitUp;
            Camera camera = OutsideInPortals.s_OutsideInCams[slot];
            camera.ResetWorldToCameraMatrix();
            camera.transform.position = group.BuildingToRoom.MultiplyPoint3x4(eye);
            camera.transform.rotation = Quaternion.LookRotation(-reference.RoomOutward, Vector3.up);
            camera.nearClipPlane = near;
            camera.farClipPlane = OutsideInPortals.OUTSIDE_IN_FAR_CLIP;
            camera.fieldOfView = WindowPortals.s_FrustumCapturedLate ? WindowPortals.s_LateFieldOfView : main.fieldOfView;
            camera.aspect = (rightExtent - left) / (top - bottom);
            camera.projectionMatrix = Matrix4x4.Frustum(left, rightExtent, bottom, top, near, OutsideInPortals.OUTSIDE_IN_FAR_CLIP);
            ViewMotionVectors.TellTaaHowViewMoves(camera, main, group.BuildingToRoom.inverse);   // see ViewMotionVectors.cs

            // Each visible pane: a quad on its own glass taking its part of the rectangle.
            float rightSpan = maximumRight - minimumRight, upSpan = maximumUp - minimumUp;
            foreach (int memberIndex in s_OutsideInPlaneOnScreen)
            {
                var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                var quad = EnsureOutsideInPlaneQuad(outsideInBuilding, memberIndex);
                Vector3 otherThirdPoint = shellAperture.Center - shellAperture.Outward * recess;
                Vector3 otherFirstPoint = otherThirdPoint - shellAperture.Right * (shellAperture.Width * 0.5f) - shellAperture.Up * (shellAperture.Height * 0.5f);
                Vector3 otherSecondPoint = otherFirstPoint + shellAperture.Right * shellAperture.Width, fourthPoint = otherFirstPoint + shellAperture.Up * shellAperture.Height, topRightPoint = otherSecondPoint + shellAperture.Up * shellAperture.Height;
                System.Func<Vector3, Vector2> textureCoordinateOf = point => new Vector2((Vector3.Dot(point - origin, right) - minimumRight) / rightSpan, (Vector3.Dot(point - origin, up) - minimumUp) / upSpan);
                quad.Mesh.vertices = new Vector3[] { otherFirstPoint, fourthPoint, topRightPoint, otherSecondPoint };
                quad.Mesh.uv = new Vector2[] { textureCoordinateOf(otherFirstPoint), textureCoordinateOf(fourthPoint), textureCoordinateOf(topRightPoint), textureCoordinateOf(otherSecondPoint) };
                quad.Mesh.RecalculateBounds();
                ViewFade.ApplyViewFade(quad.Renderer, slot, ViewFade.OutsideInPaneLevel(outsideInBuilding, memberIndex));
                quad.Renderer.enabled = true;
                s_OutsideInPlaneShown.Add(quad.Renderer);
                ViewMotionVectors.TellTaaWhichSheet(camera, quad.Renderer);
            }

            var savedMode = RenderSettings.ambientMode;
            var savedLight = RenderSettings.ambientLight;
            try
            {
                SwitchOffForViewIn(OutsideInBackdrops(outsideInBuilding), s_OutsideInWallSwitchedOff);
                OutsideInPortals.ApplyOutsideInAmbient(outsideInBuilding);
                camera.cullingMask = 1 << outsideInBuilding.Layer;
                camera.Render();
            }
            finally
            {
                RenderSettings.ambientMode = savedMode; RenderSettings.ambientLight = savedLight; OutsideInPortals.RestoreOutsideInLightingStrength();
                SwitchBackOn(s_OutsideInWallSwitchedOff);
            }
            return true;
        }
        private const float OUTSIDE_IN_WALL_HIDE_REACH = 40f;

        private static MelonPreferences_Entry<bool> s_PrefOutsideInWallCameras;

        private static bool s_OutsideInWallFaulted;
        private static int s_OutsideInWallFrame = -1;
        private static OutsideInBuildings.OutsideInBuilding[] s_OutsideInSlotWallBuilding;
        private static int[] s_OutsideInSlotWallGroup;
        private static readonly List<MeshRenderer> s_OutsideInWallShown = new List<MeshRenderer>();
        internal static readonly List<Renderer> s_OutsideInWallSwitchedOff = new List<Renderer>();
        private static readonly List<int> s_OutsideInWallOnScreen = new List<int>();

        internal static bool OutsideInWallCamerasWanted()
        {
            return s_PrefOutsideInWallCameras != null && s_PrefOutsideInWallCameras.Value;
        }

        // A pane as its camera sees it: its view rectangle, everything toward the viewer. The same
        // three lines RenderOutsideInPane starts with.
        private static ShellAperture OutsideInViewOf(ShellAperture pane)
        {
            pane.Center = pane.ViewCenter; pane.Delta = pane.ViewDelta;
            pane.Width = pane.ViewWidth; pane.Height = pane.ViewHeight;
            pane.Center += pane.Outward * pane.Toward;
            pane.Delta -= pane.Outward * pane.Toward + pane.RoomOutward * pane.Toward;
            return pane;
        }

        // The carry of RenderOutsideInPane as one matrix: a building point p lands in the room at
        // Center + Delta + RoomRight (p-Center).Right fa + up (p-Center).Up fu + RoomOutward (p-Center).Outward.
        internal static Matrix4x4 OutsideInBuildingToRoom(ShellAperture shellAperture, out float fitAcross, out float fitUp)
        {
            fitAcross = Mathf.Lerp(1f, shellAperture.FitAcross > 0f ? shellAperture.FitAcross : 1f, OutsideInPortals.OutsideInViewFit);
            fitUp = Mathf.Lerp(1f, shellAperture.FitUp > 0f ? shellAperture.FitUp : 1f, OutsideInPortals.OutsideInViewFit);
            Vector3 roomRightAxis = shellAperture.RoomRight * fitAcross, roomUpAxis = Vector3.up * fitUp, roomOutwardAxis = shellAperture.RoomOutward;
            Vector3 rightDirection = shellAperture.Right, upDirection = shellAperture.Up, outwardDirection = shellAperture.Outward;
            var matrix = Matrix4x4.identity;
            matrix.m00 = roomRightAxis.x * rightDirection.x + roomUpAxis.x * upDirection.x + roomOutwardAxis.x * outwardDirection.x; matrix.m01 = roomRightAxis.x * rightDirection.y + roomUpAxis.x * upDirection.y + roomOutwardAxis.x * outwardDirection.y; matrix.m02 = roomRightAxis.x * rightDirection.z + roomUpAxis.x * upDirection.z + roomOutwardAxis.x * outwardDirection.z;
            matrix.m10 = roomRightAxis.y * rightDirection.x + roomUpAxis.y * upDirection.x + roomOutwardAxis.y * outwardDirection.x; matrix.m11 = roomRightAxis.y * rightDirection.y + roomUpAxis.y * upDirection.y + roomOutwardAxis.y * outwardDirection.y; matrix.m12 = roomRightAxis.y * rightDirection.z + roomUpAxis.y * upDirection.z + roomOutwardAxis.y * outwardDirection.z;
            matrix.m20 = roomRightAxis.z * rightDirection.x + roomUpAxis.z * upDirection.x + roomOutwardAxis.z * outwardDirection.x; matrix.m21 = roomRightAxis.z * rightDirection.y + roomUpAxis.z * upDirection.y + roomOutwardAxis.z * outwardDirection.y; matrix.m22 = roomRightAxis.z * rightDirection.z + roomUpAxis.z * upDirection.z + roomOutwardAxis.z * outwardDirection.z;
            Vector3 apertureCenter = shellAperture.Center;
            Vector3 mappedCenter = new Vector3(matrix.m00 * apertureCenter.x + matrix.m01 * apertureCenter.y + matrix.m02 * apertureCenter.z, matrix.m10 * apertureCenter.x + matrix.m11 * apertureCenter.y + matrix.m12 * apertureCenter.z, matrix.m20 * apertureCenter.x + matrix.m21 * apertureCenter.y + matrix.m22 * apertureCenter.z);
            Vector3 translation = apertureCenter + shellAperture.Delta - mappedCenter;
            matrix.m03 = translation.x; matrix.m13 = translation.y; matrix.m23 = translation.z;
            return matrix;
        }

        // ─── SETUP, PER BUILDING, ON FIRST NEED ───

        internal static void EnsureOutsideInWallGroups(OutsideInBuildings.OutsideInBuilding outsideInBuilding)
        {
            if (outsideInBuilding.WallGroups != null && outsideInBuilding.WallBuiltFit == OutsideInPortals.OutsideInViewFit && outsideInBuilding.WallBuiltToward == OutsideInPortals.OutsideInViewTowardViewer
                && outsideInBuilding.WallBuiltPaired == outsideInBuilding.PairedCount && outsideInBuilding.WallBuiltCount == outsideInBuilding.Apertures.Count
                && outsideInBuilding.WallBuiltAcross == OutsideInWallSameAcross && outsideInBuilding.WallBuiltAlong == OutsideInWallSameAlong
                && outsideInBuilding.WallBuiltPlane == WallCameras.WallSamePlane && outsideInBuilding.WallBuiltSorted == WallCameras.WallGroupingSorted && outsideInBuilding.WallBuiltHand == OutsideInHandGroups) return;
            DestroyOutsideInWall(outsideInBuilding);

            int apertureCount = outsideInBuilding.Apertures.Count;
            outsideInBuilding.WallGroups = new List<OutsideInWallGroup>();
            outsideInBuilding.ApertureWallGroup = new int[apertureCount];
            outsideInBuilding.WallGrids = new OutsideInWallGrid[apertureCount];
            var maps = new Matrix4x4[apertureCount];
            var fits = new Vector2[apertureCount];
            var views = new ShellAperture[apertureCount];
            var valid = new bool[apertureCount];
            for (int index = 0; index < apertureCount; index++)
            {
                outsideInBuilding.ApertureWallGroup[index] = -1;
                var pane = outsideInBuilding.Apertures[index];
                // A window that is not a rectangle keeps its own camera: a wall camera draws one flat
                // rectangle over the whole group, with no outline to cut it to (ShapedViews.cs).
                if (!pane.Paired || pane.ViewFollows >= 0 || pane.Outline != null) continue;
                valid[index] = true;
                views[index] = OutsideInViewOf(pane);
                float viewFitAcross, viewFitUp;
                maps[index] = OutsideInBuildingToRoom(views[index], out viewFitAcross, out viewFitUp);
                fits[index] = new Vector2(viewFitAcross, viewFitUp);
            }
            int handMade = AddHandMadeViewInGroups(outsideInBuilding, apertureCount, valid, views);

            AddRuleViewInGroups(apertureCount, valid, outsideInBuilding, views, maps, fits);

            int grouped = 0, alone = 0;
            var report = new System.Text.StringBuilder();
            for (int groupIndex = 0; groupIndex < outsideInBuilding.WallGroups.Count; groupIndex++)
            {
                var group = outsideInBuilding.WallGroups[groupIndex];
                // Averaged field by field: the members agree to within the allowances above.
                var mean = Matrix4x4.identity;
                float memberWeight = 1f / group.Members.Count;
                mean.m00 = 0f; mean.m11 = 0f; mean.m22 = 0f;
                foreach (int memberIndex in group.Members)
                {
                    var memberMap = maps[memberIndex];
                    mean.m00 += memberMap.m00 * memberWeight; mean.m01 += memberMap.m01 * memberWeight; mean.m02 += memberMap.m02 * memberWeight; mean.m03 += memberMap.m03 * memberWeight;
                    mean.m10 += memberMap.m10 * memberWeight; mean.m11 += memberMap.m11 * memberWeight; mean.m12 += memberMap.m12 * memberWeight; mean.m13 += memberMap.m13 * memberWeight;
                    mean.m20 += memberMap.m20 * memberWeight; mean.m21 += memberMap.m21 * memberWeight; mean.m22 += memberMap.m22 * memberWeight; mean.m23 += memberMap.m23 * memberWeight;
                }
                group.BuildingToRoom = mean;
                group.FitAcross = 0f; group.FitUp = 0f;
                foreach (int memberIndex in group.Members) { group.FitAcross += fits[memberIndex].x * memberWeight; group.FitUp += fits[memberIndex].y * memberWeight; }
                if (group.Members.Count > 1) { grouped++; report.Append(grouped).Append(": ").Append(string.Join(",", group.Members)).Append(group.HideByName != null ? " (by hand, screen camera); " : "; "); }
                else alone++;
            }
            outsideInBuilding.WallBuiltFit = OutsideInPortals.OutsideInViewFit; outsideInBuilding.WallBuiltToward = OutsideInPortals.OutsideInViewTowardViewer;
            outsideInBuilding.WallBuiltPaired = outsideInBuilding.PairedCount; outsideInBuilding.WallBuiltCount = apertureCount;
            outsideInBuilding.WallBuiltAcross = OutsideInWallSameAcross; outsideInBuilding.WallBuiltAlong = OutsideInWallSameAlong; outsideInBuilding.WallBuiltPlane = WallCameras.WallSamePlane; outsideInBuilding.WallBuiltSorted = WallCameras.WallGroupingSorted;
            outsideInBuilding.WallBuiltHand = OutsideInHandGroups;
            ModLogger.Info($"[WALL-CAMERA-IN] {outsideInBuilding.InstanceId}: views into the room from outside: {grouped} wall cameras for grouped panes, {alone} panes alone on their own camera ({handMade} by hand from the building's row; allowance {OutsideInWallSameAcross * 100f:F1} cm sideways, {OutsideInWallSameAlong * 100f:F1} cm along, plane {WallCameras.WallSamePlane * 100f:F1} cm, {(WallCameras.WallGroupingSorted ? "sorted" : "by index")}; {(OutsideInWallMode == 0 ? "plane cameras" : "screen-aligned cameras, cut at the glass " + (OutsideInWallCutAtGlass ? "on" : "off"))}). Groups (pane numbers): {report}");
        }

        // The building's hand-made groups of windows seen from outside.
        private static int AddHandMadeViewInGroups(OutsideInBuildings.OutsideInBuilding outsideInBuilding, int apertureCount, bool[] valid, ShellAperture[] views)
        {
            // The building's hand-made groups first; the rules then group what is left.
            int handMade = 0;
            BuildingWindowOverride row;
            string shellName = outsideInBuilding.Instance != null && outsideInBuilding.Instance.Config != null ? outsideInBuilding.Instance.Config.ExteriorShellPrefabName : null;
            if (OutsideInHandGroups && BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row) && row.ViewInGroups != null)
            {
                foreach (var hand in row.ViewInGroups)
                {
                    if (hand == null || hand.Panes == null) continue;
                    var group = new OutsideInWallGroup { ScreenAligned = true, HideByName = hand.HideWhileRendering ?? new string[0], HandRow = hand };
                    foreach (int apertureIndex in hand.Panes)
                    {
                        if (apertureIndex < 0 || apertureIndex >= apertureCount || !valid[apertureIndex] || outsideInBuilding.ApertureWallGroup[apertureIndex] >= 0) continue;
                        if (group.Members.Count == 0) group.RoomOutward = views[apertureIndex].RoomOutward;
                        group.Members.Add(apertureIndex);
                        outsideInBuilding.ApertureWallGroup[apertureIndex] = outsideInBuilding.WallGroups.Count;
                    }
                    if (group.Members.Count == 0) continue;
                    outsideInBuilding.WallGroups.Add(group);
                    handMade++;
                }
            }
            return handMade;
        }

        // Groups the remaining windows that share a wall and nearly the same view into the room.
        private static void AddRuleViewInGroups(int apertureCount, bool[] valid, OutsideInBuildings.OutsideInBuilding outsideInBuilding, ShellAperture[] views, Matrix4x4[] maps, Vector2[] fits)
        {
            var groupingOrder = WallCameras.WallGroupingOrder(apertureCount, index => valid[index] && outsideInBuilding.ApertureWallGroup[index] < 0, index => views[index].Outward, index => Vector3.Dot(views[index].Center, views[index].Outward),
                                                  index => new Vector3(maps[index].m03, maps[index].m13, maps[index].m23));
            foreach (int index in groupingOrder)
            {
                float fitAcross = fits[index].x, fitUp = fits[index].y;
                int home = -1;
                for (int groupIndex = 0; groupIndex < outsideInBuilding.WallGroups.Count && home < 0; groupIndex++)
                {
                    var group = outsideInBuilding.WallGroups[groupIndex];
                    if (group.HideByName != null) continue;       // hand-made: its members are fixed
                    bool agrees = true;
                    for (int deepIndex = 0; deepIndex < group.Members.Count && agrees; deepIndex++)
                    {
                        int otherIndex = group.Members[deepIndex];
                        if (Vector3.Dot(views[otherIndex].Outward, views[index].Outward) < WallCameras.WALL_SAME_FACING
                            || Vector3.Dot(views[otherIndex].RoomOutward, views[index].RoomOutward) < WallCameras.WALL_SAME_FACING
                            || Mathf.Abs(fits[otherIndex].x - fitAcross) > OUTSIDE_IN_WALL_SAME_FIT || Mathf.Abs(fits[otherIndex].y - fitUp) > OUTSIDE_IN_WALL_SAME_FIT) { agrees = false; break; }
                        // One plane (WallCameras.WallSamePlane, WallCameras.cs), then one eye.
                        if (Mathf.Abs(Vector3.Dot(views[otherIndex].Center - views[index].Center, views[index].Outward)) > WallCameras.WallSamePlane) { agrees = false; break; }
                        // With the same map, the eye lands this far apart in the room.
                        Vector3 apart = new Vector3(maps[otherIndex].m03 - maps[index].m03, maps[otherIndex].m13 - maps[index].m13, maps[otherIndex].m23 - maps[index].m23);
                        float along = Vector3.Dot(apart, views[index].RoomOutward);
                        agrees = Mathf.Abs(along) <= OutsideInWallSameAlong
                              && (apart - views[index].RoomOutward * along).magnitude <= OutsideInWallSameAcross;
                    }
                    if (agrees) home = groupIndex;
                }
                if (home < 0)
                {
                    outsideInBuilding.WallGroups.Add(new OutsideInWallGroup { RoomOutward = views[index].RoomOutward });
                    home = outsideInBuilding.WallGroups.Count - 1;
                }
                outsideInBuilding.WallGroups[home].Members.Add(index);
                outsideInBuilding.ApertureWallGroup[index] = home;
            }
        }

        internal static void DestroyOutsideInWall(OutsideInBuildings.OutsideInBuilding outsideInBuilding)
        {
            if (outsideInBuilding == null) return;
            if (outsideInBuilding.WallGrids != null)
                foreach (var grid in outsideInBuilding.WallGrids)
                {
                    if (grid == null) continue;
                    if (grid.Mesh != null) Object.Destroy(grid.Mesh);
                    if (grid.Quad != null) Object.Destroy(grid.Quad);
                }
            outsideInBuilding.WallGrids = null;
            outsideInBuilding.WallGroups = null;
            outsideInBuilding.ApertureWallGroup = null;
            outsideInBuilding.Backdrops = null;
            // A room given back and borrowed again starts its views from nothing.
            outsideInBuilding.PaneLevel.Clear(); outsideInBuilding.PaneDrawnFrame.Clear(); outsideInBuilding.PaneWanted.Clear(); outsideInBuilding.PaneDrawnLastFrame.Clear();
        }

        // The same perspective with its near distance moved, far kept. Left as it was if the matrix is
        // not a plain perspective one or the new near would not be nearer than the far.
        private static Matrix4x4 WithNearDistance(Matrix4x4 proj, float near, float minimumNear)
        {
            if (Mathf.Abs(proj.m32 + 1f) > 1e-4f || Mathf.Abs(proj.m33) > 1e-4f) return proj;
            float depthScale = proj.m22, depthOffset = proj.m23;
            if (Mathf.Abs(depthScale - 1f) < 1e-6f || Mathf.Abs(depthScale + 1f) < 1e-6f) return proj;
            float oldNear = depthOffset / (depthScale - 1f), far = depthOffset / (depthScale + 1f);
            if (oldNear <= 0f || far <= oldNear) return proj;
            near = Mathf.Max(near, minimumNear);
            if (near >= far * 0.5f) return proj;
            proj.m22 = -(far + near) / (far - near);
            proj.m23 = -2f * far * near / (far - near);
            return proj;
        }

        // While a building's cameras are on, each window model is held at its detailed version so the far-away model's glass does not cover the view; released when they switch off.
        internal static void PinOutsideInWindowModels(OutsideInBuildings.OutsideInBuilding outsideInBuilding, bool pin)
        {
            if (!pin)
            {
                if (outsideInBuilding.PinnedWindowModels == null) return;
                foreach (var group in outsideInBuilding.PinnedWindowModels) if (group != null) group.ForceLOD(-1);
                outsideInBuilding.PinnedWindowModels = null;
                return;
            }
            if (outsideInBuilding.PinnedWindowModels != null || outsideInBuilding.PaneRenderers.Count == 0) return;
            outsideInBuilding.PinnedWindowModels = new List<LODGroup>();
            var seen = new HashSet<int>();
            foreach (var pane in outsideInBuilding.PaneRenderers)
            {
                if (pane == null) continue;
                var group = pane.GetComponentInParent<LODGroup>();
                if (group == null || !seen.Add(group.GetInstanceID())) continue;
                var lods = group.GetLODs();
                if (lods.Length < 2) continue;
                bool detailed = false;
                foreach (var renderer in lods[0].renderers) if (renderer != null && renderer.GetInstanceID() == pane.GetInstanceID()) { detailed = true; break; }
                if (!detailed) continue;
                group.ForceLOD(0);
                outsideInBuilding.PinnedWindowModels.Add(group);
            }
        }

        // The room's painted outside (GLB_GlowExt backdrop) is switched off only while a view-in camera renders.
        internal static List<Renderer> OutsideInBackdrops(OutsideInBuildings.OutsideInBuilding outsideInBuilding)
        {
            if (outsideInBuilding.Backdrops != null) return outsideInBuilding.Backdrops;
            outsideInBuilding.Backdrops = new List<Renderer>();
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                for (int deepIndex = 0; deepIndex < materials.Length; deepIndex++)
                {
                    var material = materials[deepIndex];
                    if (material == null || !material.name.StartsWith(WindowOpenings.BACKDROP_MATERIAL_PREFIX)) continue;
                    outsideInBuilding.Backdrops.Add(renderer);
                    break;
                }
            }
            return outsideInBuilding.Backdrops;
        }

        // Switches off the enabled ones and remembers them in `off`, for SwitchBackOn.
        internal static void SwitchOffForViewIn(List<Renderer> renderers, List<Renderer> off)
        {
            if (renderers == null) return;
            for (int index = 0; index < renderers.Count; index++)
            {
                var renderer = renderers[index];
                if (renderer != null && renderer.enabled) { renderer.enabled = false; off.Add(renderer); }
            }
        }

        internal static void SwitchBackOn(List<Renderer> off)
        {
            for (int index = 0; index < off.Count; index++) if (off[index] != null) off[index].enabled = true;
            off.Clear();
        }

        private static OutsideInWallGrid EnsureOutsideInWallGrid(OutsideInBuildings.OutsideInBuilding outsideInBuilding, int index, ShellAperture shellAperture)
        {
            var grid = outsideInBuilding.WallGrids[index];
            if (grid != null && grid.Quad != null && !grid.Plain) return grid;
            if (grid != null)
            {
                if (grid.Mesh != null) Object.Destroy(grid.Mesh);
                if (grid.Quad != null) Object.Destroy(grid.Quad);
            }
            grid = new OutsideInWallGrid();
            // The pane's plane, exactly where RenderOutsideInPane puts its quad (recess is 0).
            float recess = Mathf.Max(OutsideInPortals.OutsideInWindowRecess, 0f);
            Vector3 planeCenter = shellAperture.Center - shellAperture.Outward * recess;
            Vector3 corner = planeCenter - shellAperture.Right * (shellAperture.Width * 0.5f) - shellAperture.Up * (shellAperture.Height * 0.5f);
            grid.Mesh = WallCameras.BuildScreenGridMesh(corner, shellAperture.Right * shellAperture.Width, shellAperture.Up * shellAperture.Height, out grid.VertexXs, out grid.VertexYs, out grid.VertexZs, out grid.TextureCoordinates);
            grid.UVF = new float[grid.VertexXs.Length * 2];

            grid.Quad = new GameObject("SI_OutsideInWallGrid");
            grid.Quad.layer = WindowPortals.WINDOW_PORTAL_QUAD_LAYER;
            grid.Quad.AddComponent<MeshFilter>().sharedMesh = grid.Mesh;
            grid.Renderer = grid.Quad.AddComponent<MeshRenderer>();
            grid.Renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            grid.Renderer.receiveShadows = false;
            grid.Renderer.motionVectorGenerationMode = MotionVectorGenerationMode.Object;   // see OutsideInPortals.EnsureOutsideInSlot
            grid.Renderer.enabled = false;
            outsideInBuilding.WallGrids[index] = grid;
            return grid;
        }

        // A hand-made group's room objects, by name: the name itself or one of its "(n)" clones.
        private static void FindOutsideInWallHiddenByName(OutsideInBuildings.OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            group.Hidden = new List<Renderer>();
            if (group.HideByName == null) return;
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null) continue;
                string name = renderer.gameObject.name;
                foreach (var wanted in group.HideByName)
                {
                    if (string.IsNullOrEmpty(wanted)) continue;
                    if (IsNameOrClone(name, wanted)) { group.Hidden.Add(renderer); break; }
                }
            }
            FindNearestCopyPieces(outsideInBuilding, group);
        }

        private static bool IsNameOrClone(string name, string wanted)
        {
            return name == wanted || (name.StartsWith(wanted) && name.Length > wanted.Length + 2 && name[wanted.Length] == ' ' && name[wanted.Length + 1] == '(');
        }

        // For a hand-made group, picks the room piece named with the middle nearest the group's glass; its named children are hidden and its named materials cleared while the group renders.
        private static void FindNearestCopyPieces(OutsideInBuildings.OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            group.ClearOn = null; group.ClearSlots = null;
            var hand = group.HandRow;
            if (hand == null || string.IsNullOrEmpty(hand.NearestCopyOf)) return;

            Vector3 glass = Vector3.zero; int counted = 0;
            foreach (int memberIndex in group.Members)
                if (memberIndex < outsideInBuilding.ApertureOpenings.Count) { glass += outsideInBuilding.ApertureOpenings[memberIndex].GlassCenter; counted++; }
            if (counted == 0) return;
            glass /= counted;

            Renderer copy = null; float best = float.MaxValue;
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null || !IsNameOrClone(renderer.gameObject.name, hand.NearestCopyOf)) continue;
                float squaredDistance = (renderer.bounds.center - glass).sqrMagnitude;
                if (squaredDistance < best) { best = squaredDistance; copy = renderer; }
            }
            if (copy == null)
            {
                ModLogger.Info($"[WALL-CAMERA-IN] {outsideInBuilding.InstanceId}: the room piece '{hand.NearestCopyOf}' was not found, so its frames will not be hidden.");
                return;
            }

            int children = 0;
            if (hand.NearestCopyHideChildren != null)
                for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
                {
                    var renderer = outsideInBuilding.Relayered[index];
                    if (renderer == null || renderer.transform.parent != copy.transform) continue;
                    foreach (var wanted in hand.NearestCopyHideChildren)
                        if (!string.IsNullOrEmpty(wanted) && IsNameOrClone(renderer.gameObject.name, wanted)) { group.Hidden.Add(renderer); children++; break; }
                }

            var slots = new List<int>();
            if (hand.NearestCopyClearMaterials != null)
            {
                var materials = copy.sharedMaterials;
                for (int slotIndex = 0; slotIndex < materials.Length; slotIndex++)
                {
                    if (materials[slotIndex] == null) continue;
                    foreach (var wanted in hand.NearestCopyClearMaterials)
                        if (!string.IsNullOrEmpty(wanted) && IsNameOrClone(materials[slotIndex].name, wanted)) { slots.Add(slotIndex); break; }
                }
            }
            if (slots.Count > 0 && outsideInBuilding.HiddenPaneMaterial != null) { group.ClearOn = copy; group.ClearSlots = slots.ToArray(); }
            ModLogger.Info($"[WALL-CAMERA-IN] {outsideInBuilding.InstanceId}: hand-made group ({string.Join(",", group.Members)}): nearest copy {copy.gameObject.name}, {children} of its pieces switched off and {(group.ClearOn != null ? slots.Count : 0)} of its materials drawn clear while it renders{(slots.Count > 0 && outsideInBuilding.HiddenPaneMaterial == null ? " (NOT cleared: the transparent material is missing)" : "")}.");
        }

        // Draws ClearOn with its ClearSlots transparent; returns what to put back, or null.
        private static Il2CppReferenceArray<Material> ClearNearestCopy(OutsideInBuildings.OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            if (group.ClearOn == null || group.ClearSlots == null || outsideInBuilding.HiddenPaneMaterial == null) return null;
            var saved = group.ClearOn.sharedMaterials;
            var swapped = new Material[saved.Length];
            for (int slotIndex = 0; slotIndex < saved.Length; slotIndex++) swapped[slotIndex] = saved[slotIndex];
            foreach (int slot in group.ClearSlots) if (slot < swapped.Length) swapped[slot] = outsideInBuilding.HiddenPaneMaterial;
            group.ClearOn.sharedMaterials = swapped;
            return saved;
        }

        // The room's pieces wholly on the viewer's side of any member's window, near it; Renderer.bounds misses a turned room, so hand-made groups name their objects.
        private static void FindOutsideInWallHidden(OutsideInBuildings.OutsideInBuilding outsideInBuilding, OutsideInWallGroup group)
        {
            group.Hidden = new List<Renderer>();
            Vector3 outward = group.RoomOutward;
            for (int index = 0; index < outsideInBuilding.Relayered.Count; index++)
            {
                var renderer = outsideInBuilding.Relayered[index];
                if (renderer == null) continue;
                Bounds bounds = renderer.bounds;
                float ext = Mathf.Abs(bounds.extents.x * outward.x) + Mathf.Abs(bounds.extents.y * outward.y) + Mathf.Abs(bounds.extents.z * outward.z);
                foreach (int memberIndex in group.Members)
                {
                    var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                    Vector3 glass = shellAperture.Center + shellAperture.Delta;
                    if (Vector3.Dot(bounds.center - glass, outward) - ext <= 0.05f) continue;
                    if ((bounds.center - glass).magnitude > OUTSIDE_IN_WALL_HIDE_REACH) continue;
                    group.Hidden.Add(renderer);
                    break;
                }
            }
        }

        // ─── EVERY FRAME, IN THE MOD'S TICK: WHICH GROUPS GET A SLOT ───

        internal static void BeginOutsideInWallFrame()
        {
            if (s_OutsideInSlotWallBuilding == null || s_OutsideInSlotWallBuilding.Length != OutsideInPortals.s_OutsideInSlotCount)
            {
                s_OutsideInSlotWallBuilding = new OutsideInBuildings.OutsideInBuilding[OutsideInPortals.s_OutsideInSlotCount];
                s_OutsideInSlotWallGroup = new int[OutsideInPortals.s_OutsideInSlotCount];
            }
            for (int deepIndex = 0; deepIndex < s_OutsideInSlotWallGroup.Length; deepIndex++) { s_OutsideInSlotWallBuilding[deepIndex] = null; s_OutsideInSlotWallGroup[deepIndex] = -1; }
            s_OutsideInWallFrame = Time.frameCount;
        }

        // 1: the pane's group took this slot. 0: grouped but takes no slot. -1: not grouped, the per-pane camera draws it.
        internal static int ClaimOutsideInWallSlot(OutsideInBuildings.OutsideInBuilding outsideInBuilding, int index, int slot, bool wanted)
        {
            EnsureOutsideInWallGroups(outsideInBuilding);
            int groupIndex = outsideInBuilding.ApertureWallGroup[index];
            if (groupIndex < 0) return -1;
            var group = outsideInBuilding.WallGroups[groupIndex];
            if (group.Members.Count < 2) return -1;
            if (s_OutsideInWallFaulted || group.ClaimedFrame == Time.frameCount) return 0;
            if (!OutsideInPaneOnScreen(OutsideInViewOf(outsideInBuilding.Apertures[index]))) return 0;

            group.ClaimedFrame = Time.frameCount;
            OutsideInPortals.HideOutsideInSlot(slot);
            s_OutsideInSlotWallBuilding[slot] = outsideInBuilding;
            s_OutsideInSlotWallGroup[slot] = groupIndex;
            // The group fades as one: every member takes the claiming pane's level and wish.
            float level = ViewFade.OutsideInPaneLevel(outsideInBuilding, index);
            while (outsideInBuilding.PaneLevel.Count < outsideInBuilding.Apertures.Count) outsideInBuilding.PaneLevel.Add(0f);
            foreach (int memberIndex in group.Members)
            {
                if (memberIndex < outsideInBuilding.WasDrawn.Count) outsideInBuilding.WasDrawn[memberIndex] = true;
                ViewFade.MarkOutsideInPaneDrawn(outsideInBuilding, memberIndex, wanted);
                outsideInBuilding.PaneLevel[memberIndex] = level;
            }
            if (OutsideInWallMode == 0 && !group.ScreenAligned)
            {
                // The plane camera draws now, in the tick; a hand-made group is screen-aligned and drawn in the postfix instead.
                s_OutsideInSlotWallGroup[slot] = -1;
                s_OutsideInSlotWallBuilding[slot] = null;
                Camera main = GameManager.GetMainCamera();
                if (main != null) RenderOutsideInPlaneGroup(outsideInBuilding, group, slot, main, main.transform.position);
            }
            return 1;
        }

        // Leaves the visible part of the pane in WindowPortals.s_WindowPortalPoly.
        private static bool OutsideInPaneOnScreen(ShellAperture shellAperture)
        {
            float recess = Mathf.Max(OutsideInPortals.OutsideInWindowRecess, 0f);
            Vector3 planeCenter = shellAperture.Center - shellAperture.Outward * recess;
            Vector3 firstPoint = planeCenter - shellAperture.Right * (shellAperture.Width * 0.5f) - shellAperture.Up * (shellAperture.Height * 0.5f);
            WindowPortals.s_WindowPortalPoly.Clear();
            WindowPortals.s_WindowPortalPoly.Add(firstPoint);
            WindowPortals.s_WindowPortalPoly.Add(firstPoint + shellAperture.Right * shellAperture.Width);
            WindowPortals.s_WindowPortalPoly.Add(firstPoint + shellAperture.Right * shellAperture.Width + shellAperture.Up * shellAperture.Height);
            WindowPortals.s_WindowPortalPoly.Add(firstPoint + shellAperture.Up * shellAperture.Height);
            for (int index = 0; index < WindowPortals.s_WindowPortalPlanes.Length; index++)
            {
                WindowPortals.ClipWindowPortalPolygon(WindowPortals.s_WindowPortalPoly, WindowPortals.s_WindowPortalPolyB, WindowPortals.s_WindowPortalPlanes[index]);
                WindowPortals.s_WindowPortalPoly.Clear();
                for (int deepIndex = 0; deepIndex < WindowPortals.s_WindowPortalPolyB.Count; deepIndex++) WindowPortals.s_WindowPortalPoly.Add(WindowPortals.s_WindowPortalPolyB[deepIndex]);
                if (WindowPortals.s_WindowPortalPoly.Count == 0) return false;
            }
            return WindowPortals.s_WindowPortalPoly.Count >= 3;
        }

        // ─── EVERY FRAME, FROM THE POSTFIX ON vp_FPSCamera.LateUpdate: DRAW THEM ───

        internal static void TickOutsideInWallCameras()
        {
            // Last frame's grids off first, whatever happens below.
            for (int index = 0; index < s_OutsideInWallShown.Count; index++) if (s_OutsideInWallShown[index] != null) s_OutsideInWallShown[index].enabled = false;
            s_OutsideInWallShown.Clear();

            if (s_OutsideInWallFaulted || s_OutsideInWallFrame != Time.frameCount || OutsideInPortals.s_OutsideInCams == null || s_OutsideInSlotWallGroup == null) return;
            var bound = OutsideInBuildings.s_OutsideIn;
            try
            {
                for (int slot = 0; slot < s_OutsideInSlotWallGroup.Length && slot < OutsideInPortals.s_OutsideInSlotCount; slot++)
                {
                    var outsideInBuilding = s_OutsideInSlotWallBuilding[slot];
                    int groupIndex = s_OutsideInSlotWallGroup[slot];
                    if (outsideInBuilding == null || groupIndex < 0 || !outsideInBuilding.Borrowed || outsideInBuilding.WallGroups == null || groupIndex >= outsideInBuilding.WallGroups.Count || !OutsideInBuildings.s_OutsideInBuildings.Contains(outsideInBuilding)) continue;
                    OutsideInBuildings.BindOutsideIn(outsideInBuilding);
                    DrawOutsideInWallGroup(outsideInBuilding, outsideInBuilding.WallGroups[groupIndex], slot);
                }
            }
            catch (System.Exception exception)
            {
                s_OutsideInWallFaulted = true;
                for (int index = 0; index < s_OutsideInWallShown.Count; index++) if (s_OutsideInWallShown[index] != null) s_OutsideInWallShown[index].enabled = false;
                s_OutsideInWallShown.Clear();
                ModLogger.ErrorOnce("[WALL-CAMERA-IN] The wall cameras for the views into rooms failed and are off until the game is restarted; those windows show the dark backing", exception);
            }
            finally { OutsideInBuildings.BindOutsideIn(bound); }
        }

        private static void DrawOutsideInWallGroup(OutsideInBuildings.OutsideInBuilding outsideInBuilding, OutsideInWallGroup group, int slot)
        {
            Camera main = GameManager.GetMainCamera();
            if (main == null) return;
            Vector3 eye = main.transform.position;
            Matrix4x4 view = main.worldToCameraMatrix, proj = main.projectionMatrix;
            Matrix4x4 viewProjection = proj * view;
            int screenWidth = Screen.width, screenHeight = Screen.height;

            // The screen rectangle round the members on screen.
            float minimumScreenX = float.MaxValue, maximumScreenX = float.MinValue, minimumScreenY = float.MaxValue, maximumScreenY = float.MinValue;
            s_OutsideInWallOnScreen.Clear();
            float nearestGlass = float.MaxValue;     // depth along the gaze of the nearest visible glass
            foreach (int memberIndex in group.Members)
            {
                var shellAperture = OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]);
                if (Vector3.Dot(eye - shellAperture.Center, shellAperture.Outward) <= OutsideInPortals.OUTSIDE_IN_MINIMUM_EYE_DISTANCE) continue;
                if (!OutsideInPaneOnScreen(shellAperture)) continue;
                s_OutsideInWallOnScreen.Add(memberIndex);
                for (int pointIndex = 0; pointIndex < WindowPortals.s_WindowPortalPoly.Count; pointIndex++)
                {
                    Vector3 point = WindowPortals.s_WindowPortalPoly[pointIndex];
                    Vector4 clip = viewProjection * new Vector4(point.x, point.y, point.z, 1f);
                    if (clip.w > 1e-5f && clip.w < nearestGlass) nearestGlass = clip.w;
                    if (clip.w <= 1e-5f) continue;
                    float screenX = (clip.x / clip.w * 0.5f + 0.5f) * screenWidth, screenY = (clip.y / clip.w * 0.5f + 0.5f) * screenHeight;
                    if (screenX < minimumScreenX) minimumScreenX = screenX; if (screenX > maximumScreenX) maximumScreenX = screenX;
                    if (screenY < minimumScreenY) minimumScreenY = screenY; if (screenY > maximumScreenY) maximumScreenY = screenY;
                }
            }
            if (s_OutsideInWallOnScreen.Count == 0 || maximumScreenX <= minimumScreenX || maximumScreenY <= minimumScreenY) return;

            int pixelLeft = Mathf.Max(0, Mathf.FloorToInt(minimumScreenX) - WallCameras.WALL_SCREEN_MARGIN), pixelBottom = Mathf.Max(0, Mathf.FloorToInt(minimumScreenY) - WallCameras.WALL_SCREEN_MARGIN);
            int pixelRight = Mathf.Min(screenWidth, Mathf.CeilToInt(maximumScreenX) + WallCameras.WALL_SCREEN_MARGIN), pixelTop = Mathf.Min(screenHeight, Mathf.CeilToInt(maximumScreenY) + WallCameras.WALL_SCREEN_MARGIN);
            if (pixelRight <= pixelLeft || pixelTop <= pixelBottom) return;

            var current = OutsideInPortals.s_OutsideInTargets[slot];
            int textureWidth = WallCameras.WallTargetSize(pixelRight - pixelLeft, current != null ? current.width : 0);
            int textureHeight = WallCameras.WallTargetSize(pixelTop - pixelBottom, current != null ? current.height : 0);
            if (!OutsideInPortals.EnsureOutsideInSlot(slot, main, textureWidth, textureHeight)) return;
            Camera camera = OutsideInPortals.s_OutsideInCams[slot];
            var slotQuad = OutsideInPortals.s_OutsideInQuads[slot];
            if (slotQuad != null) { var meshRenderer = slotQuad.GetComponent<MeshRenderer>(); if (meshRenderer != null) meshRenderer.enabled = false; }

            float clipLeft = pixelLeft / (float)screenWidth * 2f - 1f, clipRight = (pixelLeft + textureWidth) / (float)screenWidth * 2f - 1f;
            float clipBottom = pixelBottom / (float)screenHeight * 2f - 1f, clipTop = (pixelBottom + textureHeight) / (float)screenHeight * 2f - 1f;
            Matrix4x4 narrow = Matrix4x4.identity;
            narrow.m00 = 2f / (clipRight - clipLeft); narrow.m03 = -(clipLeft + clipRight) / (clipRight - clipLeft);
            narrow.m11 = 2f / (clipTop - clipBottom); narrow.m13 = -(clipBottom + clipTop) / (clipTop - clipBottom);

            Matrix4x4 map = group.BuildingToRoom;
            Vector3 roomEye = map.MultiplyPoint3x4(eye);
            Vector3 roomForward = map.MultiplyVector(main.transform.forward), roomUp = map.MultiplyVector(main.transform.up);
            camera.transform.SetPositionAndRotation(roomEye, Quaternion.LookRotation(roomForward, roomUp));
            // ORDER MATTERS: these reset an explicit projection matrix, so they go first.
            camera.fieldOfView = WindowPortals.s_FrustumCapturedLate ? WindowPortals.s_LateFieldOfView : main.fieldOfView;
            camera.aspect = main.aspect;
            camera.nearClipPlane = main.nearClipPlane;
            camera.farClipPlane = OutsideInPortals.OUTSIDE_IN_FAR_CLIP;
            camera.worldToCameraMatrix = view * map.inverse;
            camera.projectionMatrix = narrow * (OutsideInWallCutAtGlass ? WithNearDistance(proj, nearestGlass - 0.005f, main.nearClipPlane) : proj);
            ViewMotionVectors.TellTaaHowViewMoves(camera, main, map.inverse);   // see ViewMotionVectors.cs

            foreach (int memberIndex in s_OutsideInWallOnScreen)
            {
                var grid = EnsureOutsideInWallGrid(outsideInBuilding, memberIndex, OutsideInViewOf(outsideInBuilding.Apertures[memberIndex]));
                WallCameras.WriteScreenGridUVs(grid.VertexXs, grid.VertexYs, grid.VertexZs, grid.UVF, grid.TextureCoordinates, viewProjection, screenWidth, screenHeight, pixelLeft, pixelBottom, textureWidth, textureHeight);
                grid.Mesh.uv = grid.TextureCoordinates;
                ViewFade.ApplyViewFade(grid.Renderer, slot, ViewFade.OutsideInPaneLevel(outsideInBuilding, memberIndex));
                grid.Renderer.enabled = true;
                s_OutsideInWallShown.Add(grid.Renderer);
                ViewMotionVectors.TellTaaWhichSheet(camera, grid.Renderer);
            }

            if (group.Hidden == null) { if (group.HideByName != null) FindOutsideInWallHiddenByName(outsideInBuilding, group); else FindOutsideInWallHidden(outsideInBuilding, group); }
            s_OutsideInWallSwitchedOff.Clear();
            var savedMode = RenderSettings.ambientMode;
            var savedLight = RenderSettings.ambientLight;
            Il2CppReferenceArray<Material> clearedFrom = null;
            try
            {
                SwitchOffForViewIn(group.Hidden, s_OutsideInWallSwitchedOff);
                SwitchOffForViewIn(OutsideInBackdrops(outsideInBuilding), s_OutsideInWallSwitchedOff);
                clearedFrom = ClearNearestCopy(outsideInBuilding, group);
                OutsideInPortals.ApplyOutsideInAmbient(outsideInBuilding);
                camera.cullingMask = 1 << outsideInBuilding.Layer;
                camera.Render();
            }
            finally
            {
                RenderSettings.ambientMode = savedMode; RenderSettings.ambientLight = savedLight; OutsideInPortals.RestoreOutsideInLightingStrength();
                if (clearedFrom != null && group.ClearOn != null) group.ClearOn.sharedMaterials = clearedFrom;
                SwitchBackOn(s_OutsideInWallSwitchedOff);
            }
        }
    }
}
