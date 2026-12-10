using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class CoverLayers
    {
        // The frost and snow drawn on the glass of the room the player is in (prototype notes: Tools/WindowFrostPrototype.md).
        // Replaces the game's painted frost; the cover comes from WindowCover.cs.
        public static bool WindowCoverLayers = true;

        // The player's setting. Off: no growth and no banks; only a cleaned pane is drawn by the layers.
        internal static bool WindowCoverBuildUp => SeamlessInteriorsMod.s_PrefWindowFrostSnowBuildUp == null || SeamlessInteriorsMod.s_PrefWindowFrostSnowBuildUp.Value;

        internal const int COVER_FROST_SIZE = 512;
        // How far the cover must move before the frost texture or the snow bank is made again.
        internal const float COVER_FROST_STEP = 1f / 256f;
        internal const float COVER_SNOW_STEP = 1f / 256f;

        // The snow bank outside each pane: metres and shape factors.
        internal const int BANK_COLUMNS = 48, BANK_ROWS = 8, BANK_ROUND_ROWS = 5;
        // How far at most the rounded outer face bulges past the top's edge.
        internal const float BANK_ROUND_REACH = 0.016f;
        internal const float BANK_DEPTH = 0.018f, BANK_SLUMP = 0.45f;
        // Seen from the room, a 1.8 cm bank read as a thin cut-out: a 10 cm mound with a gentle top.
        private const float BANK_ROOM_VIEW_DEPTH = 0.075f, BANK_ROOM_VIEW_REACH = 0.025f, BANK_ROOM_VIEW_SLUMP = 0.12f;
        // Texture per metre, as the buildings' own snow is laid (0.09; at 2 the blots of the texture showed).
        internal const float BANK_TEXTURE_COORDINATE_SCALE = 0.09f;
        internal const float BANK_SIDE_WIDTH = 0.15f, BANK_SIDE_RISE = 0.35f, BANK_TOP_GAPS = 0.08f, BANK_DRIFT = 2.5f;
        // The pane bottom tucks this far under its bar, and a pane under another one hides this much of its top behind the bar.
        internal const float BANK_TUCK = 0.03f, BANK_UNDER_BAR = 0.10f;
        // The view must stand at least this far out for the bank to fit in front of it.
        internal const float COVER_BANK_OUTSIDE_NEEDS = 0.004f + BANK_DEPTH + BANK_ROUND_REACH;
        // A bank on the room side: its depth, all of it behind the frost moved this far into the room.
        private const float COVER_ROOM_SIDE_FROST_IN = 0.014f, COVER_ROOM_SIDE_STAND_OFF = 0.0005f;
        private const float COVER_ROOM_SIDE_DEPTH = 0.007f, COVER_ROOM_SIDE_REACH = 0.005f;

        internal static readonly List<WindowCoverLayer> s_CoverLayers = new List<WindowCoverLayer>();
        internal static string s_CoverLayersInstance;
        internal static int s_CoverLayersBuilt;
        private static float s_CoverNextTick;
        internal static bool s_CoverDirty;
        // The room the layers failed in; another room or save tries again.
        private static string s_CoverFailedIn;

        // Plain managed math, since Mathf and Color calls cross into the game per call; AggressiveOptimization (512) is set by value.
        internal const MethodImplOptions CoverOptimised = (MethodImplOptions)512;

        internal static float ClampToUnit(float inputValue) { return inputValue < 0f ? 0f : (inputValue > 1f ? 1f : inputValue); }
        internal static float CLerp(float start, float end, float fraction) { return start + (end - start) * fraction; }
        internal static int FloorToWholeNumber(float inputValue) { int index = (int)inputValue; return inputValue < index ? index - 1 : index; }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        internal static float CoverHash(int gridX, int gridY)
        {
            unchecked { int hash = gridX * 374761393 + gridY * 668265263; hash = (hash ^ (hash >> 13)) * 1274126177; return ((hash ^ (hash >> 16)) & 0xffff) / 65535f; }
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        private static float CoverNoise(float coordinateX, float coordinateY)
        {
            int cellX = FloorToWholeNumber(coordinateX), cellY = FloorToWholeNumber(coordinateY);
            float fractionX = coordinateX - cellX, fractionY = coordinateY - cellY;
            fractionX = fractionX * fractionX * (3 - 2 * fractionX); fractionY = fractionY * fractionY * (3 - 2 * fractionY);
            return CLerp(CLerp(CoverHash(cellX, cellY), CoverHash(cellX + 1, cellY), fractionX), CLerp(CoverHash(cellX, cellY + 1), CoverHash(cellX + 1, cellY + 1), fractionX), fractionY);
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        internal static float CoverFbm(float coordinateX, float coordinateY, int octaves)
        {
            float total = 0, amp = 0.5f, norm = 0;
            for (int index = 0; index < octaves; index++) { total += CoverNoise(coordinateX, coordinateY) * amp; norm += amp; coordinateX = coordinateX * 2.03f + 17.1f; coordinateY = coordinateY * 2.03f + 9.7f; amp *= 0.5f; }
            return total / norm;
        }

        // The glass's own rectangle: its renderers' bounds laid on the opening's right and up.
        private static bool CoverRectangle(InteriorWindowOpening opening, out Vector3 center, out float width, out float height)
        {
            center = opening.GlassCenter; width = 0f; height = 0f;
            // A band's windows share one glass object, so each window uses its own measured rectangle.
            if (opening.FromBand && opening.GlassWidth > 0f && opening.GlassHeight > 0f)
            {
                width = opening.GlassWidth; height = opening.GlassHeight;
                return true;
            }
            if (opening.Glass == null || opening.Glass.Count == 0) return false;
            float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
            bool any = false;
            for (int glassIndex = 0; glassIndex < opening.Glass.Count; glassIndex++)
            {
                var renderer = opening.Glass[glassIndex];
                if (renderer == null) continue;
                var glassBounds = renderer.bounds;
                for (int innerIndex = 0; innerIndex < 8; innerIndex++)
                {
                    var cornerPoint = new Vector3((innerIndex & 1) == 0 ? glassBounds.min.x : glassBounds.max.x, (innerIndex & 2) == 0 ? glassBounds.min.y : glassBounds.max.y, (innerIndex & 4) == 0 ? glassBounds.min.z : glassBounds.max.z) - opening.GlassCenter;
                    float rightCoordinate = Vector3.Dot(cornerPoint, opening.Right), upCoordinate = Vector3.Dot(cornerPoint, opening.Up);
                    minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                    any = true;
                }
            }
            if (!any) return false;
            // Some glass meshes run on below the frame behind the wall (Camp Office LakeCabinGlassB);
            // the game's own snow slab sits only in the frame, so its bottom is the pane's bottom.
            if (opening.Frost != null)
            {
                float slabMinimumUp = float.MaxValue;
                for (int frostIndex = 0; frostIndex < opening.Frost.Count; frostIndex++)
                {
                    var slab = opening.Frost[frostIndex];
                    if (slab == null) continue;
                    var frostBounds = slab.bounds;
                    for (int innerIndex = 0; innerIndex < 8; innerIndex++)
                    {
                        var frostCornerPoint = new Vector3((innerIndex & 1) == 0 ? frostBounds.min.x : frostBounds.max.x, (innerIndex & 2) == 0 ? frostBounds.min.y : frostBounds.max.y, (innerIndex & 4) == 0 ? frostBounds.min.z : frostBounds.max.z) - opening.GlassCenter;
                        slabMinimumUp = Mathf.Min(slabMinimumUp, Vector3.Dot(frostCornerPoint, opening.Up));
                    }
                }
                if (slabMinimumUp > minimumUp + 0.05f && slabMinimumUp < maximumUp - 0.2f) minimumUp = slabMinimumUp;
            }
            width = maximumRight - minimumRight; height = maximumUp - minimumUp;
            center = opening.GlassCenter + opening.Right * ((minimumRight + maximumRight) * 0.5f) + opening.Up * ((minimumUp + maximumUp) * 0.5f);
            // One glass mesh for the whole building (Community Hall's STR_CommunityHallA_GlassWin): its bounds
            // are the building's, 23 m across. The opening's own measure is the window then.
            float ownWidth = opening.GlassWidth > 0f ? opening.GlassWidth : opening.Width;
            float ownHeight = opening.GlassHeight > 0f ? opening.GlassHeight : opening.Height;
            if (ownWidth > 0.05f && ownHeight > 0.05f && (width > ownWidth * 1.5f + 0.1f || height > ownHeight * 1.5f + 0.1f))
            {
                width = ownWidth; height = ownHeight; center = opening.GlassCenter;
            }
            return width > 0.05f && height > 0.05f;
        }

        private static GameObject CoverQuad(string name, Material material, Vector3 center, Vector3 right, Vector3 up, Vector3 inward, float width, float height)
        {
            var gameObject = new GameObject(name);
            var mesh = new Mesh();
            Vector3 halfRight = right * (width * 0.5f), halfUp = up * (height * 0.5f);
            mesh.vertices = new[] { center - halfRight - halfUp, center + halfRight - halfUp, center - halfRight + halfUp, center + halfRight + halfUp };
            mesh.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 0, 1, 2, 1, 3, 2 };
            mesh.normals = new[] { inward, inward, inward, inward };
            mesh.RecalculateBounds();
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return gameObject;
        }

        private static WindowCoverLayer BuildCoverLayer(int index)
        {
            long perf = PerfProbe.Begin();
            try { return BuildCoverLayerTimed(index); } finally { PerfProbe.End(PerfSection.CoverBuild, perf); }
        }

        private static WindowCoverLayer BuildCoverLayerTimed(int index)
        {
            var opening = WindowPortals.s_WindowPortalOpenings[index];
            Vector3 center; float width, height;
            if (!CoverRectangle(opening, out center, out width, out height)) return null;
            center += opening.Outward * opening.CoverOut;

            // Seeded by the building's window where there is one, so the outside shows the same frost and snow.
            int window = index < WindowPortals.s_WindowPortalSpot.Count ? WindowPortals.s_WindowPortalSpot[index] : -1;
            var layer = new WindowCoverLayer { Opening = index, Seed = window >= 0 ? window : 100 + index };

            // Where the outdoor view stands in front of the bank, the bank moves to the room side behind the frost and faces the room.
            Vector3 portal = opening.PortalCenter != Vector3.zero ? opening.PortalCenter : opening.GlassCenter + opening.Outward * opening.PortalOffsetLocal;
            bool roomSide = Vector3.Dot(portal - center, opening.Outward) < COVER_BANK_OUTSIDE_NEEDS;
            float frostIn = roomSide ? COVER_ROOM_SIDE_FROST_IN : 0.008f;
            if (!MakeCoverFrost(layer, "SeamlessInteriors_WindowFrost_" + index, center - opening.Outward * frostIn, opening.Right, opening.Up, -opening.Outward,
                                width, height, WindowPortals.WINDOW_VIEW_OUT_FROST_QUEUE + 2)) return null;

            // Snow is a real bank outside the glass in the game's own window snow; drawn flat on the glass
            // it looked like a cut-out from the side.
            layer.Center = center; layer.Right = opening.Right; layer.Up = opening.Up; layer.Outward = opening.Outward;
            layer.Panes = CoverPanes(opening, center, width, height);
            if (HallWindows.IsHallWindow(opening)) HallWindowSquaring.JoinNarrowHallUpperPanes(layer.Panes);
            if (WindowClearing.CleansLowerThirdOnly(WindowPortals.s_WindowPortalInstanceId, window))
            {
                // The frost's own rectangle need not be the glass's: the cut is placed on the glass.
                float glassHeight = opening.GlassHeight > 0f ? opening.GlassHeight : opening.Height;
                float cutUp = Vector3.Dot(opening.GlassCenter - center, opening.Up) - glassHeight * 0.5f + glassHeight * WindowClearing.CLEAN_REACH_FRACTION;
                layer.CleanTop = Mathf.Clamp01(cutUp / height + 0.5f);
            }
            // A shaped pane's frost stops at its glass.
            Vector3 offset = center - opening.GlassCenter;
            layer.FrostMask = ShapedGlass.ShapedGlassFrostMask(opening, layer.FrostSize, Vector3.Dot(offset, opening.Right), Vector3.Dot(offset, opening.Up), width, height, false);
            if (roomSide)
            {
                // Turned half round on its upright: across and out both reverse, so the panes are read mirrored.
                layer.Right = -opening.Right; layer.Outward = -opening.Outward;
                foreach (var pane in layer.Panes) { float left = pane[0]; pane[0] = -pane[1]; pane[1] = -left; }
                layer.BankStandOff = COVER_ROOM_SIDE_STAND_OFF;
                layer.BankDepth = COVER_ROOM_SIDE_DEPTH; layer.BankReach = COVER_ROOM_SIDE_REACH;
            }
            else
            {
                layer.BankDepth = BANK_ROOM_VIEW_DEPTH; layer.BankReach = BANK_ROOM_VIEW_REACH; layer.BankSlump = BANK_ROOM_VIEW_SLUMP;
            }
            // A shaped pane's bank stays under its glass's outline, in the layer's own across and up.
            var outline = ShapedGlass.ShapedGlassOutline(opening);
            if (outline != null)
            {
                layer.Outline = new List<Vector2>(outline.Count);
                foreach (var outlinePoint in outline)
                {
                    Vector3 point = opening.GlassCenter + opening.Right * outlinePoint.x + opening.Up * outlinePoint.y - layer.Center;
                    layer.Outline.Add(new Vector2(Vector3.Dot(point, layer.Right), Vector3.Dot(point, layer.Up)));
                }
            }
            MakeCoverBank(layer, CoverBanks.CoverBankMaterial(opening), "SeamlessInteriors_WindowSnow_" + index);
            CoverFrostPainting.StartCoverTables(layer, width / height);
            return layer;
        }

        // Looked up once: a search by name each window, and the first one in a session took 387 ms.
        private static Shader s_CoverFrostShader;

        private static Shader CoverFrostShader()
        {
            if (s_CoverFrostShader == null) s_CoverFrostShader = Shader.Find("Sprites/Default");
            return s_CoverFrostShader;
        }

        // Both lit by the day outside, as frost and snow on a window are (dark mode showed the room-lit frost dark).
        internal static bool MakeCoverFrost(WindowCoverLayer layer, string name, Vector3 center, Vector3 right, Vector3 up, Vector3 facing, float width, float height, int queue)
        {
            Shader unlit = CoverFrostShader();
            if (unlit == null) return false;
            int frostSize = layer.FrostSize;
            // Taken from the pool when a building before left some: making them was 2 ms a window.
            layer.FrostTex = TakePooled(s_FrostTexPool, frostSize);
            if (layer.FrostTex == null)
            {
                layer.FrostTex = new Texture2D(frostSize, frostSize, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "SeamlessInteriors_WindowFrost" };
                layer.FrostTex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }
            layer.FrostMaterial = TakePooled(s_FrostMaterialPool, 0);
            if (layer.FrostMaterial == null)
            {
                layer.FrostMaterial = new Material(unlit) { name = "SeamlessInteriors_WindowFrost" };
                layer.FrostMaterial.hideFlags = HideFlags.DontUnloadUnusedAsset;
            }
            layer.FrostMaterial.mainTexture = layer.FrostTex;
            layer.FrostMaterial.renderQueue = queue;
            layer.TextureRight = right;
            layer.TextureUp = up;
            layer.FrostGameObject = CoverQuad(name, layer.FrostMaterial, center, right, up, facing, width, height);
            layer.FrostGameObject.SetActive(false);
            layer.FrostBytes = TakePooled(s_FrostBytesPool, frostSize) ?? new byte[CoverFrostPainting.CoverMipBytes(frostSize)];
            return true;
        }

        internal static void MakeCoverBank(WindowCoverLayer layer, Material material, string name)
        {
            if (material == null || layer.Panes == null || layer.Panes.Count == 0) return;
            layer.BankGameObject = new GameObject(name);
            layer.BankMesh = new Mesh { name = "SeamlessInteriors_WindowSnow" };
            layer.BankGameObject.AddComponent<MeshFilter>().sharedMesh = layer.BankMesh;
            var renderer = layer.BankGameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            layer.BankGameObject.SetActive(false);
        }

        // The panes are the glass mesh's own rectangles (a sash window has one per sash).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static List<float[]> CoverPanes(InteriorWindowOpening opening, Vector3 center, float width, float height)
        {
            var panes = new List<float[]>();
            float bottom = -height * 0.5f;
            for (int glassIndex = 0; glassIndex < opening.Glass.Count; glassIndex++)
            {
                var renderer = opening.Glass[glassIndex];
                var filter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null) continue;
                // Managed copies, once: indexing the game's arrays and TransformPoint were a call per vertex.
                // Unreadable glass is read from the GPU: skipped, it left the keeper cabin with no panes and no bank.
                int[] triangles; Vector3[] vertices;
                if (!ModServices.MeshReadback.TryReadMesh(mesh, out vertices, out triangles)) continue;
                Vector3[] world = CoverToWorld(renderer.transform, vertices);
                for (int deepIndex = 0; deepIndex + 2 < triangles.Length; deepIndex += 3)
                {
                    float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
                    Vector3 firstPoint = Vector3.zero, secondPoint = Vector3.zero, thirdPoint = Vector3.zero;
                    for (int innerIndex = 0; innerIndex < 3; innerIndex++)
                    {
                        var cornerOffset = world[triangles[deepIndex + innerIndex]] - center;
                        if (innerIndex == 0) firstPoint = cornerOffset; else if (innerIndex == 1) secondPoint = cornerOffset; else thirdPoint = cornerOffset;
                        float rightCoordinate = Vector3.Dot(cornerOffset, opening.Right), upCoordinate = Vector3.Dot(cornerOffset, opening.Up);
                        minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                    }
                    // A glass mesh shared by the building's windows: only this window's own glass counts.
                    Vector3 mid = (firstPoint + secondPoint + thirdPoint) / 3f, normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (Mathf.Abs(Vector3.Dot(mid, opening.Outward)) > 0.15f) continue;
                    if (normal.sqrMagnitude > 1e-12f && Mathf.Abs(Vector3.Dot(normal.normalized, opening.Outward)) < 0.7f) continue;
                    float middleRight = Vector3.Dot(mid, opening.Right), middleUp = Vector3.Dot(mid, opening.Up);
                    if (Mathf.Abs(middleRight) > width * 0.5f + 0.05f || Mathf.Abs(middleUp) > height * 0.5f + 0.05f) continue;
                    minimumRight = Mathf.Max(minimumRight, -width * 0.5f); maximumRight = Mathf.Min(maximumRight, width * 0.5f);
                    minimumUp = Mathf.Max(minimumUp, -height * 0.5f - 0.05f); maximumUp = Mathf.Min(maximumUp, height * 0.5f);
                    // Glass that runs on behind the wall below the frame (see CoverRect) is cut off.
                    if (minimumUp < bottom - 0.02f) minimumUp = bottom;
                    if (maximumUp - minimumUp < 0.05f || maximumRight - minimumRight < 0.05f) continue;
                    bool seen = false;
                    foreach (var pane in panes)
                        if (Mathf.Abs(pane[0] - minimumRight) < 0.01f && Mathf.Abs(pane[1] - maximumRight) < 0.01f && Mathf.Abs(pane[2] - minimumUp) < 0.01f && Mathf.Abs(pane[3] - maximumUp) < 0.01f) { seen = true; break; }
                    if (!seen) panes.Add(new[] { minimumRight, maximumRight, minimumUp, maximumUp, 0f });
                }
            }
            MergeTouchingPanes(panes);
            float barLow, barHigh;
            if (TryMeasureRoomBar(opening, center, width, height, out barLow, out barHigh)) SplitPanesAtBar(panes, barLow, barHigh);
            SplitPanesAtPosts(panes, MeasureRoomPosts(opening, center, width, height));
            CoverBanks.MarkBarsAbove(panes);
            return panes;
        }

        // One sheet of glass modelled as a grid of quads (Trapper's) is one pane: rectangles that share
        // a whole edge are joined. Panes split by a bar leave a gap and stay apart.
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        internal static void MergeTouchingPanes(List<float[]> panes)
        {
            const float tol = 0.01f;
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int innerIndex = 0; innerIndex < panes.Count && !merged; innerIndex++)
                    for (int deepIndex = innerIndex + 1; deepIndex < panes.Count && !merged; deepIndex++)
                    {
                        float[] firstPane = panes[innerIndex], secondPane = panes[deepIndex];
                        bool sameRows = Mathf.Abs(firstPane[2] - secondPane[2]) < tol && Mathf.Abs(firstPane[3] - secondPane[3]) < tol;
                        bool sameColumns = Mathf.Abs(firstPane[0] - secondPane[0]) < tol && Mathf.Abs(firstPane[1] - secondPane[1]) < tol;
                        bool sideBySide = sameRows && (Mathf.Abs(firstPane[1] - secondPane[0]) < tol || Mathf.Abs(secondPane[1] - firstPane[0]) < tol);
                        bool stacked = sameColumns && (Mathf.Abs(firstPane[3] - secondPane[2]) < tol || Mathf.Abs(secondPane[3] - firstPane[2]) < tol);
                        // The two triangles of one slightly skewed pane give two rectangles over each other
                        // (Barn's: 0.06 and 0.10 to 0.38); two banks then stood inside each other and flickered.
                        float overlapX = Mathf.Min(firstPane[1], secondPane[1]) - Mathf.Max(firstPane[0], secondPane[0]), overlapY = Mathf.Min(firstPane[3], secondPane[3]) - Mathf.Max(firstPane[2], secondPane[2]);
                        float smaller = Mathf.Min((firstPane[1] - firstPane[0]) * (firstPane[3] - firstPane[2]), (secondPane[1] - secondPane[0]) * (secondPane[3] - secondPane[2]));
                        bool overlapping = overlapX > 0f && overlapY > 0f && overlapX * overlapY > smaller * 0.5f;
                        if (!sideBySide && !stacked && !overlapping) continue;
                        firstPane[0] = Mathf.Min(firstPane[0], secondPane[0]); firstPane[1] = Mathf.Max(firstPane[1], secondPane[1]);
                        firstPane[2] = Mathf.Min(firstPane[2], secondPane[2]); firstPane[3] = Mathf.Max(firstPane[3], secondPane[3]);
                        panes.RemoveAt(deepIndex);
                        merged = true;
                    }
            }
        }

        // Glass running on behind a bar is two panes, one under it and one over it.
        internal static void SplitPanesAtBar(List<float[]> panes, float barLow, float barHigh)
        {
            for (int index = panes.Count - 1; index >= 0; index--)
            {
                var pane = panes[index];
                if (pane[2] > barLow - 0.02f || pane[3] < barHigh + 0.02f) continue;
                panes.Add(new[] { pane[0], pane[1], barHigh, pane[3], 0f });
                pane[3] = barLow;
            }
        }

        // A mesh's vertices in world space, from the transform's matrix read once.
        [MethodImpl(CoverOptimised)]
        private static Vector3[] CoverToWorld(Transform transform, Vector3[] local)
        {
            Matrix4x4 localToWorld = transform.localToWorldMatrix;
            var world = new Vector3[local.Length];
            for (int index = 0; index < local.Length; index++)
            {
                Vector3 localPoint = local[index];
                var worldPoint = default(Vector3);
                worldPoint.x = localToWorld.m00 * localPoint.x + localToWorld.m01 * localPoint.y + localToWorld.m02 * localPoint.z + localToWorld.m03;
                worldPoint.y = localToWorld.m10 * localPoint.x + localToWorld.m11 * localPoint.y + localToWorld.m12 * localPoint.z + localToWorld.m13;
                worldPoint.z = localToWorld.m20 * localPoint.x + localToWorld.m21 * localPoint.y + localToWorld.m22 * localPoint.z + localToWorld.m23;
                world[index] = worldPoint;
            }
            return world;
        }
        // UPRIGHT POSTS. The side faces of a frame that run most of the glass's height, inside its width, as
        // places along `right` from `center`. A sheet of glass behind a post is two panes.
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        internal static void CollectPostSides(Vector3[] world, int[] triangles, Vector3 center, Vector3 right, Vector3 up, Vector3 outward,
                                             float left, float rightEdge, float bottom, float top, List<float> sides)
        {
            float height = top - bottom, midUp = (top + bottom) * 0.5f;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstPoint = world[triangles[triangleStart]] - center, secondPoint = world[triangles[triangleStart + 1]] - center, thirdPoint = world[triangles[triangleStart + 2]] - center;
                Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                if (Mathf.Abs(Vector3.Dot(middle, outward)) > 0.1f) continue;
                float across = Vector3.Dot(middle, right);
                if (across < left + 0.03f || across > rightEdge - 0.03f) continue;
                if (Mathf.Abs(Vector3.Dot(middle, up) - midUp) > height * 0.5f) continue;
                Vector3 normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                if (normal.sqrMagnitude < 1e-10f || Mathf.Abs(Vector3.Dot(normal.normalized, right)) < 0.95f) continue;
                float longest = Mathf.Max((firstPoint - secondPoint).magnitude, Mathf.Max((secondPoint - thirdPoint).magnitude, (firstPoint - thirdPoint).magnitude));
                if (longest < height * 0.5f) continue;
                sides.Add(across);
            }
        }

        // Side faces close together are one post: its two sides, or two chamfers of one side.
        internal static List<Vector2> ClusterPosts(List<float> sides)
        {
            sides.Sort();
            var posts = new List<Vector2>();
            for (int index = 0; index < sides.Count; )
            {
                int innerIndex = index;
                while (innerIndex + 1 < sides.Count && sides[innerIndex + 1] - sides[index] <= 0.2f) innerIndex++;
                if (innerIndex > index && sides[innerIndex] - sides[index] >= 0.01f) posts.Add(new Vector2(sides[index], sides[innerIndex]));
                index = innerIndex + 1;
            }
            return posts;
        }

        // A pane running on behind a post is two panes, meeting behind its middle: cut at its sides, the
        // gap behind the post showed dark from the side.
        internal static void SplitPanesAtPosts(List<float[]> panes, List<Vector2> posts)
        {
            foreach (var post in posts)
            {
                float middle = (post.x + post.y) * 0.5f;
                for (int innerIndex = panes.Count - 1; innerIndex >= 0; innerIndex--)
                {
                    var pane = panes[innerIndex];
                    if (pane[0] > post.x - 0.02f || pane[1] < post.y + 0.02f) continue;
                    panes.Add(new[] { middle + 0.001f, pane[1], pane[2], pane[3], pane[4] });
                    pane[1] = middle - 0.001f;
                }
            }
        }

        // How far the posts' front faces stand out from the glass (the nearest of them), or 0 when none is found.
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        internal static float PostFront(Vector3[] world, int[] triangles, Vector3 center, Vector3 right, Vector3 outward, List<Vector2> posts)
        {
            float front = float.MaxValue;
            foreach (var post in posts)
            {
                float best = 0f;
                for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
                {
                    Vector3 firstPoint = world[triangles[triangleStart]] - center, secondPoint = world[triangles[triangleStart + 1]] - center, thirdPoint = world[triangles[triangleStart + 2]] - center;
                    Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                    float across = Vector3.Dot(middle, right);
                    if (across < post.x || across > post.y) continue;
                    Vector3 normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (normal.sqrMagnitude < 1e-10f || Vector3.Dot(normal.normalized, outward) < 0.7f) continue;
                    float proud = Vector3.Dot(middle, outward);
                    if (proud > best && proud < 0.15f) best = proud;
                }
                if (best > 0f && best < front) front = best;
            }
            return front < float.MaxValue ? front : 0f;
        }

        // The room frame's posts, from the frame meshes under the pane (glass and slabs left out).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static List<Vector2> MeasureRoomPosts(InteriorWindowOpening opening, Vector3 center, float width, float height)
        {
            var sides = new List<float>();
            if (opening.PaneRoot != null)
                foreach (var filter in opening.PaneRoot.GetComponentsInChildren<MeshFilter>(true))
                {
                    var mesh = filter != null ? filter.sharedMesh : null;
                    if (mesh == null || !mesh.isReadable) continue;
                    var renderer = filter.GetComponent<Renderer>();
                    if (renderer != null && (opening.Glass.Contains(renderer) || (opening.Frost != null && opening.Frost.Contains(renderer)))) continue;
                    var local = mesh.vertices;
                    var world = CoverToWorld(filter.transform, local);
                    CollectPostSides(world, (int[])mesh.triangles, center, opening.Right, opening.Up, opening.Outward,
                                     -width * 0.5f, width * 0.5f, -height * 0.5f, height * 0.5f, sides);
                }
            return ClusterPosts(sides);
        }

        // The room frame's horizontal bar across the glass, as heights from center: the frame's flat
        // top and underside faces that run most of the glass's width.
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static bool TryMeasureRoomBar(InteriorWindowOpening opening, Vector3 center, float width, float height, out float low, out float high)
        {
            low = float.MaxValue; high = float.MinValue;
            if (opening.PaneRoot == null) return false;
            int faces = 0;
            foreach (var filter in opening.PaneRoot.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null || !mesh.isReadable) continue;
                var renderer = filter.GetComponent<Renderer>();
                if (renderer != null && (opening.Glass.Contains(renderer) || (opening.Frost != null && opening.Frost.Contains(renderer)))) continue;
                int[] triangles = mesh.triangles;
                Vector3[] world = CoverToWorld(filter.transform, mesh.vertices);
                for (int deepIndex = 0; deepIndex + 2 < triangles.Length; deepIndex += 3)
                {
                    Vector3 firstPoint = world[triangles[deepIndex]] - center;
                    Vector3 secondPoint = world[triangles[deepIndex + 1]] - center;
                    Vector3 thirdPoint = world[triangles[deepIndex + 2]] - center;
                    Vector3 middle = (firstPoint + secondPoint + thirdPoint) / 3f;
                    if (Mathf.Abs(Vector3.Dot(middle, opening.Outward)) > 0.1f) continue;
                    if (Mathf.Abs(Vector3.Dot(middle, opening.Right)) > width * 0.5f) continue;
                    float upCoordinate = Vector3.Dot(middle, opening.Up);
                    if (Mathf.Abs(upCoordinate) > height * 0.5f - 0.05f) continue;
                    Vector3 normal = Vector3.Cross(secondPoint - firstPoint, thirdPoint - firstPoint);
                    if (normal.sqrMagnitude < 1e-10f || Mathf.Abs(Vector3.Dot(normal.normalized, opening.Up)) < 0.95f) continue;
                    float longest = Mathf.Max((firstPoint - secondPoint).magnitude, Mathf.Max((secondPoint - thirdPoint).magnitude, (firstPoint - thirdPoint).magnitude));
                    if (longest < width * 0.5f) continue;
                    faces++;
                    if (upCoordinate < low) low = upCoordinate;
                    if (upCoordinate > high) high = upCoordinate;
                }
            }
            return faces >= 2 && high - low >= 0.01f && high - low <= 0.2f;
        }

        // Anything that changed a pane's record asks for a look on the next frame.
        internal static void MarkWindowCoverDirty() { s_CoverDirty = true; }

        // Every frame from OnUpdate: builds one window a frame after entering, then follows the cover once a second.
        internal static void TickWindowCoverLayers()
        {
            long perf = PerfProbe.Begin();
            try { TickWindowCoverLayersTimed(); } finally { PerfProbe.End(PerfSection.CoverInside, perf); }
        }

        private static void TickWindowCoverLayersTimed()
        {
            string failedCheck = WindowCoverLayers ? WindowPortals.s_WindowPortalInstanceId : null;
            if (s_CoverFailedIn != null && s_CoverFailedIn == failedCheck) return;
            s_CoverFailedIn = null;
            try
            {
                string instanceId = WindowCoverLayers ? WindowPortals.s_WindowPortalInstanceId : null;
                // The raised sash made for the view from outside holds the glass cut in half until it is
                // taken down; measured then, the lower pane got no frost.
                if (instanceId != null && instanceId != s_CoverLayersInstance && OutsideSashes.HasOutsideSashes(instanceId)) return;
                if (instanceId != s_CoverLayersInstance || (instanceId != null && s_CoverLayers.Count != WindowPortals.s_WindowPortalOpenings.Count))
                {
                    TeardownWindowCoverLayers();
                    if (instanceId == null || WindowPortals.s_WindowPortalOpenings.Count == 0) return;
                    s_CoverLayersInstance = instanceId;
                    // New layers start in this room's light, not the last room's.
                    CoverBanks.CoverRoomLight(out CoverBanks.s_CoverLight, out CoverBanks.s_CoverBankLight);
                    for (int index = 0; index < WindowPortals.s_WindowPortalOpenings.Count; index++) s_CoverLayers.Add(null);
                    s_CoverLayersBuilt = 0;
                }
                if (s_CoverLayersInstance == null) return;
                // Gone with their scene (a save loaded while they stood): built again next frame.
                foreach (var built in s_CoverLayers)
                    if (built != null && (!ModServices.LiveObjectCheck.IsAlive(built.FrostGameObject) || !ModServices.LiveObjectCheck.IsAlive(built.FrostMaterial))) { TeardownWindowCoverLayers(); return; }
                long stepStart = PerfProbe.Begin();
                CoverFrostPainting.PumpCoverFills(s_CoverLayers);
                stepStart = PerfProbe.Step("room-cover-pump", stepStart);

                if (s_CoverLayersBuilt < s_CoverLayers.Count)
                {
                    int index = s_CoverLayersBuilt++;
                    s_CoverLayers[index] = BuildCoverLayer(index);
                    stepStart = PerfProbe.Step("room-cover-build", stepStart);
                    UpdateCoverLayer(index, true);
                    PerfProbe.Step("room-cover-first-fill", stepStart);
                    return;
                }

                // One finished window a frame takes over its glass.
                for (int index = 0; index < s_CoverLayers.Count; index++)
                {
                    var layer = s_CoverLayers[index];
                    if (layer == null || layer.Shown || !layer.Ready) continue;
                    if (layer.Error != null) throw new System.Exception(layer.Error);
                    layer.Shown = true;
                    UpdateCoverLayer(index, true);
                    PerfProbe.Step("room-cover-show", stepStart);
                    ModLogger.Info($"[WINDOW-COVER] Window {index} prepared in {layer.PrepareMilliseconds} ms (background)");
                    return;
                }

                float real = Time.realtimeSinceStartup;
                if (!s_CoverDirty && real < s_CoverNextTick) return;
                s_CoverDirty = false;
                s_CoverNextTick = real + 1f;

                // Taken as read, not eased in: the slow follow made the frost brighten over half a minute.
                Color light, bankTint;
                CoverBanks.CoverRoomLight(out light, out bankTint);
                CoverBanks.s_CoverLight = light; CoverBanks.s_CoverBankLight = bankTint;
                stepStart = PerfProbe.Step("room-cover-light", stepStart);
                LightShafts.TickSnowedUpWindowShafts();
                stepStart = PerfProbe.Step("room-cover-light-shafts", stepStart);
                int fills = 0;
                for (int index = 0; index < s_CoverLayers.Count; index++)
                {
                    var layer = s_CoverLayers[index];
                    if (layer != null && layer.FrostMaterial.color != light) layer.FrostMaterial.color = light;
                    CoverBanks.TintCoverBank(layer, bankTint);
                    // At most two fills a tick; the rest catch up on the next.
                    if (fills < 2 && UpdateCoverLayer(index, false)) fills++;
                }
                PerfProbe.Step("room-cover-update", stepStart);
            }
            catch (System.Exception exception)
            {
                s_CoverFailedIn = WindowPortals.s_WindowPortalInstanceId ?? "";
                try { TeardownWindowCoverLayers(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-COVER] TeardownWindowCoverLayers failed", cleanupException); }
                ModLogger.ErrorOnce("[WINDOW-COVER] Turned off after an error", exception);
            }
        }

        // True when a texture was filled.
        // True when the frost texture or the snow bank was made again.
        private static bool UpdateCoverLayer(int index, bool force)
        {
            var opening = WindowPortals.s_WindowPortalOpenings[index];
            float frost, snow;
            WindowCover.GetRoomPaneCover(index, out frost, out snow);
            var layer = s_CoverLayers[index];
            // With build-up off an uncleaned pane shows the game's frost; a partly cleaned window always falls through.
            bool partClean = layer != null && layer.CleanTop < 1f && layer.Shown;
            // A broken pane always takes the layer, which carries its holes.
            if (!WindowCoverBuildUp && !partClean && !(BrokenGlass.IsPaneBroken(index) && layer != null && layer.Shown) && (frost > 0f || layer == null || !layer.Shown))
            {
                bool cleared = frost <= 0f;
                RoomWindowPanes.SetGlassShown(opening.Glass, !cleared);
                RoomWindowPanes.SetRenderersEnabled(opening.Frost, !cleared && WindowPortals.InsideOutShowSnowSlab);
                if (!cleared && !WindowPortals.s_WindowPortalKeepsOwnGlass) RoomWindowPanes.GiveGlassTheFrostMaterial(opening.Glass);
                if (layer != null && layer.FrostGameObject != null) layer.FrostGameObject.SetActive(false);
                if (layer != null && layer.BankGameObject != null) layer.BankGameObject.SetActive(false);
                return false;
            }
            // Until its tables are ready the window keeps the game's own frost.
            if (layer != null && !layer.Shown) { RoomWindowPanes.SetGlassShown(opening.Glass, true); return false; }
            BrokenGlass.FollowCoverBroken(layer, WindowPortals.s_WindowPortalInstanceId, index, opening, frost);

            // The game's painted frost and the frame's snow slab stay off; the bank stands in for the slab.
            // The game's glass stays until our frost has been filled once, so the pane never shows bare.
            RoomWindowPanes.SetGlassShown(opening.Glass, layer != null && layer.FrostShown < 0f);
            bool bank = layer != null && layer.BankGameObject != null;
            RoomWindowPanes.SetRenderersEnabled(opening.Frost, !bank && snow > 0f && WindowPortals.InsideOutShowSnowSlab);
            if (layer == null) return false;

            bool filled = false;
            if (force || Mathf.Abs(frost - layer.FrostShown) >= COVER_FROST_STEP || (frost == 0f) != (layer.FrostShown == 0f))
            {
                CoverFrostPainting.FillCoverFrost(layer, frost);
                filled = true;
            }
            // The "snow in window frames" setting still turns the snow off.
            float bankSnow = WindowPortals.InsideOutShowSnowSlab ? snow : 0f;
            if (bank && (force || Mathf.Abs(bankSnow - layer.SnowShown) >= COVER_SNOW_STEP || (bankSnow == 0f) != (layer.SnowShown == 0f)))
            {
                CoverBanks.BuildCoverBank(layer, bankSnow);
                filled = true;
            }
            // Always once filled: the clean glass is drawn by it too. Before, it would show what the pooled texture held.
            layer.FrostGameObject.SetActive(layer.FrostShown >= 0f);
            if (bank) layer.BankGameObject.SetActive(bankSnow > 0f);
            if (force) { layer.FrostMaterial.color = CoverBanks.s_CoverLight; CoverBanks.TintCoverBank(layer, CoverBanks.s_CoverBankLight); }
            return filled;
        }

        internal static void TeardownWindowCoverLayers()
        {
            for (int index = 0; index < s_CoverLayers.Count; index++) DestroyCoverLayer(s_CoverLayers[index]);
            s_CoverLayers.Clear();
            s_CoverLayersInstance = null;
            s_CoverLayersBuilt = 0;
        }

        // The bank's material is the game's own and is left alone.
        internal static void DestroyCoverLayer(WindowCoverLayer layer)
        {
            if (layer == null) return;
            if (layer.FrostGameObject != null) Object.Destroy(layer.FrostGameObject);
            if (layer.BankGameObject != null) Object.Destroy(layer.BankGameObject);
            if (layer.BankMesh != null) Object.Destroy(layer.BankMesh);
            // The texture, material and bytes go back to the pool for the next building.
            if (layer.FrostMaterial != null) GiveBack(s_FrostMaterialPool, 0, layer.FrostMaterial);
            if (layer.FrostTex != null) GiveBack(s_FrostTexPool, layer.FrostSize, layer.FrostTex);
            if (layer.FrostBytes != null) GiveBack(s_FrostBytesPool, layer.FrostSize, layer.FrostBytes);
            layer.FrostMaterial = null; layer.FrostTex = null; layer.FrostBytes = null;
        }

        private const int COVER_POOL_KEEP = 32;
        private static readonly Dictionary<int, Stack<Texture2D>> s_FrostTexPool = new Dictionary<int, Stack<Texture2D>>();
        private static readonly Dictionary<int, Stack<Material>> s_FrostMaterialPool = new Dictionary<int, Stack<Material>>();
        private static readonly Dictionary<int, Stack<byte[]>> s_FrostBytesPool = new Dictionary<int, Stack<byte[]>>();

        private static T TakePooled<T>(Dictionary<int, Stack<T>> pool, int size) where T : class
        {
            Stack<T> stack;
            if (!pool.TryGetValue(size, out stack)) return null;
            while (stack.Count > 0)
            {
                var item = stack.Pop();
                // A Unity object can still have been destroyed in between (Unity's == says so; plain null does not).
                var unity = item as Object;
                bool alive = ReferenceEquals(unity, null) ? item != null : unity != null;
                if (alive) return item;
            }
            return null;
        }

        private static void GiveBack<T>(Dictionary<int, Stack<T>> pool, int size, T item) where T : class
        {
            Stack<T> stack;
            if (!pool.TryGetValue(size, out stack)) { stack = new Stack<T>(); pool[size] = stack; }
            if (stack.Count < COVER_POOL_KEEP) { stack.Push(item); return; }
            var unity = item as Object;
            if (unity != null) Object.Destroy(unity);
        }

        // Once a session, while a region loads: the first frost a session makes took 387 ms, so a
        // layer of each size is made and handed back to the pool behind the loading screen.
        private static bool s_CoverPrewarmed;

        internal static void PrewarmWindowCovers()
        {
            if (s_CoverPrewarmed || !WindowCoverLayers) return;
            s_CoverPrewarmed = true;
            try
            {
                foreach (int size in new[] { COVER_FROST_SIZE, WindowCoverOutside.COVER_OUTSIDE_FROST_SIZE })
                {
                    var layer = new WindowCoverLayer { FrostSize = size };
                    if (MakeCoverFrost(layer, "SeamlessInteriors_CoverPrewarm", Vector3.zero, Vector3.right, Vector3.up, Vector3.forward, 0.1f, 0.1f, 3000))
                        DestroyCoverLayer(layer);
                }
                CoverBanks.CoverBankMaterial(default(InteriorWindowOpening));
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[WINDOW-COVER] prewarm", exception);
            }
        }
    }
}
