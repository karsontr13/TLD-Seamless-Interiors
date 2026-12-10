using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowSashes
    {
        // Opening a window: sash-model windows open and close by holding interact on the glass; the lower sash is built here from the frame's measure and slides up, and the glass and frost are cut at the meeting rail.

        private const float SASH_SLIDE_SECONDS = 1.2f;
        internal const float SASH_BAR = 0.045f, SASH_TOP_RAIL = 0.06f, SASH_RAIL_OVER_SEAM = 0.05f;
        // Off the frame's faces: coplanar faces flickered at the jambs, sill and corners.
        internal const float SASH_INSET = 0.002f, SASH_DEPTH_GAP = 0.006f;
        // Rides up this share of the lower half's height.
        private const float SASH_SLIDE_SHARE = 0.95f;
        // 3 cm clear of the glass edge; 6 mm still showed a strip from below.
        private const float SASH_GLASS_INTO_RAIL = 0.03f;
        // The farmhouse WindowC frame read 4 cm out on both sides.
        private const float SASH_EDGE_OFF_GLASS = 0.035f;
        // The frame's room-side trim strip in GLB_WoodWallNatural_C01_Flat, so the sash matches its colour.
        private const float SASH_TEXTURE_ORIGIN_X = 0.25f, SASH_TEXTURE_ORIGIN_Y = 0.303f, SASH_TEXTURE_PER_METRE = 0.27f;
        internal const float SASH_OPEN_HOLD_SECONDS = 1f;
        // The cleaned-glass cover on a raised sash, seen from outside: just outward of its glass.
        internal const float SASH_COVER_PROUD = 0.004f;

        internal static readonly List<WindowSash> s_WindowSashes = new List<WindowSash>();
        private static string s_WindowSashesKey;
        // The first room window not yet looked at for a sash under that key.
        private static int s_NextSashRoomWindow;
        private static bool s_WindowSashesFailed;

        // Room windows standing open, by building. Written with the window record at the game's save.
        internal static readonly Dictionary<string, HashSet<int>> s_RoomWindowOpen = new Dictionary<string, HashSet<int>>();

        public static bool IsRoomWindowOpen(string instanceId, int roomWindow)
        {
            if (instanceId == null || roomWindow < 0) return false;
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            HashSet<int> open;
            return s_RoomWindowOpen.TryGetValue(instanceId, out open) && open.Contains(roomWindow);
        }

        public static void SetRoomWindowOpen(string instanceId, int roomWindow, bool open)
        {
            if (instanceId == null || roomWindow < 0) return;
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            HashSet<int> set;
            if (!s_RoomWindowOpen.TryGetValue(instanceId, out set)) { set = new HashSet<int>(); s_RoomWindowOpen[instanceId] = set; }
            if (open) set.Add(roomWindow); else set.Remove(roomWindow);
#if SI_MULTIPLAYER
            SharedWindows.ShareWindowChange(SharedWindows.SHARED_ROOM_WINDOW_OPEN, instanceId, roomWindow, open);
#endif
        }

        // A sash for this room window of the room the player is in, or null.
        internal static WindowSash SashOf(int opening)
        {
            for (int index = 0; index < s_WindowSashes.Count; index++) if (s_WindowSashes[index].Opening == opening) return s_WindowSashes[index];
            return null;
        }

        private static bool IsSashOpen(int opening) { return SashOf(opening) != null && IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, opening); }

        internal static int StateOf(WindowSash sash) { return sash.StateId >= 0 ? sash.StateId : sash.Opening; }

        // Any of the window's sashes open: the hall's casement is its own state.
        internal static bool IsAnySashOpen(int opening)
        {
            foreach (var sash in s_WindowSashes) if (sash.Opening == opening && IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, StateOf(sash))) return true;
            return false;
        }

        internal static WindowSash SashOfState(int state)
        {
            for (int index = 0; index < s_WindowSashes.Count; index++) if (StateOf(s_WindowSashes[index]) == state) return s_WindowSashes[index];
            return null;
        }

        // Every frame from OnUpdate, after the cover layers.
        internal static void TickWindowSashes()
        {
            if (s_WindowSashesFailed) return;
            try
            {
                // Turned off in the settings, the sashes go and every window stays shut.
                string key = WindowPortals.s_WindowPortalInstanceId == null || !SeamlessInteriorsMod.OpenableWindows ? null : WindowPortals.s_WindowPortalInstanceId + ":" + WindowPortals.s_WindowPortalOpenings.Count;
                // The cover layers measure the game's own window, so the sash waits until they are built and steps aside while they are rebuilt.
                if (key != null && CoverLayers.WindowCoverLayers && (CoverLayers.s_CoverLayersInstance != WindowPortals.s_WindowPortalInstanceId || CoverLayers.s_CoverLayersBuilt < CoverLayers.s_CoverLayers.Count))
                    key = null;
                // Nor while the view from outside still wears its resized copy of this room's frames.
                if (key != null && OutsideInHoldsFrames(WindowPortals.s_WindowPortalInstanceId)) key = null;
                // Nor while the raised sash made for that view still stands in the room.
                if (key != null && HasOutsideSashes(WindowPortals.s_WindowPortalInstanceId)) key = null;
                if (key != s_WindowSashesKey)
                {
                    TeardownWindowSashes();
                    s_WindowSashesKey = key;
                }
                if (s_WindowSashesKey != null) BuildNextWindowSash();

                float now = Time.realtimeSinceStartup;
                for (int index = 0; index < s_WindowSashes.Count; index++)
                {
                    var sash = s_WindowSashes[index];
                    if (!LiveObjectCheck.IsAlive(sash.GameObject) || !LiveObjectCheck.IsAlive(sash.PaneRoot)) { s_WindowSashesKey = null; return; }   // gone with its scene
                    // A hinged pair's frost is cut by its first sash for both.
                    if (sash.HingedPanes == null) FollowFrostLayer(sash);
                    else if (HallWindows.IsFirstHingedSash(sash)) HallWindows.FollowHallFrost(sash);
                    FollowGlass(sash);
                    SlideSash(sash, IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, StateOf(sash)) ? 1f : 0f, now);
                }
            }
            catch (System.Exception exception)
            {
                s_WindowSashesFailed = true;
                try { TeardownWindowSashes(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-SASH] TeardownWindowSashes failed", cleanupException); }
                ModLogger.ErrorOnce("[WINDOW-SASH] Turned off after an error", exception);
            }
        }

        // One window's sashes a frame: a whole room's in one frame stalled the entry for 100-240 ms.
        private static void BuildNextWindowSash()
        {
            if (s_NextSashRoomWindow >= WindowPortals.s_WindowPortalOpenings.Count) return;
            SeamlessInteriorInstance instance;
            if (!InteriorRegistry.ActiveInteriors.TryGetValue(WindowPortals.s_WindowPortalInstanceId, out instance) || instance == null) return;
            BuildingWindowOverride row;
            if (!BuildingWindowOverrides.TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out row)) row = null;

            while (s_NextSashRoomWindow < WindowPortals.s_WindowPortalOpenings.Count)
            {
                int roomWindow = s_NextSashRoomWindow++;
                if (!IsOpenableWindow(row, roomWindow, WindowPortals.s_WindowPortalOpenings[roomWindow])) continue;
                BuildRoomWindowSashes(roomWindow);
                break;
            }
            if (ModLogger.IsVerbose && s_NextSashRoomWindow >= WindowPortals.s_WindowPortalOpenings.Count)
                ModLogger.Info($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: {s_WindowSashes.Count} openable windows.");
        }

        private static void BuildRoomWindowSashes(int roomWindow)
        {
            string why;
            if (GarageWindows.IsHingedWindow(WindowPortals.s_WindowPortalOpenings[roomWindow]))
            {
                var hinged = HallWindows.BuildHallSashes(WindowPortals.s_WindowPortalOpenings[roomWindow], roomWindow, out why);
                if (hinged != null) s_WindowSashes.AddRange(hinged);
                if (why != null)
                    ModLogger.Warning($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: room window {roomWindow} got no sash: {why}");
                return;
            }
            var sash = BuildSash(WindowPortals.s_WindowPortalOpenings[roomWindow], roomWindow, true, out why);
            if (sash == null) ModLogger.Warning($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: room window {roomWindow} got no sash: {why}");
            else s_WindowSashes.Add(sash);
        }

        // The frame: the window's widest mesh that is not glass, frost or snow and is not deeper than a frame.
        private static MeshFilter FindSashFrame(InteriorWindowOpening opening)
        {
            MeshFilter best = null;
            float bestArea = 0f;
            // Trapper's frame is the window object itself, 30 cm deep, with a flat painted view behind it.
            for (int childIndex = -1; childIndex < opening.PaneRoot.childCount; childIndex++)
            {
                var child = childIndex < 0 ? opening.PaneRoot : opening.PaneRoot.GetChild(childIndex);
                var meshFilter = child.GetComponent<MeshFilter>();
                var renderer = child.GetComponent<MeshRenderer>();
                if (meshFilter == null || renderer == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                if (opening.Glass != null && opening.Glass.Contains(renderer)) continue;
                if (opening.Frost != null && opening.Frost.Contains(renderer)) continue;
                // A "_Shadow" child is the glass again in black, for shadows (farmhouse parlour).
                if (opening.Backdrop == renderer || child.name.Contains("Snow") || child.name.Contains("Shadow")) continue;
                // Measured on the mesh: a world box of a window on a slanted wall is far deeper than the window.
                var worldVertices = WorldVerts(meshFilter);
                float depth = ExtentAlong(worldVertices, opening.Outward);
                if (depth > 0.35f || depth < 0.01f) continue;
                float area = ExtentAlong(worldVertices, opening.Right) * ExtentAlong(worldVertices, opening.Up);
                if (area > bestArea) { bestArea = area; best = meshFilter; }
            }
            return best;
        }

        private static float ExtentAlong(Vector3[] worldVertices, Vector3 axis)
        {
            float lowerBound = float.MaxValue, upperBound = float.MinValue;
            for (int index = 0; index < worldVertices.Length; index++)
            {
                float distance = NoGarbageMath.Dot(worldVertices[index], axis);
                lowerBound = System.Math.Min(lowerBound, distance); upperBound = System.Math.Max(upperBound, distance);
            }
            return upperBound - lowerBound;
        }

        internal static Vector3[] CopyVerts(Mesh mesh)
        {
            var source = mesh.vertices;
            var copiedVertices = new Vector3[source.Length];
            for (int index = 0; index < copiedVertices.Length; index++) copiedVertices[index] = source[index];
            return copiedVertices;
        }

        // Keeps each mesh's world vertices while one window's sashes are being built.
        internal static void BeginSashVertexCache() => s_SashBuildWorldVertices = new Dictionary<int, CachedWorldVertices>();

        internal static void EndSashVertexCache() => s_SashBuildWorldVertices = null;

        private static WindowSash BuildSash(InteriorWindowOpening opening, int index, bool cutFrame, out string why)
        {
            BeginSashVertexCache();
            try { return BuildSashForModel(opening, index, cutFrame, out why); }
            finally { EndSashVertexCache(); }
        }

        private static WindowSash BuildSashForModel(InteriorWindowOpening opening, int index, bool cutFrame, out string why)
        {
            if (IsSlideRightWindowModel(opening)) return BuildPaneSash(opening, index, false, out why);
            if (IsWindowModel(opening, PANE_SLIDE_UP_WINDOW_MODELS)) return BuildPaneSash(opening, index, true, out why);
            if (IsWindowModel(opening, GLASS_ONLY_SLIDE_UP_MODELS)) return BuildGlassOnlySash(opening, index, out why);
            return BuildSlideUpSash(opening, index, cutFrame, out why);
        }

        // Glass-only window objects: the lower pane rides up on a sash on the room side without cutting the walls; unreadable glass is cut from a GPU copy.
        private static WindowSash BuildGlassOnlySash(InteriorWindowOpening opening, int index, out string why)
        {
            why = null;
            Transform paneRoot = opening.PaneRoot;
            if (paneRoot == null) { why = "no window object"; return null; }
            if (paneRoot.Find("SI_Sash") != null) { why = "already has one"; return null; }
            MeshRenderer glassRenderer = opening.Glass != null && opening.Glass.Count > 0 ? opening.Glass[0] as MeshRenderer : null;
            MeshFilter glassMeshFilter = glassRenderer != null ? glassRenderer.GetComponent<MeshFilter>() : null;
            if (glassMeshFilter == null || glassMeshFilter.sharedMesh == null) { why = "no glass"; return null; }
            Mesh own = glassMeshFilter.sharedMesh;
            Mesh source = own.isReadable ? own : MeshReadback.ReadableCopyFromGpu(own, 1);
            if (source == null) { why = "glass could not be read"; return null; }

            try
            {
                Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
                var vertices = source.vertices;
                var triangles = source.triangles;
                var spans = new List<Vector2>();
                float minimumRight = float.MaxValue, maximumRight = float.MinValue;
                for (int innerIndex = 0; innerIndex + 2 < triangles.Length; innerIndex += 3)
                {
                    float lowerBound = float.MaxValue, upperBound = float.MinValue;
                    for (int cornerIndex = 0; cornerIndex < 3; cornerIndex++)
                    {
                        Vector3 cornerOffset = glassMeshFilter.transform.TransformPoint(vertices[triangles[innerIndex + cornerIndex]]) - origin;
                        float upCoordinate = Vector3.Dot(cornerOffset, upDirection), rightCoordinate = Vector3.Dot(cornerOffset, rightDirection);
                        lowerBound = Mathf.Min(lowerBound, upCoordinate); upperBound = Mathf.Max(upperBound, upCoordinate);
                        minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate);
                    }
                    spans.Add(new Vector2(lowerBound, upperBound));
                }
                if (spans.Count == 0) { why = "no glass triangles"; return null; }
                spans.Sort((first, second) => first.x.CompareTo(second.x));
                // The seam: where the lower pane's top meets the next pane's bottom, a gap or edge to edge.
                float bottom = spans[0].x, reached = spans[0].y, seam = float.NaN, top = float.MinValue;
                foreach (var span in spans) top = Mathf.Max(top, span.y);
                foreach (var span in spans)
                {
                    if (float.IsNaN(seam) && span.x >= reached - GLASS_ONLY_SEAM_TOUCH && span.x - bottom > 0.15f && top - span.x > 0.15f) seam = span.x;
                    reached = Mathf.Max(reached, span.y);
                }
                if (float.IsNaN(seam)) { why = "not two panes"; return null; }
                float seamShare = (seam - bottom) / Mathf.Max(top - bottom, 0.01f);

                // The frame's look: the room's walls round the window, which hold it.
                MeshRenderer walls = null; float wallsSize = 0f;
                if (paneRoot.parent != null)
                    foreach (var meshRenderer in paneRoot.parent.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (meshRenderer == glassRenderer || meshRenderer.transform.IsChildOf(paneRoot) || meshRenderer.sharedMaterial == null || !meshRenderer.bounds.Contains(origin)) continue;
                        float size = meshRenderer.bounds.size.sqrMagnitude;
                        if (size > wallsSize) { wallsSize = size; walls = meshRenderer; }
                    }
                if (walls == null) { why = "no walls round the window"; return null; }

                const float OVER = 0.03f;
                var sash = new WindowSash { Opening = index, PaneRoot = paneRoot, Up = upDirection, Right = rightDirection, Outward = outwardDirection, Seam = seam, SeamShare = seamShare };
                float frontOffset = -GLASS_ONLY_SASH_IN, backOffset = frontOffset - 0.024f;
                sash.SashMid = (backOffset + frontOffset) * 0.5f;
                sash.EdgeLeft = minimumRight - OVER; sash.EdgeRight = maximumRight + OVER; sash.EdgeBottom = bottom - OVER;
                sash.RailTop = seam + OVER;
                // Up until its bottom rail meets the seam.
                sash.Slide = seam - sash.EdgeBottom;

                sash.GameObject = new GameObject("SI_Sash");
                sash.GameObject.layer = walls.gameObject.layer;
                sash.GameObject.transform.SetParent(paneRoot, false);
                sash.SashMesh = BuildSashMesh(paneRoot, origin, rightDirection, upDirection, outwardDirection, sash.EdgeLeft, sash.EdgeRight, sash.EdgeBottom, sash.RailTop, backOffset, frontOffset);
                sash.GameObject.AddComponent<MeshFilter>().sharedMesh = sash.SashMesh;
                var sashRenderer = sash.GameObject.AddComponent<MeshRenderer>();
                sashRenderer.sharedMaterial = walls.sharedMaterial;
                sashRenderer.lightProbeUsage = walls.lightProbeUsage;

                sash.GlassMf = glassMeshFilter;
                sash.GlassRenderer = glassRenderer;
                sash.GlassOwn = own;
                sash.GlassUpper = CutMeshAtSeam(source, glassMeshFilter.transform, origin, upDirection, seam, true);
                sash.GlassLower = CutMeshAtSeam(source, glassMeshFilter.transform, origin, upDirection, seam, false);
                KeepInsideSash(sash.GlassLower, glassMeshFilter.transform, origin, rightDirection, upDirection, sash);
                glassMeshFilter.sharedMesh = sash.GlassUpper;
                var lowGlassGameObject = new GameObject("SI_SashGlass");
                lowGlassGameObject.layer = glassMeshFilter.gameObject.layer;
                lowGlassGameObject.transform.SetParent(sash.GameObject.transform, false);
                lowGlassGameObject.transform.position = glassMeshFilter.transform.position + outwardDirection * sash.SashMid;
                lowGlassGameObject.transform.rotation = glassMeshFilter.transform.rotation;
                lowGlassGameObject.transform.localScale = glassMeshFilter.transform.localScale;
                lowGlassGameObject.AddComponent<MeshFilter>().sharedMesh = sash.GlassLower;
                sash.LowGlass = lowGlassGameObject.AddComponent<MeshRenderer>();
                FollowGlass(sash);
                return sash;
            }
            finally
            {
                if (source != own) Object.Destroy(source);
            }
        }

        // Windows with a pane per sash and the frame in the building's window mesh: the pane goes on a sash sliding in front of the frame's face; A is the slide direction, B across it.
        private static WindowSash BuildPaneSash(InteriorWindowOpening opening, int index, bool up, out string why)
        {
            why = null;
            Transform paneRoot = opening.PaneRoot;
            if (paneRoot == null) { why = "no window object"; return null; }
            if (paneRoot.Find("SI_Sash") != null) { why = "already has one"; return null; }
            MeshRenderer glassRenderer = null;
            MeshFilter glassMeshFilter = null;
            if (opening.Glass != null)
                foreach (var renderer in opening.Glass)
                {
                    var meshFilter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    if (meshFilter != null && meshFilter.sharedMesh != null && meshFilter.sharedMesh.isReadable) { glassRenderer = renderer as MeshRenderer; glassMeshFilter = meshFilter; break; }
                }
            if (glassMeshFilter == null || glassRenderer == null) { why = "no readable glass"; return null; }

            Vector3 origin = opening.GlassCenter, firstAxis = up ? opening.Up : opening.Right, secondAxis = up ? opening.Right : opening.Up, outwardDirection = opening.Outward;
            // The panes: the widest stretch across the window that no glass triangle covers is the post.
            var glassVerts = CopyVerts(glassMeshFilter.sharedMesh);
            var across = new float[glassVerts.Length];
            float glassBottom = float.MaxValue, glassTop = float.MinValue;
            for (int innerIndex = 0; innerIndex < glassVerts.Length; innerIndex++)
            {
                Vector3 cornerOffset = glassMeshFilter.transform.TransformPoint(glassVerts[innerIndex]) - origin;
                across[innerIndex] = Vector3.Dot(cornerOffset, firstAxis);
                float heightCoordinate = Vector3.Dot(cornerOffset, secondAxis);
                glassBottom = Mathf.Min(glassBottom, heightCoordinate); glassTop = Mathf.Max(glassTop, heightCoordinate);
            }
            var spans = new List<Vector2>();
            var triangles = glassMeshFilter.sharedMesh.triangles;
            for (int innerIndex = 0; innerIndex + 2 < triangles.Length; innerIndex += 3)
            {
                float firstAcross = across[triangles[innerIndex]], secondAcross = across[triangles[innerIndex + 1]], thirdAcross = across[triangles[innerIndex + 2]];
                spans.Add(new Vector2(Mathf.Min(firstAcross, Mathf.Min(secondAcross, thirdAcross)), Mathf.Max(firstAcross, Mathf.Max(secondAcross, thirdAcross))));
            }
            if (spans.Count == 0) { why = "no glass triangles"; return null; }
            spans.Sort((first, second) => first.x.CompareTo(second.x));
            float glassLeft = spans[0].x, glassRight = spans[0].y, postLeft = 0f, postRight = 0f;
            foreach (var span in spans)
            {
                if (span.x > glassRight && span.x - glassRight > postRight - postLeft) { postLeft = glassRight; postRight = span.x; }
                glassRight = Mathf.Max(glassRight, span.y);
            }
            if (postRight - postLeft < 0.02f || postLeft - glassLeft < 0.2f || glassRight - postRight < 0.2f) { why = "not two panes"; return null; }
            float seam = (postLeft + postRight) * 0.5f;

            if (!TryFindPostFace(paneRoot, glassMeshFilter, origin, firstAxis, secondAxis, outwardDirection, postLeft, postRight, glassBottom, glassTop, ref why, seam, out MeshFilter frameMeshFilter, out float face, out Vector2 frameTextureCoordinate)) return null;

            // Over the frame round the moving pane by a few centimetres, so no gap shows at its edges.
            const float OVER = 0.03f;
            var sash = new WindowSash { Opening = index, PaneRoot = paneRoot, Up = firstAxis, Right = secondAxis, Outward = outwardDirection, Seam = seam };
            float frontOffset = face - SASH_DEPTH_GAP, backOffset = frontOffset - 0.024f;
            sash.SashMid = (backOffset + frontOffset) * 0.5f;
            sash.EdgeLeft = glassBottom - OVER; sash.EdgeRight = glassTop + OVER; sash.EdgeBottom = glassLeft - OVER;
            sash.RailTop = postLeft + OVER;
            // Its back edge stops at the post, clear of the pane it opens.
            sash.Slide = postLeft - sash.EdgeBottom;

            sash.GameObject = new GameObject("SI_Sash");
            sash.GameObject.layer = frameMeshFilter.gameObject.layer;
            sash.GameObject.transform.SetParent(paneRoot, false);
            sash.SashMesh = BuildSashMesh(paneRoot, origin, secondAxis, firstAxis, outwardDirection, sash.EdgeLeft, sash.EdgeRight, sash.EdgeBottom, sash.RailTop, backOffset, frontOffset);
            // Each bar is laid on the post's face as the frame textures it, along and across, so it carries the
            // frame's grain and wear: one point was a flat colour, and one line of it streaked.
            LayBarsOnFrame(sash.SashMesh, paneRoot, frameMeshFilter, origin, firstAxis, secondAxis, outwardDirection, postLeft, postRight, sash.EdgeLeft + 0.04f, frameTextureCoordinate);
            sash.GameObject.AddComponent<MeshFilter>().sharedMesh = sash.SashMesh;
            var frameRenderer = frameMeshFilter.GetComponent<MeshRenderer>();
            var sashRenderer = sash.GameObject.AddComponent<MeshRenderer>();
            sashRenderer.sharedMaterial = frameRenderer.sharedMaterial;
            sashRenderer.lightProbeUsage = frameRenderer.lightProbeUsage;

            HangMovingPaneOnSash(sash, glassMeshFilter, glassRenderer, origin, firstAxis, seam, secondAxis, outwardDirection);
            return sash;
        }

        // The frame's room face on the post between the panes and its texture spot.
        private static bool TryFindPostFace(Transform paneRoot, MeshFilter glassMeshFilter, Vector3 origin, Vector3 firstAxis, Vector3 secondAxis, Vector3 outwardDirection, float postLeft, float postRight, float glassBottom, float glassTop, ref string why, float seam, out MeshFilter frameMeshFilter, out float face, out Vector2 frameTextureCoordinate)
        {
            frameMeshFilter = default;
            face = default;
            frameTextureCoordinate = default;
            // The frame's room face on the post, and its material and colour there.
            frameMeshFilter = null;
            face = float.MaxValue;
            frameTextureCoordinate = Vector2.zero;
            if (paneRoot.parent != null)
                foreach (var meshFilter in paneRoot.parent.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (meshFilter == glassMeshFilter || meshFilter.transform.IsChildOf(paneRoot) || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable || meshFilter.name.StartsWith("SI_") || meshFilter.name.Contains("Glass")) continue;
                    var renderer = meshFilter.GetComponent<MeshRenderer>();
                    if (renderer == null || !renderer.bounds.Contains(origin)) continue;
                    var worldVertices = WorldVerts(meshFilter);
                    Vector2[] uvs = meshFilter.sharedMesh.uv;
                    for (int innerIndex = 0; innerIndex < worldVertices.Length; innerIndex++)
                    {
                        Vector3 cornerOffset = NoGarbageMath.Sub(worldVertices[innerIndex], origin);
                        float acrossCoordinate = NoGarbageMath.Dot(cornerOffset, firstAxis), heightCoordinate = NoGarbageMath.Dot(cornerOffset, secondAxis), depthCoordinate = NoGarbageMath.Dot(cornerOffset, outwardDirection);
                        if (acrossCoordinate < postLeft - 0.005f || acrossCoordinate > postRight + 0.005f || heightCoordinate < glassBottom - 0.02f || heightCoordinate > glassTop + 0.02f || depthCoordinate > 0.01f || depthCoordinate < -0.15f) continue;
                        if (depthCoordinate < face) { face = depthCoordinate; frameMeshFilter = meshFilter; frameTextureCoordinate = innerIndex < uvs.Length ? uvs[innerIndex] : Vector2.zero; }
                    }
                }
            if (frameMeshFilter == null) { why = "no frame post between the panes"; return false; }
            // A corner's colour lay on the texture's dark outline; the post's middle is the frame's.
            frameTextureCoordinate = FaceTextureCoordinateAt(frameMeshFilter, origin, firstAxis, secondAxis, outwardDirection, new Vector2(seam, (glassBottom + glassTop) * 0.5f), frameTextureCoordinate);
            return true;
        }

        // Splits the glass at the seam and puts the moving pane on the sash.
        private static void HangMovingPaneOnSash(WindowSash sash, MeshFilter glassMeshFilter, MeshRenderer glassRenderer, Vector3 origin, Vector3 firstAxis, float seam, Vector3 secondAxis, Vector3 outwardDirection)
        {
            sash.GlassMf = glassMeshFilter;
            sash.GlassRenderer = glassRenderer;
            sash.GlassOwn = glassMeshFilter.sharedMesh;
            sash.GlassUpper = CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, origin, firstAxis, seam, true);
            sash.GlassLower = CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, origin, firstAxis, seam, false);
            KeepInsideSash(sash.GlassLower, glassMeshFilter.transform, origin, secondAxis, firstAxis, sash);
            glassMeshFilter.sharedMesh = sash.GlassUpper;
            var lowGlassGameObject = new GameObject("SI_SashGlass");
            lowGlassGameObject.layer = glassMeshFilter.gameObject.layer;
            lowGlassGameObject.transform.SetParent(sash.GameObject.transform, false);
            lowGlassGameObject.transform.position = glassMeshFilter.transform.position + outwardDirection * sash.SashMid;
            lowGlassGameObject.transform.rotation = glassMeshFilter.transform.rotation;
            lowGlassGameObject.transform.localScale = glassMeshFilter.transform.localScale;
            lowGlassGameObject.AddComponent<MeshFilter>().sharedMesh = sash.GlassLower;
            sash.LowGlass = lowGlassGameObject.AddComponent<MeshRenderer>();
            FollowGlass(sash);
        }

        // Each bar is laid on the frame's face using the frame's own texture coordinates so it carries the frame's grain and wear.
        // Returns the frame's faces it read, so a caller that needs them again does not read the mesh twice.
        private static FrameFaces LayBarsOnFrame(Mesh sashMesh, Transform paneRoot, MeshFilter frameMeshFilter, Vector3 origin, Vector3 firstAxis, Vector3 secondAxis, Vector3 outwardDirection,
                                                 float postLow, float postHigh, float secondAxisStart, Vector2 fallback)
        {
            var frame = new FrameFaces(frameMeshFilter, origin, firstAxis, secondAxis, outwardDirection);
            float postIn = postLow + 0.005f;
            int triangle;
            Vector2 originTextureCoordinate = frame.TextureCoordinateAt(new Vector2(postIn, secondAxisStart), fallback, out triangle);
            Vector2 perSecondAxis = (frame.TextureCoordinateAt(new Vector2(postIn, secondAxisStart + 0.3f), originTextureCoordinate, out triangle) - originTextureCoordinate) / 0.3f;
            Vector2 perFirstAxis = (frame.TextureCoordinateAt(new Vector2(postIn + 0.02f, secondAxisStart), originTextureCoordinate, out triangle) - originTextureCoordinate) / 0.02f;
            float postSpan = Mathf.Max(postHigh - postLow - 0.01f, 0.005f);
            var local = sashMesh.vertices;
            var barTextureCoordinate = new Vector2[local.Length];
            // BuildSashMesh: 24 points a bar; the two rails first (along B), then the two stiles (along A).
            for (int bar = 0; bar * 24 < local.Length; bar++)
            {
                Vector3 along = bar < 2 ? secondAxis : firstAxis, crossAxis = bar < 2 ? firstAxis : secondAxis;
                float lowestAlong = float.MaxValue, lowestAcross = float.MaxValue;
                for (int innerIndex = bar * 24; innerIndex < bar * 24 + 24; innerIndex++)
                {
                    Vector3 cornerOffset = paneRoot.TransformPoint(local[innerIndex]) - origin;
                    lowestAlong = Mathf.Min(lowestAlong, Vector3.Dot(cornerOffset, along));
                    lowestAcross = Mathf.Min(lowestAcross, Vector3.Dot(cornerOffset, crossAxis) + Vector3.Dot(cornerOffset, outwardDirection));
                }
                for (int innerIndex = bar * 24; innerIndex < bar * 24 + 24; innerIndex++)
                {
                    Vector3 cornerOffset = paneRoot.TransformPoint(local[innerIndex]) - origin;
                    // A face spans the bar's length and one of its width or depth; the other is fixed on it.
                    float alongDistance = Vector3.Dot(cornerOffset, along) - lowestAlong, crossDistance = Vector3.Dot(cornerOffset, crossAxis) + Vector3.Dot(cornerOffset, outwardDirection) - lowestAcross;
                    barTextureCoordinate[innerIndex] = originTextureCoordinate + perSecondAxis * alongDistance + perFirstAxis * Mathf.Repeat(crossDistance, postSpan);
                }
            }
            sashMesh.uv = barTextureCoordinate;
            return frame;
        }

        // World points already worked out for the sash being built; null outside a build, where meshes may change. Read only.
        private static Dictionary<int, CachedWorldVertices> s_SashBuildWorldVertices;

        internal static Vector3[] WorldVerts(MeshFilter meshFilter)
        {
            Mesh mesh = meshFilter.sharedMesh;
            Matrix4x4 localToWorld = meshFilter.transform.localToWorldMatrix;
            if (s_SashBuildWorldVertices == null) return ComputeWorldVertices(mesh, localToWorld);

            int meshId = mesh.GetInstanceID();
            CachedWorldVertices cached;
            if (s_SashBuildWorldVertices.TryGetValue(meshId, out cached) && cached.LocalToWorld == localToWorld) return cached.Points;
            Vector3[] points = ComputeWorldVertices(mesh, localToWorld);
            s_SashBuildWorldVertices[meshId] = new CachedWorldVertices { LocalToWorld = localToWorld, Points = points };
            return points;
        }

        // A mesh's points in world space, worked out here from its matrix: one engine call a point froze the game
        // on a house's whole interior mesh (12 000 points, Grey Mother's).
        private static Vector3[] ComputeWorldVertices(Mesh mesh, Matrix4x4 localToWorld)
        {
            var localVertices = mesh.vertices;
            int vertexCount = localVertices.Length;
            var worldVertices = new Vector3[vertexCount];
            for (int index = 0; index < vertexCount; index++)
            {
                Vector3 localVertex = localVertices[index];
                float vertexX = localVertex.x, vertexY = localVertex.y, vertexZ = localVertex.z;
                Vector3 worldVertex = default(Vector3);
                worldVertex.x = localToWorld.m00 * vertexX + localToWorld.m01 * vertexY + localToWorld.m02 * vertexZ + localToWorld.m03;
                worldVertex.y = localToWorld.m10 * vertexX + localToWorld.m11 * vertexY + localToWorld.m12 * vertexZ + localToWorld.m13;
                worldVertex.z = localToWorld.m20 * vertexX + localToWorld.m21 * vertexY + localToWorld.m22 * vertexZ + localToWorld.m23;
                worldVertices[index] = worldVertex;
            }
            return worldVertices;
        }

        // A frame mesh's room-facing flat faces, in (A, B) from origin, to read its texture and material at a point.
        internal sealed class FrameFaces
        {
            private readonly Vector2[] ProjectedPoints, TextureCoordinates;
            private readonly float[] OutwardDistances;
            private readonly int[] Triangles;
            public readonly Mesh Mesh;

            public FrameFaces(MeshFilter meshFilter, Vector3 origin, Vector3 firstAxis, Vector3 secondAxis, Vector3 outwardDirection)
            {
                Mesh = meshFilter.sharedMesh;
                var world = WorldVerts(meshFilter);
                TextureCoordinates = Mesh.uv;
                Triangles = Mesh.triangles;
                ProjectedPoints = new Vector2[world.Length];
                OutwardDistances = new float[world.Length];
                for (int index = 0; index < world.Length; index++)
                {
                    Vector3 cornerOffset = NoGarbageMath.Sub(world[index], origin);
                    // Field by field: a Vector2 constructor is a call into the game, once a point.
                    Vector2 projected = default(Vector2);
                    projected.x = NoGarbageMath.Dot(cornerOffset, firstAxis); projected.y = NoGarbageMath.Dot(cornerOffset, secondAxis);
                    ProjectedPoints[index] = projected;
                    OutwardDistances[index] = NoGarbageMath.Dot(cornerOffset, outwardDirection);
                }
            }

            // The texture point on the room-most face at (a, b), or fallback when no face lies there; tri is that
            // face's first index in the triangle list, or -1.
            public Vector2 TextureCoordinateAt(Vector2 at, Vector2 fallback, out int triangle)
            {
                triangle = -1;
                if (TextureCoordinates.Length != ProjectedPoints.Length) return fallback;
                float best = float.MaxValue;
                Vector2 bestTextureCoordinate = fallback;
                for (int triangleStart = 0; triangleStart + 2 < Triangles.Length; triangleStart += 3)
                {
                    int firstIndex = Triangles[triangleStart], secondIndex = Triangles[triangleStart + 1], thirdIndex = Triangles[triangleStart + 2];
                    // Flat faces facing the room only, near the glass.
                    if (OutwardDistances[firstIndex] > 0.01f || OutwardDistances[firstIndex] < -0.15f || System.Math.Abs(OutwardDistances[firstIndex] - OutwardDistances[secondIndex]) > 0.003f || System.Math.Abs(OutwardDistances[firstIndex] - OutwardDistances[thirdIndex]) > 0.003f || OutwardDistances[firstIndex] >= best) continue;
                    Vector2 corner = ProjectedPoints[firstIndex], secondCorner = ProjectedPoints[secondIndex], thirdCorner = ProjectedPoints[thirdIndex];
                    Vector2 firstEdge = new Vector2(secondCorner.x - corner.x, secondCorner.y - corner.y), secondEdge = new Vector2(thirdCorner.x - corner.x, thirdCorner.y - corner.y);
                    Vector2 pointOffset = new Vector2(at.x - corner.x, at.y - corner.y);
                    float determinant = firstEdge.x * secondEdge.y - secondEdge.x * firstEdge.y;
                    if (System.Math.Abs(determinant) < 1e-8f) continue;
                    float firstWeight = (pointOffset.x * secondEdge.y - secondEdge.x * pointOffset.y) / determinant, secondWeight = (firstEdge.x * pointOffset.y - pointOffset.x * firstEdge.y) / determinant;
                    if (firstWeight < 0f || secondWeight < 0f || firstWeight + secondWeight > 1f) continue;
                    best = OutwardDistances[firstIndex];
                    triangle = triangleStart;
                    float cornerWeight = 1f - firstWeight - secondWeight;
                    Vector2 cornerTexture = TextureCoordinates[firstIndex], secondTexture = TextureCoordinates[secondIndex], thirdTexture = TextureCoordinates[thirdIndex];
                    bestTextureCoordinate = new Vector2(cornerTexture.x * cornerWeight + secondTexture.x * firstWeight + thirdTexture.x * secondWeight,
                                                        cornerTexture.y * cornerWeight + secondTexture.y * firstWeight + thirdTexture.y * secondWeight);
                }
                return bestTextureCoordinate;
            }

            // The material of the sub-mesh holding the face starting at tri, or fallback.
            public Material MaterialOf(int triangle, MeshRenderer renderer, Material fallback)
            {
                if (triangle < 0 || renderer == null) return fallback;
                var materials = renderer.sharedMaterials;
                for (int subMeshIndex = 0; subMeshIndex < Mesh.subMeshCount && subMeshIndex < materials.Length; subMeshIndex++)
                {
                    var sub = Mesh.GetSubMesh(subMeshIndex);
                    if (triangle >= sub.indexStart && triangle < sub.indexStart + sub.indexCount) return materials[subMeshIndex] ?? fallback;
                }
                return fallback;
            }
        }

        // The texture point on the room-most face of the mesh at (a, b), or fallback when no face lies there.
        private static Vector2 FaceTextureCoordinateAt(MeshFilter meshFilter, Vector3 origin, Vector3 firstAxis, Vector3 secondAxis, Vector3 outwardDirection, Vector2 at, Vector2 fallback)
        {
            int triangle;
            return new FrameFaces(meshFilter, origin, firstAxis, secondAxis, outwardDirection).TextureCoordinateAt(at, fallback, out triangle);
        }

        // cutFrame: the frame's rail gives up its room half so the sash can pass it. Off for the view from
        // outside, which resizes that frame itself; the raised sash's bottom rail then sits inside the rail.
        private static WindowSash BuildSlideUpSash(InteriorWindowOpening opening, int index, bool cutFrame, out string why)
        {
            why = null;
            Transform paneRoot = opening.PaneRoot;
            if (paneRoot == null) { why = "no window object"; return null; }

            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            if (!FindSlideUpGlass(opening, out MeshFilter glassMeshFilter, out MeshRenderer glassRenderer, out MeshFilter upperGlassMeshFilter, out float paneGapLow, out float paneGapHigh, out why)) return null;
            // A bay window may share one glass mesh and one frame mesh; each window takes its own part.
            var glassSource = OriginalGlassMesh(glassMeshFilter.sharedMesh);
            // Shared glass leaves the window's plane; reach is only set when the glass has a width.
            float reach = opening.GlassWidth > 0.05f ? opening.GlassWidth * 0.5f + 0.1f : float.MaxValue;
            bool sharedGlass = false;
            foreach (var vertex in glassSource.vertices)
                if (System.Math.Abs(NoGarbageMath.Dot(NoGarbageMath.Sub(glassMeshFilter.transform.TransformPoint(vertex), origin), outwardDirection)) > 0.03f) { sharedGlass = true; break; }
            if (sharedGlass && reach == float.MaxValue) { why = "glass shared with other windows, and no width to part it"; return null; }
            string sashName = sharedGlass ? "SI_Sash_" + index : "SI_Sash";
            if (paneRoot.Find(sashName) != null) { why = "already has one"; return null; }
            var frameMeshFilter = FindSashFrame(opening);
            bool frameBeside = false;
            if (frameMeshFilter == null) { frameMeshFilter = FindFrameBeside(opening, reach); frameBeside = frameMeshFilter != null; }
            if (frameMeshFilter == null) { why = "no frame mesh"; return null; }

            // The meeting rail: the glass is two panes, and the seam is the height between them.
            var glassVerts = OwnGlassVerts(glassSource, glassMeshFilter.transform, origin, rightDirection, outwardDirection, sharedGlass ? reach : float.MaxValue);
            if (glassVerts.Length < 4) { why = "no glass of its own"; return null; }
            float seam = FindPaneSeam(opening, glassVerts, glassMeshFilter, upperGlassMeshFilter, out float lowest, out float highest);
            if (float.IsNaN(seam)) { why = "the glass is one pane"; return null; }

            var world = WorldVerts(frameMeshFilter);
            // The opening inside the frame, from its room face, leaving out the rail round the seam.
            MeasureFrameOpening(opening, world, frameBeside, seam, out bool[] near, out float roomFace, out float left, out float right, out float bottom);
            float[] bays = FitSidesToGlass(opening, glassMeshFilter, glassVerts, sharedGlass, reach, lowest, ref left, ref right, ref bottom);
            if (left == float.MinValue || right == float.MaxValue || bottom == float.MinValue || right - left < 0.2f || seam - bottom < 0.2f)
            { why = "the frame's opening could not be read"; return null; }

            // The frame's own meeting rail says where the seam is, more reliably than the glass does.
            ReadMeetingRail(opening, world, near, bays, left, right, seam, out float railLow, out float railHigh);
            // Two panes of their own: the rail is the gap between them.
            if (upperGlassMeshFilter != null) { railLow = paneGapLow; railHigh = paneGapHigh; }
            float sashTop = seam + SASH_RAIL_OVER_SEAM;
            if (railLow < railHigh) { seam = (railLow + railHigh) * 0.5f; sashTop = railHigh; }
            // A bay's sides are where its rail meets the jamb or post, so the sash does not stand in them.
            if (bays != null)
            {
                NarrowBaysToRail(opening, world, near, bays, seam);
                left = bays[0]; right = bays[bays.Length - 1];
            }
            if (roomFace > -2f * SASH_DEPTH_GAP - 0.02f) { why = "no room for a sash between the frame's face and the glass"; return null; }

            var sash = new WindowSash { Opening = index, PaneRoot = paneRoot, Up = upDirection, Right = rightDirection, Outward = outwardDirection, Seam = seam };
            float backOffset = roomFace + SASH_DEPTH_GAP, frontOffset = -SASH_DEPTH_GAP;
            // A double window's frame has no faces behind its rail, so its sashes stand in front of the rail between the jambs; so does a sash whose frame is beside the glass.
            if (bays != null || frameBeside)
            {
                float railFace = FindRailFace(opening, world, near, bays, left, right, seam);
                // On a flat frame face the sash stands proud of it.
                frontOffset = railFace - SASH_DEPTH_GAP;
                backOffset = frontOffset - 0.024f;
                cutFrame = false;
            }
            sash.SashMid = (backOffset + frontOffset) * 0.5f;
            sash.Slide = (seam - bottom) * SASH_SLIDE_SHARE;
            // The sash goes up until the glass's bottom edge is behind the rail.
            if (railLow < railHigh) sash.Slide = System.Math.Min(System.Math.Max(sash.Slide, railLow + SASH_GLASS_INTO_RAIL - lowest), seam - bottom + 0.03f);
            // A shorter upper pane must not let the sash run past the head.
            sash.Slide = System.Math.Min(sash.Slide, highest - SASH_GLASS_INTO_RAIL - sashTop);

            // The frame's rail keeps its outer half, so the sash passes it on the room side.
            if (cutFrame)
            {
                CutFrameRail(opening, sash, frameMeshFilter, world, near, bays, left, right, seam);
            }

            sash.GameObject = new GameObject(sashName);
            sash.GameObject.layer = frameMeshFilter.gameObject.layer;
            sash.GameObject.transform.SetParent(paneRoot, false);
            sash.RailTop = sashTop;
            sash.EdgeLeft = left + SASH_INSET; sash.EdgeRight = right - SASH_INSET; sash.EdgeBottom = bottom + SASH_INSET;
            if (bays != null)
            {
                sash.Bays = new float[bays.Length];
                for (int bayIndex = 0; bayIndex < bays.Length; bayIndex += 2) { sash.Bays[bayIndex] = bays[bayIndex] + SASH_INSET; sash.Bays[bayIndex + 1] = bays[bayIndex + 1] - SASH_INSET; }
            }
            AddSashBars(opening, sash, frameMeshFilter, frameBeside, left, right, seam, sashTop, railLow, railHigh, backOffset, frontOffset);

            // The glass: its upper pane stays, its lower pane rides on the sash.
            HangLowerPaneOnSash(opening, sash, glassMeshFilter, glassRenderer, glassSource, sharedGlass, reach, seam);

            return sash;
        }

        // Picks the glass a sash is cut from; with two stacked panes, the lower one and the gap between them.
        private static bool FindSlideUpGlass(InteriorWindowOpening opening, out MeshFilter glassMeshFilter, out MeshRenderer glassRenderer, out MeshFilter upperGlassMeshFilter, out float paneGapLow, out float paneGapHigh, out string why)
        {
            why = null;
            Vector3 origin = opening.GlassCenter, upDirection = opening.Up;
            glassRenderer = null;
            glassMeshFilter = null;
            upperGlassMeshFilter = null;
            paneGapLow = 0f;
            paneGapHigh = 0f;
            if (opening.Glass != null)
                foreach (var renderer in opening.Glass)
                {
                    var meshFilter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    if (meshFilter != null && meshFilter.sharedMesh != null && meshFilter.sharedMesh.isReadable) { glassRenderer = renderer as MeshRenderer; glassMeshFilter = meshFilter; break; }
                }
            if (glassMeshFilter == null || glassRenderer == null) { why = "no readable glass"; return false; }

            // Two panes as separate glass objects, one over the other: the lower one rides on the sash.
            if (opening.Glass != null && opening.Glass.Count >= 2)
            {
                MeshFilter low = null, high = null;
                float lowTop = float.MaxValue, highBottom = float.MinValue;
                foreach (var renderer in opening.Glass)
                {
                    var meshFilter = renderer != null ? renderer.GetComponent<MeshFilter>() : null;
                    if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                    float lowerBound = float.MaxValue, upperBound = float.MinValue;
                    foreach (var vertex in meshFilter.sharedMesh.vertices) { float upCoordinate = NoGarbageMath.Dot(NoGarbageMath.Sub(meshFilter.transform.TransformPoint(vertex), origin), upDirection); lowerBound = System.Math.Min(lowerBound, upCoordinate); upperBound = System.Math.Max(upperBound, upCoordinate); }
                    if (upperBound < 0.02f && (low == null || upperBound < lowTop)) { low = meshFilter; lowTop = upperBound; }
                    else if (lowerBound > -0.02f && (high == null || lowerBound > highBottom)) { high = meshFilter; highBottom = lowerBound; }
                }
                if (low != null && high != null)
                {
                    glassMeshFilter = low; glassRenderer = low.GetComponent<MeshRenderer>(); upperGlassMeshFilter = high;
                    paneGapLow = lowTop; paneGapHigh = highBottom;
                    if (glassRenderer == null) { why = "no readable glass"; return false; }
                }
            }
            return true;
        }

        // The height where the two panes meet, nearest the middle, and the glass's lowest and highest points; NaN with one pane.
        private static float FindPaneSeam(InteriorWindowOpening opening, Vector3[] glassVerts, MeshFilter glassMeshFilter, MeshFilter upperGlassMeshFilter, out float lowest, out float highest)
        {
            Vector3 origin = opening.GlassCenter, upDirection = opening.Up;
            var heights = new List<float>();
            foreach (var vertex in glassVerts) heights.Add(NoGarbageMath.Dot(NoGarbageMath.Sub(glassMeshFilter.transform.TransformPoint(vertex), origin), upDirection));
            if (upperGlassMeshFilter != null)
                foreach (var vertex in upperGlassMeshFilter.sharedMesh.vertices) heights.Add(NoGarbageMath.Dot(NoGarbageMath.Sub(upperGlassMeshFilter.transform.TransformPoint(vertex), origin), upDirection));
            heights.Sort();
            lowest = heights[0];
            highest = heights[heights.Count - 1];
            float seam = float.NaN;
            foreach (float height in heights)
                if (height > lowest + 0.05f && height < highest - 0.05f && (float.IsNaN(seam) || System.Math.Abs(height) < System.Math.Abs(seam))) seam = height;
            return seam;
        }

        // Reads this window's frame points, its room face and the opening inside it.
        private static void MeasureFrameOpening(InteriorWindowOpening opening, Vector3[] world, bool frameBeside, float seam, out bool[] near, out float roomFace, out float left, out float right, out float bottom)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            roomFace = float.MaxValue;
            // A frame beside the glass may hold other windows' frames too: only this window's part counts.
            near = new bool[world.Length];
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                near[innerIndex] = !frameBeside || IsNearOpening(NoGarbageMath.Sub(world[innerIndex], origin), opening, rightDirection, upDirection, outwardDirection);
                if (near[innerIndex]) roomFace = System.Math.Min(roomFace, NoGarbageMath.Dot(NoGarbageMath.Sub(world[innerIndex], origin), outwardDirection));
            }
            left = float.MinValue;
            right = float.MaxValue;
            bottom = float.MinValue;
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                float depthCoordinate = NoGarbageMath.Dot(cornerOffset, outwardDirection), rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                if (depthCoordinate > roomFace + 0.01f || System.Math.Abs(upCoordinate - seam) < 0.1f) continue;
                if (rightCoordinate < 0f) left = System.Math.Max(left, rightCoordinate); else right = System.Math.Min(right, rightCoordinate);
                if (upCoordinate < seam) bottom = System.Math.Max(bottom, upCoordinate);
            }
        }

        // Takes edges the frame read badly from the glass instead; returns the bays of a double window, or null.
        private static float[] FitSidesToGlass(InteriorWindowOpening opening, MeshFilter glassMeshFilter, Vector3[] glassVerts, bool sharedGlass, float reach, float lowest, ref float left, ref float right, ref float bottom)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, outwardDirection = opening.Outward;
            // A frame's room-most points can stand on one side only, so an edge more than a few centimetres off the glass's own is taken from the glass instead.
            float glassLeft = float.MaxValue, glassRight = float.MinValue;
            foreach (var vertex in glassVerts)
            {
                float rightCoordinate = NoGarbageMath.Dot(NoGarbageMath.Sub(glassMeshFilter.transform.TransformPoint(vertex), origin), rightDirection);
                glassLeft = System.Math.Min(glassLeft, rightCoordinate); glassRight = System.Math.Max(glassRight, rightCoordinate);
            }
            // A double window has two bays with a post between: each is a sash, with the glass's own sides.
            float[] bays = GlassBays(glassMeshFilter, origin, rightDirection, outwardDirection, sharedGlass ? reach : float.MaxValue);
            if (bays != null) { left = glassLeft; right = glassRight; }
            if (left == float.MinValue || System.Math.Abs(left - glassLeft) > SASH_EDGE_OFF_GLASS) left = glassLeft;
            if (right == float.MaxValue || System.Math.Abs(right - glassRight) > SASH_EDGE_OFF_GLASS) right = glassRight;
            if (bottom == float.MinValue || System.Math.Abs(bottom - lowest) > SASH_EDGE_OFF_GLASS) bottom = lowest;
            // The sides stand alike round the glass.
            float outsideLeft = glassLeft - left, outsideRight = right - glassRight;
            if (System.Math.Abs(outsideLeft - outsideRight) > 0.02f) { if (outsideLeft > outsideRight) left = glassLeft - outsideRight; else right = glassRight + outsideLeft; }
            return bays;
        }

        // The lowest and highest points of the frame's rail round the seam.
        private static void ReadMeetingRail(InteriorWindowOpening opening, Vector3[] world, bool[] near, float[] bays, float left, float right, float seam, out float railLow, out float railHigh)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            railLow = float.MaxValue;
            railHigh = float.MinValue;
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                float rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                // The rail runs into the jambs; only the room side is read, as outer trim can be ragged.
                if (NoGarbageMath.Dot(cornerOffset, outwardDirection) >= 0f || !InBays(rightCoordinate, bays, left, right, 0.1f) || System.Math.Abs(upCoordinate - seam) > 0.15f) continue;
                railLow = System.Math.Min(railLow, upCoordinate); railHigh = System.Math.Max(railHigh, upCoordinate);
            }
        }

        // Narrows each bay's sides to where its rail meets the jamb or post.
        private static void NarrowBaysToRail(InteriorWindowOpening opening, Vector3[] world, bool[] near, float[] bays, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            for (int bayIndex = 0; bayIndex < bays.Length; bayIndex += 2)
            {
                float lowerBound = float.MaxValue, upperBound = float.MinValue;
                for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
                {
                    if (!near[innerIndex]) continue;
                    Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                    float rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                    if (NoGarbageMath.Dot(cornerOffset, outwardDirection) >= 0f || System.Math.Abs(upCoordinate - seam) > 0.1f || rightCoordinate < bays[bayIndex] - 0.03f || rightCoordinate > bays[bayIndex + 1] + 0.03f) continue;
                    lowerBound = System.Math.Min(lowerBound, rightCoordinate); upperBound = System.Math.Max(upperBound, rightCoordinate);
                }
                if (lowerBound > bays[bayIndex] && lowerBound - bays[bayIndex] < SASH_EDGE_OFF_GLASS) bays[bayIndex] = lowerBound;
                if (upperBound < bays[bayIndex + 1] && bays[bayIndex + 1] - upperBound < SASH_EDGE_OFF_GLASS) bays[bayIndex + 1] = upperBound;
            }
        }

        // How far into the room the frame's rail stands.
        private static float FindRailFace(InteriorWindowOpening opening, Vector3[] world, bool[] near, float[] bays, float left, float right, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float railFace = 0f;
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                if (System.Math.Abs(NoGarbageMath.Dot(cornerOffset, upDirection) - seam) < 0.1f && InBays(NoGarbageMath.Dot(cornerOffset, rightDirection), bays, left, right, 0.01f))
                    railFace = System.Math.Min(railFace, NoGarbageMath.Dot(cornerOffset, outwardDirection));
            }
            return railFace;
        }

        // Cuts the room-side half out of the frame's rail, so the sash can pass it.
        private static void CutFrameRail(InteriorWindowOpening opening, WindowSash sash, MeshFilter frameMeshFilter, Vector3[] world, bool[] near, float[] bays, float left, float right, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            var frameTransform = frameMeshFilter.transform;
            sash.FrameMf = frameMeshFilter;
            sash.FrameOwn = frameMeshFilter.sharedMesh;
            sash.FrameCut = Object.Instantiate(sash.FrameOwn);
            var frameVertices = CopyVerts(sash.FrameOwn);
            for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
            {
                if (!near[innerIndex]) continue;
                Vector3 cornerOffset = NoGarbageMath.Sub(world[innerIndex], origin);
                float depthCoordinate = NoGarbageMath.Dot(cornerOffset, outwardDirection), rightCoordinate = NoGarbageMath.Dot(cornerOffset, rightDirection), upCoordinate = NoGarbageMath.Dot(cornerOffset, upDirection);
                // A double window's bays end at the jambs already: its cut stays inside them.
                if (depthCoordinate >= 0f || System.Math.Abs(upCoordinate - seam) >= 0.1f || !InBays(rightCoordinate, bays, left, right, bays != null ? 0.01f : 0.1f)) continue;
                frameVertices[innerIndex] = frameTransform.InverseTransformPoint(NoGarbageMath.AddScaled(world[innerIndex], outwardDirection, -depthCoordinate));
            }
            sash.FrameCut.vertices = frameVertices;
            sash.FrameCut.RecalculateBounds();
            frameMeshFilter.sharedMesh = sash.FrameCut;
        }

        // Builds the sash's bars and gives them the frame's material.
        private static void AddSashBars(InteriorWindowOpening opening, WindowSash sash, MeshFilter frameMeshFilter, bool frameBeside, float left, float right, float seam, float sashTop, float railLow, float railHigh, float backOffset, float frontOffset)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            Transform paneRoot = opening.PaneRoot;
            sash.SashMesh = BuildSashMesh(paneRoot, origin, rightDirection, upDirection, outwardDirection, sash.Bays ?? new[] { sash.EdgeLeft, sash.EdgeRight }, sash.EdgeBottom, sashTop, backOffset, frontOffset);
            var frameRenderer = frameMeshFilter.GetComponent<MeshRenderer>();
            var sashMaterial = frameRenderer.sharedMaterial;
            // A frame beside the glass gives its own texture and the material of the part the rail is in.
            if (frameBeside && railLow < railHigh)
            {
                var faces = LayBarsOnFrame(sash.SashMesh, paneRoot, frameMeshFilter, origin, upDirection, rightDirection, outwardDirection, railLow, railHigh, left + 0.04f, Vector2.zero);
                int triangle;
                faces.TextureCoordinateAt(new Vector2(seam, (left + right) * 0.5f), Vector2.zero, out triangle);
                sashMaterial = faces.MaterialOf(triangle, frameRenderer, sashMaterial);
            }
            sash.GameObject.AddComponent<MeshFilter>().sharedMesh = sash.SashMesh;
            var sashRenderer = sash.GameObject.AddComponent<MeshRenderer>();
            sashRenderer.sharedMaterial = sashMaterial;
            if (frameBeside) sashRenderer.lightProbeUsage = frameRenderer.lightProbeUsage;
        }

        // Splits the glass at the seam: the upper pane stays, the lower one rides on the sash.
        private static void HangLowerPaneOnSash(InteriorWindowOpening opening, WindowSash sash, MeshFilter glassMeshFilter, MeshRenderer glassRenderer, Mesh glassSource, bool sharedGlass, float reach, float seam)
        {
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            sash.GlassMf = glassMeshFilter;
            sash.GlassRenderer = glassRenderer;
            sash.GlassOwn = glassSource;
            sash.GlassUpper = CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, origin, upDirection, seam, true);
            sash.GlassLower = CutMeshAtSeam(sash.GlassOwn, glassMeshFilter.transform, origin, upDirection, seam, false);
            // The glass runs on into the frame; on the sash it would show past it as the sash moves.
            KeepInsideSash(sash.GlassLower, glassMeshFilter.transform, origin, rightDirection, upDirection, sash);
            if (sharedGlass) KeepOwnTriangles(sash.GlassLower, glassSource, glassMeshFilter.transform, origin, rightDirection, outwardDirection, reach);
            glassMeshFilter.sharedMesh = sash.GlassUpper;
            var lowGlassGameObject = new GameObject("SI_SashGlass");
            lowGlassGameObject.layer = glassMeshFilter.gameObject.layer;
            lowGlassGameObject.transform.SetParent(sash.GameObject.transform, false);
            lowGlassGameObject.transform.position = glassMeshFilter.transform.position + outwardDirection * sash.SashMid;
            lowGlassGameObject.transform.rotation = glassMeshFilter.transform.rotation;
            lowGlassGameObject.transform.localScale = glassMeshFilter.transform.localScale;
            lowGlassGameObject.AddComponent<MeshFilter>().sharedMesh = sash.GlassLower;
            sash.LowGlass = lowGlassGameObject.AddComponent<MeshRenderer>();
            FollowGlass(sash);
        }

        // A copy of the mesh with every point on the wrong side of the seam brought onto it.
        private static void KeepInsideSash(Mesh mesh, Transform transform, Vector3 origin, Vector3 right, Vector3 up, WindowSash sash)
        {
            var localVertices = CopyVerts(mesh);
            for (int index = 0; index < localVertices.Length; index++)
            {
                Vector3 worldPoint = transform.TransformPoint(localVertices[index]);
                float rightCoordinate = Vector3.Dot(worldPoint - origin, right), upCoordinate = Vector3.Dot(worldPoint - origin, up);
                float clampedRight = Mathf.Clamp(rightCoordinate, sash.EdgeLeft, sash.EdgeRight), clampedUp = Mathf.Max(upCoordinate, sash.EdgeBottom);
                if (clampedRight != rightCoordinate || clampedUp != upCoordinate) localVertices[index] = transform.InverseTransformPoint(worldPoint + right * (clampedRight - rightCoordinate) + up * (clampedUp - upCoordinate));
            }
            mesh.vertices = localVertices;
            mesh.RecalculateBounds();
        }

        private static Mesh CutMeshAtSeam(Mesh own, Transform transform, Vector3 origin, Vector3 up, float seam, bool keepUpper)
        {
            var mesh = Object.Instantiate(own);
            var localVertices = CopyVerts(own);
            for (int index = 0; index < localVertices.Length; index++)
            {
                Vector3 worldPoint = transform.TransformPoint(localVertices[index]);
                float upCoordinate = Vector3.Dot(worldPoint - origin, up);
                if (keepUpper ? upCoordinate < seam : upCoordinate > seam) localVertices[index] = transform.InverseTransformPoint(worldPoint + up * (seam - upCoordinate));
            }
            mesh.vertices = localVertices;
            mesh.RecalculateBounds();
            return mesh;
        }

        // Four bars round the lower pane: rails between the stiles, so no faces overlap at the corners.
        // The game's glass mesh, when a sash of a window sharing it has swapped in its cut copy.
        internal static Mesh OriginalGlassMesh(Mesh current)
        {
            foreach (var windowSash in s_WindowSashes) if (windowSash.GlassUpper == current && windowSash.GlassOwn != null) return windowSash.GlassOwn;
            foreach (var held in s_OutsideSashes) if (held.Sash != null && held.Sash.GlassUpper == current && held.Sash.GlassOwn != null) return held.Sash.GlassOwn;
            return current;
        }

        private static bool IsOwnGlassPoint(Vector3 fromCentre, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            return Mathf.Abs(Vector3.Dot(fromCentre, rightDirection)) <= reach && Mathf.Abs(Vector3.Dot(fromCentre, outwardDirection)) <= 0.03f;
        }

        // The glass mesh's points (its own space) on this window's plane and within reach across it.
        private static Vector3[] OwnGlassVerts(Mesh mesh, Transform transform, Vector3 origin, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            var own = new List<Vector3>();
            foreach (var vertex in mesh.vertices) if (reach == float.MaxValue || IsOwnGlassPoint(transform.TransformPoint(vertex) - origin, rightDirection, outwardDirection, reach)) own.Add(vertex);
            return own.ToArray();
        }

        // Drops the triangles of the other windows sharing the glass.
        private static void KeepOwnTriangles(Mesh mesh, Mesh source, Transform transform, Vector3 origin, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            var sourceVertices = source.vertices;
            var triangles = mesh.triangles;
            var kept = new List<int>();
            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                bool own = true;
                for (int deepIndex = 0; deepIndex < 3; deepIndex++) if (!IsOwnGlassPoint(transform.TransformPoint(sourceVertices[triangles[index + deepIndex]]) - origin, rightDirection, outwardDirection, reach)) own = false;
                if (own) { kept.Add(triangles[index]); kept.Add(triangles[index + 1]); kept.Add(triangles[index + 2]); }
            }
            mesh.triangles = kept.ToArray();
        }

        private static bool IsNearOpening(Vector3 fromCentre, InteriorWindowOpening opening, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection)
        {
            float outwardCoordinate = NoGarbageMath.Dot(fromCentre, outwardDirection);
            return System.Math.Abs(NoGarbageMath.Dot(fromCentre, rightDirection)) <= opening.GlassWidth * 0.5f + 0.15f
                && System.Math.Abs(NoGarbageMath.Dot(fromCentre, upDirection)) <= opening.GlassHeight * 0.5f + 0.2f && outwardCoordinate > -0.25f && outwardCoordinate < 0.1f;
        }

        // A frame mesh beside the glass, not under the window object: the one with the most points round
        // this window (the farmhouse parlour bay's frames are one mesh for its three windows).
        private static MeshFilter FindFrameBeside(InteriorWindowOpening opening, float reach)
        {
            var paneRoot = opening.PaneRoot;
            if (paneRoot == null || paneRoot.parent == null) return null;
            MeshFilter best = null;
            int bestCount = 7;
            Vector3 origin = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            // Beside the window object, beside the group holding the house's glass (Coastal House H), or the
            // group itself (Grey Mother's: the house's interior mesh holds the frames, its panes under it).
            var candidates = new List<Transform> { paneRoot.parent };
            var places = paneRoot.parent.parent != null ? new[] { paneRoot.parent, paneRoot.parent.parent } : new[] { paneRoot.parent };
            foreach (var place in places)
                for (int childIndex = 0; childIndex < place.childCount; childIndex++) if (place.GetChild(childIndex) != paneRoot.parent) candidates.Add(place.GetChild(childIndex));
            foreach (var child in candidates)
                {
                    if (child == paneRoot || child.name.Contains("Glass") || child.name.Contains("Glow") || child.name.Contains("Shadow")
                        || child.name.Contains("Walls") || child.name.StartsWith("SI_")) continue;
                    var meshFilter = child.GetComponent<MeshFilter>();
                    var renderer = child.GetComponent<MeshRenderer>();
                    if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable || renderer == null) continue;
                    if (opening.Glass != null && opening.Glass.Contains(renderer)) continue;
                    int count = 0;
                    foreach (var worldVertex in WorldVerts(meshFilter)) if (IsNearOpening(NoGarbageMath.Sub(worldVertex, origin), opening, rightDirection, upDirection, outwardDirection)) count++;
                    if (count > bestCount) { bestCount = count; best = meshFilter; }
                }
            return best;
        }

        // True when r is on a sash: within a bay, or between left and right for one sash, give or take margin.
        internal static bool InBays(float acrossCoordinate, float[] bays, float left, float right, float margin)
        {
            if (bays == null) return acrossCoordinate >= left - margin && acrossCoordinate <= right + margin;
            // The margin reaches into the jambs only; the posts between bays keep their shape (they were notched).
            for (int bayIndex = 0; bayIndex < bays.Length; bayIndex += 2)
            {
                float lowerBound = bays[bayIndex] - (bayIndex == 0 ? margin : 0.01f), upperBound = bays[bayIndex + 1] + (bayIndex + 2 >= bays.Length ? margin : 0.01f);
                if (acrossCoordinate >= lowerBound && acrossCoordinate <= upperBound) return true;
            }
            return false;
        }

        // The stretches across the window that glass covers, as left/right pairs when two or more are separated by a post of at least 5 cm; otherwise null.
        private static float[] GlassBays(MeshFilter glassMeshFilter, Vector3 origin, Vector3 rightDirection, Vector3 outwardDirection, float reach)
        {
            var vertices = OriginalGlassMesh(glassMeshFilter.sharedMesh).vertices;
            var across = new float[vertices.Length];
            var own = new bool[vertices.Length];
            for (int index = 0; index < vertices.Length; index++)
            {
                Vector3 cornerOffset = glassMeshFilter.transform.TransformPoint(vertices[index]) - origin;
                across[index] = Vector3.Dot(cornerOffset, rightDirection);
                own[index] = Mathf.Abs(across[index]) <= reach && Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) <= 0.03f;
            }
            var spans = new List<Vector2>();
            var triangles = OriginalGlassMesh(glassMeshFilter.sharedMesh).triangles;
            for (int index = 0; index + 2 < triangles.Length; index += 3)
            {
                if (!own[triangles[index]] || !own[triangles[index + 1]] || !own[triangles[index + 2]]) continue;
                float firstAcross = across[triangles[index]], secondAcross = across[triangles[index + 1]], thirdAcross = across[triangles[index + 2]];
                spans.Add(new Vector2(Mathf.Min(firstAcross, Mathf.Min(secondAcross, thirdAcross)), Mathf.Max(firstAcross, Mathf.Max(secondAcross, thirdAcross))));
            }
            if (spans.Count == 0) return null;
            spans.Sort((first, second) => first.x.CompareTo(second.x));
            var bays = new List<float> { spans[0].x, spans[0].y };
            foreach (var span in spans)
            {
                if (span.x > bays[bays.Count - 1] + 0.05f) { bays.Add(span.x); bays.Add(span.y); }
                else bays[bays.Count - 1] = Mathf.Max(bays[bays.Count - 1], span.y);
            }
            return bays.Count >= 4 ? bays.ToArray() : null;
        }

        private static Mesh BuildSashMesh(Transform paneRoot, Vector3 origin, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection,
                                          float leftEdge, float rightEdge, float bottomEdge, float topEdge, float backOffset, float frontOffset)
        {
            return BuildSashMesh(paneRoot, origin, rightDirection, upDirection, outwardDirection, new[] { leftEdge, rightEdge }, bottomEdge, topEdge, backOffset, frontOffset);
        }

        private static Mesh BuildSashMesh(Transform paneRoot, Vector3 origin, Vector3 rightDirection, Vector3 upDirection, Vector3 outwardDirection,
                                          float[] bays, float bottomEdge, float topEdge, float backOffset, float frontOffset)
        {
            var vertices = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            float barWidth = SASH_BAR;
            for (int bayIndex = 0; bayIndex + 1 < bays.Length; bayIndex += 2)
            {
                float leftEdge = bays[bayIndex], rightEdge = bays[bayIndex + 1];
                AddSashBar(vertices, uvs, triangles, leftEdge + barWidth, rightEdge - barWidth, bottomEdge, bottomEdge + barWidth, backOffset, frontOffset);
                AddSashBar(vertices, uvs, triangles, leftEdge + barWidth, rightEdge - barWidth, topEdge - SASH_TOP_RAIL, topEdge, backOffset, frontOffset);
                AddSashBar(vertices, uvs, triangles, leftEdge, leftEdge + barWidth, bottomEdge, topEdge, backOffset, frontOffset);
                AddSashBar(vertices, uvs, triangles, rightEdge - barWidth, rightEdge, bottomEdge, topEdge, backOffset, frontOffset);
            }

            var local = new Vector3[vertices.Count];
            for (int index = 0; index < local.Length; index++)
                local[index] = paneRoot.InverseTransformPoint(origin + rightDirection * vertices[index].x + upDirection * vertices[index].y + outwardDirection * vertices[index].z);
            WindSashFaces(local, triangles);
            var mesh = new Mesh { name = "SI_Sash" };
            mesh.vertices = local;
            mesh.uv = uvs.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // One box in (right, up, out), grain along its long side.
        internal static void AddSashBar(List<Vector3> vertices, List<Vector2> uvs, List<int> triangles,
                                       float leftEdge, float rightEdge, float bottomEdge, float topEdge, float backOffset, float frontOffset)
        {
            var boxCorners = new Vector3[8];
            for (int index = 0; index < 8; index++) boxCorners[index] = new Vector3((index & 1) == 0 ? leftEdge : rightEdge, (index & 2) == 0 ? bottomEdge : topEdge, (index & 4) == 0 ? backOffset : frontOffset);
            int longAxis = topEdge - bottomEdge > rightEdge - leftEdge ? 1 : 0;
            int[][] faces = { new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 } };
            int[] faceAxis = { 0, 0, 1, 1, 2, 2 };
            for (int faceIndex = 0; faceIndex < 6; faceIndex++)
            {
                int firstVertexIndex = vertices.Count;
                int normalAxis = faceAxis[faceIndex];
                int firstTextureAxis = normalAxis == longAxis ? (normalAxis == 1 ? 0 : 1) : longAxis;
                int secondTextureAxis = 3 - normalAxis - firstTextureAxis;
                for (int deepIndex = 0; deepIndex < 4; deepIndex++)
                {
                    Vector3 cornerPoint = boxCorners[faces[faceIndex][deepIndex]];
                    vertices.Add(cornerPoint);
                    Vector3 cornerOffset = cornerPoint - boxCorners[0];
                    uvs.Add(new Vector2(SASH_TEXTURE_ORIGIN_X + SASH_TEXTURE_PER_METRE * cornerOffset[firstTextureAxis], SASH_TEXTURE_ORIGIN_Y + SASH_TEXTURE_PER_METRE * cornerOffset[secondTextureAxis]));
                }
                // Wound once the points are in the mesh's own space (WindSashFaces).
                triangles.Add(firstVertexIndex); triangles.Add(firstVertexIndex + 1); triangles.Add(firstVertexIndex + 2); triangles.Add(firstVertexIndex); triangles.Add(firstVertexIndex + 2); triangles.Add(firstVertexIndex + 3);
            }
        }

        // Each face turned to face away from its bar's middle; both windings at once made the normals cancel (black).
        internal static void WindSashFaces(Vector3[] vertices, List<int> triangles)
        {
            for (int barStart = 0; barStart < vertices.Length; barStart += 24)
            {
                Vector3 mid = Vector3.zero;
                for (int innerIndex = 0; innerIndex < 24; innerIndex++) mid += vertices[barStart + innerIndex];
                mid /= 24f;
                for (int faceIndex = 0; faceIndex < 6; faceIndex++)
                {
                    int faceStart = barStart + faceIndex * 4, triangleStart = (barStart / 24) * 36 + faceIndex * 6;
                    Vector3 faceNormal = Vector3.Cross(vertices[faceStart + 1] - vertices[faceStart], vertices[faceStart + 2] - vertices[faceStart]);
                    Vector3 faceCenter = (vertices[faceStart] + vertices[faceStart + 1] + vertices[faceStart + 2] + vertices[faceStart + 3]) * 0.25f;
                    if (Vector3.Dot(faceNormal, faceCenter - mid) > 0f) continue;
                    triangles[triangleStart + 1] = faceStart + 2; triangles[triangleStart + 2] = faceStart + 1;
                    triangles[triangleStart + 4] = faceStart + 3; triangles[triangleStart + 5] = faceStart + 2;
                }
            }
        }

        // The lower pane's glass shows when the game's glass does, in the material it has.
        internal static void FollowGlass(WindowSash sash)
        {
            // Every frame per sash: Unity's null tests and != leave garbage (NoGarbageMath.cs).
            if (!LiveObjectCheck.IsAlive(sash.LowGlass) || !LiveObjectCheck.IsAlive(sash.GlassRenderer)) return;
            bool shown = sash.GlassRenderer.enabled && !sash.NoGameGlass;
            if (sash.LowGlass.enabled != shown) sash.LowGlass.enabled = shown;
            var gameMaterial = sash.GlassRenderer.sharedMaterial;
            if (!NoGarbageMath.SameObject(sash.LowGlass.sharedMaterial, gameMaterial)) sash.LowGlass.sharedMaterial = gameMaterial;
        }

        // The cover layer's frost quad is cut at the seam once it exists, and again whenever it is remade.
        private static void FollowFrostLayer(WindowSash sash)
        {
            GameObject frost = null;
            CoverLayers.WindowCoverLayer layer = null;
            if (CoverLayers.WindowCoverLayers && sash.Opening < CoverLayers.s_CoverLayers.Count && sash.Opening < WindowPortals.s_WindowPortalOpenings.Count) layer = CoverLayers.s_CoverLayers[sash.Opening];
            if (layer != null) frost = layer.FrostGameObject;

            // Every frame per sash: Unity's null tests and != leave garbage (NoGarbageMath.cs).
            bool frostAlive = LiveObjectCheck.IsAlive(frost);
            if (!NoGarbageMath.SameObject(frost, sash.TrackedFrost))
            {
                DropSashFrost(sash);
                sash.TrackedFrost = frost;
                if (frostAlive) SplitSashFrost(sash, layer);
            }
            if (LiveObjectCheck.IsAlive(sash.LowFrost) && frostAlive)
            {
                bool frostActive = frost.activeSelf;
                if (sash.LowFrost.activeSelf != frostActive) sash.LowFrost.SetActive(frostActive);
            }
        }

        private static void SplitSashFrost(WindowSash sash, CoverLayers.WindowCoverLayer layer)
        {
            var meshFilter = layer.FrostGameObject.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) return;
            var opening = WindowPortals.s_WindowPortalOpenings[sash.Opening];
            // Along the sash's own axes: its Up is the way it slides, for a side slider the window's right.
            Vector3 origin = opening.GlassCenter, firstAxis = sash.Up, secondAxis = sash.Right, outwardDirection = opening.Outward;
            // A rectangle in world space; each corner is kept in its place in the quad, so the faces keep their winding.
            var localVertices = CopyVerts(meshFilter.sharedMesh);
            if (localVertices.Length != 4) return;
            Transform transform = meshFilter.transform;
            var originalTextureCoordinates = meshFilter.sharedMesh.uv;
            if (originalTextureCoordinates.Length != 4) return;
            var firstCoordinates = new float[4];
            var secondCoordinates = new float[4];
            for (int index = 0; index < 4; index++) { Vector3 cornerOffset = transform.TransformPoint(localVertices[index]) - origin; firstCoordinates[index] = Vector3.Dot(cornerOffset, firstAxis); secondCoordinates[index] = Vector3.Dot(cornerOffset, secondAxis); }
            float firstMinimum = Mathf.Min(Mathf.Min(firstCoordinates[0], firstCoordinates[1]), Mathf.Min(firstCoordinates[2], firstCoordinates[3])), firstMaximum = Mathf.Max(Mathf.Max(firstCoordinates[0], firstCoordinates[1]), Mathf.Max(firstCoordinates[2], firstCoordinates[3]));
            float secondMinimum = Mathf.Min(Mathf.Min(secondCoordinates[0], secondCoordinates[1]), Mathf.Min(secondCoordinates[2], secondCoordinates[3])), secondMaximum = Mathf.Max(Mathf.Max(secondCoordinates[0], secondCoordinates[1]), Mathf.Max(secondCoordinates[2], secondCoordinates[3]));
            if (firstMaximum - firstMinimum < 0.05f || secondMaximum - secondMinimum < 0.05f) return;
            float seamFraction = (sash.Seam - firstMinimum) / (firstMaximum - firstMinimum);
            if (seamFraction <= 0.01f || seamFraction >= 0.99f) return;

            // The upper part starts at the rail's top: from the seam it lay over the rail, hidden by the shut
            // sash's top rail, and showed below the raised one.
            float upperBottom = Mathf.Max(sash.Seam, sash.RailTop);
            sash.FrostOwn = meshFilter.sharedMesh;
            sash.FrostUpper = Object.Instantiate(sash.FrostOwn);
            var up = new Vector3[4];
            var textureCoordinateUp = new Vector2[4];
            for (int index = 0; index < 4; index++)
            {
                float clampedFirst = Mathf.Max(firstCoordinates[index], upperBottom);
                up[index] = transform.InverseTransformPoint(origin + firstAxis * clampedFirst + secondAxis * secondCoordinates[index] + outwardDirection * Vector3.Dot(transform.TransformPoint(localVertices[index]) - origin, outwardDirection));
                textureCoordinateUp[index] = QuadTextureCoordinate(firstCoordinates, secondCoordinates, originalTextureCoordinates, firstMinimum, firstMaximum, secondMinimum, secondMaximum, clampedFirst, secondCoordinates[index]);
            }
            sash.FrostUpper.vertices = up;
            sash.FrostUpper.uv = textureCoordinateUp;
            sash.FrostUpper.RecalculateBounds();
            meshFilter.sharedMesh = sash.FrostUpper;

            // The lower half on the sash, at the sash's depth, cut to the sash's edges: wider or lower, its
            // rim showed past the sash and moved with it.
            float left = Mathf.Max(secondMinimum, sash.EdgeLeft), right = Mathf.Min(secondMaximum, sash.EdgeRight), bottom = Mathf.Max(firstMinimum, sash.EdgeBottom);
            // A side slider's sash ends short of the seam, at the post.
            float top = Mathf.Min(sash.Seam, sash.RailTop);
            if (right - left < 0.05f || top - bottom < 0.05f) return;
            Transform sashTransform = sash.GameObject.transform;
            Vector3 plane = origin + outwardDirection * sash.SashMid;
            // One quad a bay, so a double window's post shows no frost between its sashes.
            var spans = sash.Bays ?? new[] { left, right };
            var ownTris = sash.FrostOwn.triangles;
            var ownNormals = sash.FrostOwn.normals;
            var ownColors = sash.FrostOwn.colors;
            var ownTangents = sash.FrostOwn.tangents;
            var low = new List<Vector3>();
            var textureCoordinateLow = new List<Vector2>();
            var lowNormals = new List<Vector3>();
            var lowColors = new List<Color>();
            var lowTangents = new List<Vector4>();
            var lowTris = new List<int>();
            for (int spanIndex = 0; spanIndex + 1 < spans.Length; spanIndex += 2)
            {
                float spanLeft = Mathf.Max(left, spans[spanIndex]), spanRight = Mathf.Min(right, spans[spanIndex + 1]);
                if (spanRight - spanLeft < 0.05f) continue;
                int first = low.Count;
                for (int innerIndex = 0; innerIndex < 4; innerIndex++)
                {
                    float edgeFirst = firstCoordinates[innerIndex] - firstMinimum < firstMaximum - firstCoordinates[innerIndex] ? bottom : top, rightValue = secondCoordinates[innerIndex] - secondMinimum < secondMaximum - secondCoordinates[innerIndex] ? spanLeft : spanRight;
                    low.Add(sashTransform.InverseTransformPoint(plane + firstAxis * edgeFirst + secondAxis * rightValue));
                    textureCoordinateLow.Add(QuadTextureCoordinate(firstCoordinates, secondCoordinates, originalTextureCoordinates, firstMinimum, firstMaximum, secondMinimum, secondMaximum, edgeFirst, rightValue));
                    if (ownNormals.Length == 4) lowNormals.Add(ownNormals[innerIndex]);
                    if (ownColors.Length == 4) lowColors.Add(ownColors[innerIndex]);
                    if (ownTangents.Length == 4) lowTangents.Add(ownTangents[innerIndex]);
                }
                foreach (int deepIndex in ownTris) lowTris.Add(first + deepIndex);
            }
            if (low.Count == 0) return;
            sash.FrostLower = new Mesh { name = "SI_SashFrost" };
            sash.FrostLower.vertices = low.ToArray();
            sash.FrostLower.uv = textureCoordinateLow.ToArray();
            if (lowNormals.Count == low.Count) sash.FrostLower.normals = lowNormals.ToArray();
            if (lowColors.Count == low.Count) sash.FrostLower.colors = lowColors.ToArray();
            if (lowTangents.Count == low.Count) sash.FrostLower.tangents = lowTangents.ToArray();
            sash.FrostLower.triangles = lowTris.ToArray();
            sash.FrostLower.RecalculateBounds();

            sash.LowFrost = new GameObject("SI_SashFrost");
            sash.LowFrost.transform.SetParent(sashTransform, false);
            sash.LowFrost.AddComponent<MeshFilter>().sharedMesh = sash.FrostLower;
            var renderer = sash.LowFrost.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = layer.FrostMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        // The texture point at (a, b) of a rectangle quad, from its four corners' points.
        internal static Vector2 QuadTextureCoordinate(float[] firstCoordinates, float[] secondCoordinates, Vector2[] cornerTextureCoordinates, float firstMinimum, float firstMaximum, float secondMinimum, float secondMaximum, float at, float secondTarget)
        {
            float firstFraction = (at - firstMinimum) / (firstMaximum - firstMinimum), secondFraction = (secondTarget - secondMinimum) / (secondMaximum - secondMinimum);
            Vector2 textureCoordinateLowLow = Vector2.zero, textureCoordinateHighLow = Vector2.zero, textureCoordinateLowHigh = Vector2.zero, textureCoordinateHighHigh = Vector2.zero;
            for (int index = 0; index < 4; index++)
            {
                bool highFirst = firstCoordinates[index] - firstMinimum > firstMaximum - firstCoordinates[index], highSecond = secondCoordinates[index] - secondMinimum > secondMaximum - secondCoordinates[index];
                if (!highFirst && !highSecond) textureCoordinateLowLow = cornerTextureCoordinates[index]; else if (highFirst && !highSecond) textureCoordinateHighLow = cornerTextureCoordinates[index]; else if (!highFirst) textureCoordinateLowHigh = cornerTextureCoordinates[index]; else textureCoordinateHighHigh = cornerTextureCoordinates[index];
            }
            return Vector2.Lerp(Vector2.Lerp(textureCoordinateLowLow, textureCoordinateHighLow, firstFraction), Vector2.Lerp(textureCoordinateLowHigh, textureCoordinateHighHigh, firstFraction), secondFraction);
        }

        internal static void DropSashFrost(WindowSash sash)
        {
            if (sash.TrackedFrost != null && sash.FrostOwn != null)
            {
                var meshFilter = sash.TrackedFrost.GetComponent<MeshFilter>();
                if (meshFilter != null && meshFilter.sharedMesh == sash.FrostUpper) meshFilter.sharedMesh = sash.FrostOwn;
            }
            if (sash.LowFrost != null) Object.Destroy(sash.LowFrost);
            if (sash.FrostUpper != null) Object.Destroy(sash.FrostUpper);
            if (sash.FrostLower != null) Object.Destroy(sash.FrostLower);
            sash.LowFrost = null; sash.FrostUpper = null; sash.FrostLower = null; sash.FrostOwn = null; sash.TrackedFrost = null;
        }

        // Eased over SASH_SLIDE_SECONDS; the first frame after building takes the state as it is.
        private static void SlideSash(WindowSash sash, float target, float now)
        {
            if (sash.Shown < 0f) { sash.Shown = target; PlaceSash(sash); return; }
            if (sash.AnimStart < 0f)
            {
                if (sash.Shown == target) return;
                sash.AnimFrom = sash.Shown;
                sash.AnimStart = now;
            }
            float slideProgress = Mathf.Clamp01((now - sash.AnimStart) / SASH_SLIDE_SECONDS);
            slideProgress = slideProgress * slideProgress * (3f - 2f * slideProgress);
            sash.Shown = Mathf.Lerp(sash.AnimFrom, target, slideProgress);
            if (slideProgress >= 1f) { sash.Shown = target; sash.AnimStart = -1f; }
            PlaceSash(sash);
        }

        internal static void PlaceSash(WindowSash sash)
        {
            if (sash.HingedPanes != null) { HallWindows.PlaceHingedSash(sash, sash.Shown); return; }
            sash.GameObject.transform.localPosition = sash.PaneRoot.InverseTransformVector(sash.Up * (sash.Slide * sash.Shown));
        }

        // The interact hold on an openable window's target lands here.
        internal static void ToggleWindowOpen(int opening, GameObject soundAt)
        {
            // state: the room window, or the hall casement's own (room window + HallWindows.CASEMENT_STATE).
            if (SashOfState(opening) == null || WindowPortals.s_WindowPortalInstanceId == null) return;
            bool open = !IsRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, opening);
            SetRoomWindowOpen(WindowPortals.s_WindowPortalInstanceId, opening, open);
            try { if (soundAt != null) GameAudioManager.PlaySound(open ? "Play_SndMechDoorWoodOpen1" : "Play_SndMechDoorWoodClose1", soundAt); } catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-SASH] GameAudioManager.PlaySound failed", exception); }
            ModLogger.Info($"[WINDOW-SASH] {WindowPortals.s_WindowPortalInstanceId}: room window {opening} {((open ? "opened." : "closed."))}");
        }

        internal static readonly Dictionary<CoverLayers.WindowCoverLayer, OutsideOpenCut> s_OutsideOpenCuts = new Dictionary<CoverLayers.WindowCoverLayer, OutsideOpenCut>();
        private static readonly List<CoverLayers.WindowCoverLayer> s_OutsideOpenStale = new List<CoverLayers.WindowCoverLayer>();
        private static bool s_OutsideOpenFailed;

        internal static readonly List<OutsideSash> s_OutsideSashes = new List<OutsideSash>();

        // Every frame: a room handed back must lose its sash before the player stands in it.
        internal static void TickOutsideOpenWindows()
        {
            if (s_OutsideOpenFailed) return;
            try
            {
                // Layers made again or gone take their own uncut quad with them.
                s_OutsideOpenStale.Clear();
                foreach (var pair in s_OutsideOpenCuts)
                    if (!LiveObjectCheck.IsAlive(pair.Key.FrostGameObject) || !NoGarbageMath.SameObject(pair.Key.FrostGameObject, pair.Value.Frost)) s_OutsideOpenStale.Add(pair.Key);
                foreach (var layer in s_OutsideOpenStale) UncutOutsideFrost(layer);

                foreach (var held in s_OutsideSashes) held.Wanted = false;
                foreach (var outsideInBuilding in OutsideInBuildings.s_OutsideInBuildings)
                {
                    if (outsideInBuilding == null || outsideInBuilding.InstanceId == null) continue;
                    bool roomShown = outsideInBuilding.Borrowed && outsideInBuilding.InstanceId != WindowPortals.s_WindowPortalInstanceId;
                    BuildingWindowOverride row = null;
                    if (roomShown && (outsideInBuilding.Instance == null || outsideInBuilding.Instance.Config == null || !BuildingWindowOverrides.TryGetBuildingWindowOverride(outsideInBuilding.Instance.Config.ExteriorShellPrefabName, out row))) row = null;
                    int count = System.Math.Max(outsideInBuilding.Covers.Count, outsideInBuilding.ApertureRoomWindow.Count);
                    for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
                    {
                        int room = apertureIndex < outsideInBuilding.ApertureRoomWindow.Count ? outsideInBuilding.ApertureRoomWindow[apertureIndex] : -1;
                        var layer = apertureIndex < outsideInBuilding.Covers.Count ? outsideInBuilding.Covers[apertureIndex] : null;

                        // A double window's second half opens with its first half's room window: its cover is cut the same way.
                        int glassAperture = BrokenGlass.GlassApertureOf(outsideInBuilding, apertureIndex);
                        if (room < 0 && glassAperture >= 0 && glassAperture != apertureIndex)
                        {
                            int leaderRoom = outsideInBuilding.ApertureRoomWindow[glassAperture];
                            bool leaderOpen = SeamlessInteriorsMod.OpenableWindows && IsRoomWindowOpen(outsideInBuilding.InstanceId, leaderRoom);
                            if (!LiveObjectCheck.IsAlive(layer?.FrostGameObject) || glassAperture >= outsideInBuilding.ApertureOpenings.Count
                                || GarageWindows.IsHingedWindow(outsideInBuilding.ApertureOpenings[glassAperture])) continue;
                            bool followerCut = s_OutsideOpenCuts.ContainsKey(layer);
                            if (leaderOpen && !followerCut) CutOutsideFrost(layer, OutsideSeamShare(outsideInBuilding.InstanceId, leaderRoom));
                            else if (!leaderOpen && followerCut) UncutOutsideFrost(layer);
                            continue;
                        }
                        bool open = SeamlessInteriorsMod.OpenableWindows && room >= 0 && IsRoomWindowOpen(outsideInBuilding.InstanceId, room);

                        // Open or shut: the sash is part of the window.
                        bool waitingForBuildTurn = false;
                        bool sashHere = roomShown && room >= 0 && apertureIndex < outsideInBuilding.ApertureOpenings.Count && IsOpenableWindow(row, room, outsideInBuilding.ApertureOpenings[apertureIndex])
                                     && KeepOutsideSash(outsideInBuilding.InstanceId, room, outsideInBuilding.ApertureOpenings[apertureIndex], layer, open, out waitingForBuildTurn);
                        // Its cover is left as it is until the sash is there: a cut made without it would take the wrong seam.
                        if (waitingForBuildTurn) continue;

                        // Open, the building's cover is cut at the rail and the sash carries its lower part up; shut, the whole cover is the glass on the snow bank's plane.
                        bool hall = room >= 0 && apertureIndex < outsideInBuilding.ApertureOpenings.Count && GarageWindows.IsHingedWindow(outsideInBuilding.ApertureOpenings[apertureIndex]);
                        bool layerFrostAlive = layer != null && LiveObjectCheck.IsAlive(layer.FrostGameObject);   // Unity's != leaves garbage (NoGarbageMath.cs)
                        if (layerFrostAlive && hall)
                        {
                            // The hall's cover loses the cells of whichever of its panes stand open.
                            int mask = (open ? 1 : 0) | (SeamlessInteriorsMod.OpenableWindows && IsRoomWindowOpen(outsideInBuilding.InstanceId, room + HallWindows.CASEMENT_STATE) ? 2 : 0);
                            OutsideOpenCut had;
                            bool cut = s_OutsideOpenCuts.TryGetValue(layer, out had);
                            if (cut && had.Mask != mask) { UncutOutsideFrost(layer); cut = false; }
                            if (mask != 0 && !cut) HallWindows.CutHallOutsideFrost(layer, mask, GarageWindows.OpensWhole(outsideInBuilding.ApertureOpenings[apertureIndex]), SingleCasements.IsRadarUpperCasement(outsideInBuilding.ApertureOpenings[apertureIndex]));
                            if (sashHere) HallWindows.KeepHallSashCovers(outsideInBuilding.InstanceId, room, layer, outsideInBuilding.ApertureOpenings[apertureIndex]);
                            HallWindows.ShowMullionTop(outsideInBuilding.Instance, apertureIndex, GarageWindows.OpensWhole(outsideInBuilding.ApertureOpenings[apertureIndex]) ? mask == 0 : (mask & 2) == 0);
                        }
                        else if (layerFrostAlive)
                        {
                            bool wantCut = open;
                            bool cut = s_OutsideOpenCuts.ContainsKey(layer);
                            if (wantCut && !cut) CutOutsideFrost(layer, OutsideSeamShare(outsideInBuilding.InstanceId, room));
                            else if (!wantCut && cut) UncutOutsideFrost(layer);
                            if (sashHere) KeepSashCover(outsideInBuilding.InstanceId, room, layer);
                        }
                    }
                }
                for (int index = s_OutsideSashes.Count - 1; index >= 0; index--)
                {
                    var held = s_OutsideSashes[index];
                    if (held.Wanted && (held.Sash == null || (LiveObjectCheck.IsAlive(held.Sash.GameObject) && LiveObjectCheck.IsAlive(held.Sash.PaneRoot))))
                    {
                        if (held.Extra != null) foreach (var windowSash in held.Extra) FollowGlass(windowSash);
                        else if (held.Sash != null) FollowGlass(held.Sash);
                        continue;
                    }
                    DropSashCover(held);
                    HallWindows.TeardownOutsideSash(held);
                    s_OutsideSashes.RemoveAt(index);
                }
            }
            catch (System.Exception exception)
            {
                s_OutsideOpenFailed = true;
                try { TeardownOutsideSashes(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-SASH] TeardownOutsideSashes failed", cleanupException); }
                ModLogger.ErrorOnce("[WINDOW-SASH] Open windows seen from outside turned off after an error", exception);
            }
        }

        // Window models that are upward-sliding sash windows, matched on the window object or a child of it so LOD names count.
        private static readonly string[] SLIDE_UP_WINDOW_MODELS =
        {
            "OBJ_LakeCabinWindowA", "OBJ_LakeCabinWindowB", "Obj_WindowCabinA2", "STR_FarmHouseWindowA", "STR_FarmHouseWindowB", "STR_FarmHouseWindowC",
            "STR_FarmHouseWindowDoubleA", "STR_FarmHouseWindowDoubleB", "STR_FarmHouseParlourRoomWindowGlass",
            "STR_CoastalHouseHWindowsGlass", "STR_GreyMothersHouseInt",
        };

        // Two panes side by side; the left one slides right.
        private static readonly string[] SLIDE_RIGHT_WINDOW_MODELS = { "STR_GlassPane_Single" };
        // Two panes one over the other, a pane per sash; the lower one slides up.
        private static readonly string[] PANE_SLIDE_UP_WINDOW_MODELS = { "STR_GlassPaneVertical_Single" };
        // Glass-only windows whose frame is the room's walls; see BuildGlassOnlySash.
        private static readonly string[] GLASS_ONLY_SLIDE_UP_MODELS = { "STR_LighthouseB_IntWindow" };
        // Panes this close count as meeting edge to edge; the sash stands this far into the room off the glass.
        private const float GLASS_ONLY_SEAM_TOUCH = 0.003f, GLASS_ONLY_SASH_IN = 0.01f;

        private static bool IsSlideUpWindowModel(InteriorWindowOpening opening) { return IsWindowModel(opening, SLIDE_UP_WINDOW_MODELS); }
        private static bool IsSlideRightWindowModel(InteriorWindowOpening opening) { return IsWindowModel(opening, SLIDE_RIGHT_WINDOW_MODELS); }

        // Reading a name from the game allocates, and these are asked about every window every frame.
        private static readonly Dictionary<int, string[]> s_WindowModelNames = new Dictionary<int, string[]>();

        internal static bool IsWindowModel(InteriorWindowOpening opening, string[] models)
        {
            var paneRoot = opening.PaneRoot;
            if (!LiveObjectCheck.IsAlive(paneRoot)) return false;

            int paneId = paneRoot.GetInstanceID();
            string[] names;
            if (!s_WindowModelNames.TryGetValue(paneId, out names))
            {
                names = ReadWindowModelNames(paneRoot);
                s_WindowModelNames[paneId] = names;
            }

            for (int index = 0; index < names.Length; index++)
                if (StartsWithModel(names[index], models)) return true;
            return false;
        }

        // The pane's own name, its group's and its children's, any of which may carry the model.
        private static string[] ReadWindowModelNames(Transform paneRoot)
        {
            var names = new List<string> { paneRoot.name };
            // Coastal House H and Grey Mother's number their panes (Object022, GlassPane029); their group carries the model.
            if (paneRoot.parent != null) names.Add(paneRoot.parent.name);
            for (int childIndex = 0; childIndex < paneRoot.childCount; childIndex++) names.Add(paneRoot.GetChild(childIndex).name);
            return names.ToArray();
        }

        internal static bool StartsWithModel(string name, string[] models)
        {
            foreach (var model in models)
                if (name.StartsWith(model, System.StringComparison.OrdinalIgnoreCase)
                    && (name.Length == model.Length || !char.IsLetterOrDigit(name[model.Length]))) return true;
            return false;
        }

        // By its model, or listed in the building's row (row may be null).
        private static bool IsOpenableWindow(BuildingWindowOverride row, int roomWindow, InteriorWindowOpening opening)
        {
            if (opening.ViewOutOnly) return false;
            if (IsSlideUpWindowModel(opening) || IsSlideRightWindowModel(opening) || IsWindowModel(opening, PANE_SLIDE_UP_WINDOW_MODELS)
                || IsWindowModel(opening, GLASS_ONLY_SLIDE_UP_MODELS) || GarageWindows.IsHingedWindow(opening)) return true;
            if (row == null || row.OpenableWindows == null) return false;
            foreach (var entry in row.OpenableWindows) if (entry != null && entry.RoomWindow == roomWindow) return true;
            return false;
        }

        private const float OUTSIDE_SASH_RETRY_SECONDS = 2f;
        private const int OUTSIDE_SASH_MAXIMUM_ATTEMPTS = 3;

        // Failed builds per window object and room window; one that keeps failing is not built again.
        private static readonly Dictionary<long, int> s_OutsideSashFailures = new Dictionary<long, int>();

        private static long OutsideSashFailureKey(InteriorWindowOpening opening, int roomWindow)
        {
            return ((long)opening.PaneRoot.GetInstanceID() << 32) | (uint)roomWindow;
        }

        // When a new entry may first build: at once, or never for a window already given up.
        internal static float FirstOutsideSashAttemptTime(InteriorWindowOpening opening, int roomWindow)
        {
            int failureCount;
            bool givenUp = s_OutsideSashFailures.TryGetValue(OutsideSashFailureKey(opening, roomWindow), out failureCount)
                           && failureCount >= OUTSIDE_SASH_MAXIMUM_ATTEMPTS;
            return givenUp ? float.PositiveInfinity : 0f;
        }

        // Counts a failed build and returns when the next one may run.
        internal static float NextOutsideSashAttemptTime(string instanceId, InteriorWindowOpening opening, int roomWindow, string failureReason)
        {
            long failureKey = OutsideSashFailureKey(opening, roomWindow);
            int failureCount;
            s_OutsideSashFailures.TryGetValue(failureKey, out failureCount);
            s_OutsideSashFailures[failureKey] = ++failureCount;
            if (failureCount < OUTSIDE_SASH_MAXIMUM_ATTEMPTS) return Time.realtimeSinceStartup + OUTSIDE_SASH_RETRY_SECONDS;
            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINDOW-SASH] {instanceId}: room window {roomWindow} seen from outside stays without a sash: {failureReason}");
            return float.PositiveInfinity;
        }

        internal static void ForgetOutsideSashFailures(InteriorWindowOpening opening, int roomWindow)
        {
            s_OutsideSashFailures.Remove(OutsideSashFailureKey(opening, roomWindow));
        }

        private static int s_OutsideSashBuildFrame = -1;

        // One outside sash is built a frame, so a room shown from outside does not build all of them in one.
        internal static bool TryTakeOutsideSashBuildTurn()
        {
            if (s_OutsideSashBuildFrame == Time.frameCount) return false;
            s_OutsideSashBuildFrame = Time.frameCount;
            return true;
        }

        // True while the window has its sash standing in the borrowed room.
        private static bool KeepOutsideSash(string instanceId, int roomWindow, InteriorWindowOpening opening, CoverLayers.WindowCoverLayer layer, bool open, out bool waitingForBuildTurn)
        {
            waitingForBuildTurn = false;
            if (!SeamlessInteriorsMod.OpenableWindows) return false;
            // The room's own sash, there until the frame after the player leaves, still holds the glass cut.
            if (opening.PaneRoot == null) return false;
            // The hall's pair of hinged sashes.
            if (GarageWindows.IsHingedWindow(opening)) return HallWindows.KeepOutsideHallSashes(instanceId, roomWindow, opening, out waitingForBuildTurn);
            foreach (var inside in s_WindowSashes) if (inside.PaneRoot == opening.PaneRoot) return false;

            OutsideSash kept = null;
            foreach (var held in s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null)
            {
                kept = new OutsideSash { InstanceId = instanceId, RoomWindow = roomWindow, RetryAt = FirstOutsideSashAttemptTime(opening, roomWindow) };
                s_OutsideSashes.Add(kept);
            }
            kept.Wanted = true;

            // A failed build is tried again a little later, a limited number of times.
            if (kept.Sash == null && Time.realtimeSinceStartup >= kept.RetryAt)
            {
                if (!TryTakeOutsideSashBuildTurn()) { waitingForBuildTurn = true; return false; }
                string failureReason;
                kept.Sash = BuildSash(opening, roomWindow, false, out failureReason);
                if (kept.Sash == null) kept.RetryAt = NextOutsideSashAttemptTime(instanceId, opening, roomWindow, failureReason);
                else ForgetOutsideSashFailures(opening, roomWindow);
            }
            if (kept.Sash == null || kept.Sash.GameObject == null) return false;

            float target = open ? 1f : 0f;
            if (kept.Sash.Shown != target) { kept.Sash.Shown = target; PlaceSash(kept.Sash); }
            // Its pane is the building's cover, open or shut; the room's glass would be a second sheet.
            kept.Sash.NoGameGlass = true;
            return true;
        }

        // The sash's pane, once the building's cover has been cut at the rail.
        private static void KeepSashCover(string instanceId, int roomWindow, CoverLayers.WindowCoverLayer layer)
        {
            OutsideSash kept = null;
            foreach (var held in s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow) { kept = held; break; }
            if (kept == null || kept.Sash == null) return;

            bool coverWanted = s_OutsideOpenCuts.ContainsKey(layer);
            if (!coverWanted || kept.CoverFor != layer.FrostGameObject) { DropSashCover(kept); if (coverWanted) MakeSashCover(kept, layer); }
            if (kept.Cover != null && kept.Cover.activeSelf != layer.FrostGameObject.activeSelf) kept.Cover.SetActive(layer.FrostGameObject.activeSelf);
        }

        // The sash's pane in the room, textured with the lower part of the window's outside cover.
        private static void MakeSashCover(OutsideSash held, CoverLayers.WindowCoverLayer layer)
        {
            var sash = held.Sash;
            var cut = s_OutsideOpenCuts[layer];
            if (sash.LowGlass == null || sash.GlassLower == null) return;

            // In the sash's own space, so it rides up with it. The cover's texture runs along the room's right.
            Transform sashTransform = sash.GameObject.transform, lowGlassTransform = sash.LowGlass.transform;
            Vector3 right = sashTransform.InverseTransformDirection(sash.Right).normalized, up = sashTransform.InverseTransformDirection(sash.Up).normalized;
            Vector3 outward = sashTransform.InverseTransformDirection(sash.Outward).normalized;
            float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue, averageDepth = 0f;
            var vertices = CopyVerts(sash.GlassLower);
            foreach (var vertex in vertices)
            {
                Vector3 localPoint = sashTransform.InverseTransformPoint(lowGlassTransform.TransformPoint(vertex));
                float rightCoordinate = Vector3.Dot(localPoint, right), upCoordinate = Vector3.Dot(localPoint, up);
                minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                averageDepth += Vector3.Dot(localPoint, outward);
            }
            averageDepth = averageDepth / Mathf.Max(vertices.Length, 1) + SASH_COVER_PROUD;
            if (maximumRight - minimumRight < 0.05f || maximumUp - minimumUp < 0.05f) return;

            var mesh = new Mesh { name = "SI_SashCover" };
            mesh.vertices = new[] { right * minimumRight + up * minimumUp + outward * averageDepth, right * maximumRight + up * minimumUp + outward * averageDepth, right * minimumRight + up * maximumUp + outward * averageDepth, right * maximumRight + up * maximumUp + outward * averageDepth };
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, cut.Seam), new Vector2(1f, cut.Seam) };
            mesh.triangles = new[] { 0, 2, 1, 1, 2, 3, 0, 1, 2, 1, 3, 2 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            held.Cover = new GameObject("SI_SashCover");
            held.Cover.layer = sash.GameObject.layer;
            held.Cover.transform.SetParent(sashTransform, false);
            held.Cover.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = held.Cover.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = layer.FrostMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            held.CoverMesh = mesh;
            held.CoverFor = layer.FrostGameObject;
        }

        private static void DropSashCover(OutsideSash held)
        {
            if (held.Cover != null) Object.Destroy(held.Cover);
            if (held.CoverMesh != null) Object.Destroy(held.CoverMesh);
            held.Cover = null; held.CoverMesh = null; held.CoverFor = null;
            HallWindows.DropHallSashCovers(held);
        }

        internal static bool HasOutsideSashes(string instanceId)
        {
            foreach (var held in s_OutsideSashes) if (held.InstanceId == instanceId && held.Sash != null) return true;
            return false;
        }

        private static void TeardownOutsideSashes()
        {
            foreach (var held in s_OutsideSashes) { DropSashCover(held); HallWindows.TeardownOutsideSash(held); }
            s_OutsideSashes.Clear();
        }

        // Between the building's lower and upper pane, as the outside layer measured them; nothing for one pane.
        // The seam of the borrowed room's glass-only sash as a share of its glass; -1 for any other window.
        private static float OutsideSeamShare(string instanceId, int roomWindow)
        {
            foreach (var held in s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow && held.Sash != null) return held.Sash.SeamShare;
            return -1f;
        }

        // seamShare: where the panes meet edge to edge the shell's panes merge into one and give no seam; the
        // room's sash then says where it is, as a share of the glass.
        private static void CutOutsideFrost(CoverLayers.WindowCoverLayer layer, float seamShare = -1f)
        {
            float seam = float.NaN;
            if (layer.Panes != null && layer.Panes.Count >= 2)
            {
                float lowest = float.MaxValue;
                foreach (var pane in layer.Panes) lowest = Mathf.Min(lowest, pane[2]);
                float upperBottom = float.MaxValue;
                foreach (var pane in layer.Panes) if (pane[2] > lowest + 0.1f) upperBottom = Mathf.Min(upperBottom, pane[2]);
                float lowerTop = float.MinValue;
                if (upperBottom != float.MaxValue)
                    foreach (var pane in layer.Panes) if (pane[3] < upperBottom + 0.01f) lowerTop = Mathf.Max(lowerTop, pane[3]);
                if (lowerTop != float.MinValue) seam = (lowerTop + upperBottom) * 0.5f;
            }
            if (float.IsNaN(seam) && !(seamShare > 0f && seamShare < 1f)) return;

            var meshFilter = layer.FrostGameObject.GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh == null) return;
            var localVertices = CopyVerts(meshFilter.sharedMesh);
            if (localVertices.Length != 4) return;
            Transform transform = meshFilter.transform;
            float bottomCoordinate = Vector3.Dot(transform.TransformPoint(localVertices[0]) - layer.Center, layer.Up), topCoordinate = Vector3.Dot(transform.TransformPoint(localVertices[2]) - layer.Center, layer.Up);
            if (float.IsNaN(seam)) seam = bottomCoordinate + seamShare * (topCoordinate - bottomCoordinate);
            float seamFraction = (seam - bottomCoordinate) / (topCoordinate - bottomCoordinate);
            if (seamFraction <= 0.01f || seamFraction >= 0.99f) return;

            var cut = new OutsideOpenCut { Frost = layer.FrostGameObject, Own = meshFilter.sharedMesh, Cut = Object.Instantiate(meshFilter.sharedMesh), Seam = seamFraction };
            localVertices[0] = transform.InverseTransformPoint(transform.TransformPoint(localVertices[0]) + layer.Up * (seam - bottomCoordinate));
            localVertices[1] = transform.InverseTransformPoint(transform.TransformPoint(localVertices[1]) + layer.Up * (seam - bottomCoordinate));
            cut.Cut.vertices = localVertices;
            cut.Cut.uv = new[] { new Vector2(0, seamFraction), new Vector2(1, seamFraction), new Vector2(0, 1), new Vector2(1, 1) };
            cut.Cut.RecalculateBounds();
            meshFilter.sharedMesh = cut.Cut;
            s_OutsideOpenCuts[layer] = cut;
        }

        private static void UncutOutsideFrost(CoverLayers.WindowCoverLayer layer)
        {
            OutsideOpenCut cut;
            if (!s_OutsideOpenCuts.TryGetValue(layer, out cut)) return;
            s_OutsideOpenCuts.Remove(layer);
            if (cut.Frost != null)
            {
                var meshFilter = cut.Frost.GetComponent<MeshFilter>();
                if (meshFilter != null && meshFilter.sharedMesh == cut.Cut) meshFilter.sharedMesh = cut.Own;
            }
            if (cut.Cut != null) Object.Destroy(cut.Cut);
        }

        private static bool OutsideInHoldsFrames(string instanceId)
        {
            foreach (var outsideInBuilding in OutsideInBuildings.s_OutsideInBuildings)
                if (outsideInBuilding != null && outsideInBuilding.InstanceId == instanceId && outsideInBuilding.ResizedFrames.Count > 0) return true;
            return false;
        }

        // Everything the game's window had is given back: frame, glass and frost meshes.
        private static void TeardownWindowSashes()
        {
            foreach (var sash in s_WindowSashes) TeardownSash(sash);
            s_WindowSashes.Clear();
            s_WindowSashesKey = null;
            s_NextSashRoomWindow = 0;
        }

        internal static void TeardownSash(WindowSash sash)
        {
            try
            {
                // The view from outside resized the cut frame on the way out and keeps it to give back:
                // it gets the game's own mesh instead, or it would give back a destroyed one.
                if (sash.FrameCut != null)
                    foreach (var outsideInBuilding in OutsideInBuildings.s_OutsideInBuildings)
                        if (outsideInBuilding != null)
                            for (int innerIndex = 0; innerIndex < outsideInBuilding.ResizedFrameOriginals.Count; innerIndex++)
                                if (outsideInBuilding.ResizedFrameOriginals[innerIndex] == sash.FrameCut) outsideInBuilding.ResizedFrameOriginals[innerIndex] = sash.FrameOwn;
                DropSashFrost(sash);
                if (sash.FrameMf != null && sash.FrameMf.sharedMesh == sash.FrameCut) sash.FrameMf.sharedMesh = sash.FrameOwn;
                if (sash.GlassMf != null && sash.GlassMf.sharedMesh == sash.GlassUpper) sash.GlassMf.sharedMesh = sash.GlassOwn;
                // Renamed first: Destroy waits for the frame's end, and a sash built the same frame looks for the name.
                if (sash.GameObject != null) { sash.GameObject.name = "SI_Sash_Gone"; Object.Destroy(sash.GameObject); }
                if (sash.SashMesh != null) Object.Destroy(sash.SashMesh);
                if (sash.FrameCut != null) Object.Destroy(sash.FrameCut);
                if (sash.GlassUpper != null) Object.Destroy(sash.GlassUpper);
                if (sash.GlassLower != null) Object.Destroy(sash.GlassLower);
                if (sash.SharedGlass) HallWindows.ShowSharedGlass(sash);
                GarageWindows.ShowFrameTriangles(sash);
                if (sash.HingeStrip != null) { var stripFilter = sash.HingeStrip.GetComponent<MeshFilter>(); if (stripFilter != null && stripFilter.sharedMesh != null) Object.Destroy(stripFilter.sharedMesh); Object.Destroy(sash.HingeStrip); }
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-SASH] Destroying a sash's parts failed", exception); }
        }
    }
}
