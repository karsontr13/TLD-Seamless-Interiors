using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Straightens the uneven frames and mullions of the hall windows.
    internal static class HallWindowSquaring
    {
        // ─── SQUARING THE FRAME ───

        // Squaring a hall's frames the first time is slow, so a template is squared behind the loading screen.
        // Buildings copied from it get the squared meshes.
        internal static void PrepareTemplateHallWindows(InteriorConfig config, string baseName)
        {
            if (SeamlessInteriorsMod.s_PrefEnableWindowPortals == null || !SeamlessInteriorsMod.s_PrefEnableWindowPortals.Value) return;
            GameObject template;
            if (!Environment.s_PristineTemplates.TryGetValue(baseName, out template) || template == null || !HasHallGlass(template)) return;

            try
            {
                var startedAt = System.Diagnostics.Stopwatch.StartNew();
                var openings = WindowOpenings.FindInteriorWindowOpenings(new SeamlessInteriorInstance(config) { MasterInterior = template });
                GlassPieceOpenings.s_WindowOpeningsFound.Remove(template.GetInstanceID());
                SquareHallWindows(openings);
                ModLogger.Info($"[HALL-WINDOW] {baseName}: the hall windows were prepared on the template in {startedAt.Elapsed.TotalMilliseconds:F0} ms.");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce($"[HALL-WINDOW] {baseName}: the template's windows could not be prepared", exception);
            }
        }

        private static bool HasHallGlass(GameObject root)
        {
            foreach (var child in root.GetComponentsInChildren<Transform>(true))
                if (WindowSashes.StartsWithModel(child.name, HallWindows.HALL_GLASS_MODELS)) return true;
            return false;
        }

        // Before the room's covers measure its glass. The frame becomes a readable copy read from the GPU; the
        // glass a copy of its own. Each window's mullions and transom are then made straight, even and symmetric.
        internal static void SquareHallWindows(List<InteriorWindowOpening> openings)
        {
            try
            {
                MeshFilter glassMeshFilter = null;
                var hall = new List<InteriorWindowOpening>();
                foreach (var interiorWindowOpening in openings)
                    if (interiorWindowOpening.PaneRoot != null && HallWindows.IsHallWindow(interiorWindowOpening)) { hall.Add(interiorWindowOpening); if (glassMeshFilter == null) glassMeshFilter = interiorWindowOpening.PaneRoot.GetComponent<MeshFilter>(); }
                if (hall.Count == 0 || glassMeshFilter == null || glassMeshFilter.sharedMesh == null || !glassMeshFilter.sharedMesh.isReadable) return;
                MeshFilter frameMeshFilter = FindHallFrames(glassMeshFilter.transform);
                if (frameMeshFilter == null || frameMeshFilter.sharedMesh == null) return;
                long stepStart = PerfProbe.Begin();
                if (!frameMeshFilter.sharedMesh.isReadable)
                {
                    var renderer = frameMeshFilter.GetComponent<MeshRenderer>();
                    var copy = MeshReadback.ReadableCopyFromGpu(frameMeshFilter.sharedMesh, renderer != null ? renderer.sharedMaterials.Length : 1);
                    if (copy == null)
                    {
                        ModLogger.Warning("[HALL-WINDOW] The frame could not be copied from the GPU.");
                        return;
                    }
                    frameMeshFilter.sharedMesh = copy;
                    stepStart = PerfProbe.Step("hall-frame-gpu-copy", stepStart);
                }
                if (!glassMeshFilter.sharedMesh.name.EndsWith("_SI"))
                {
                    var copy = Object.Instantiate(glassMeshFilter.sharedMesh);
                    copy.name = glassMeshFilter.sharedMesh.name + "_SI";
                    glassMeshFilter.sharedMesh = copy;
                }

                var frameWorld = WindowSashes.WorldVerts(frameMeshFilter);
                var glassWorld = WindowSashes.WorldVerts(glassMeshFilter);
                // Plain arrays: the game's array type is copied on the way into a call, and the changes were lost.
                Vector3[] frameLocal = frameMeshFilter.sharedMesh.vertices;
                Vector3[] glassLocal = glassMeshFilter.sharedMesh.vertices;
                var toFrame = frameMeshFilter.transform.worldToLocalMatrix;
                var toGlass = glassMeshFilter.transform.worldToLocalMatrix;
                int moved = 0;
                int[] frameTris = frameMeshFilter.sharedMesh.triangles;
                Vector2[] frameTextureCoordinate = frameMeshFilter.sharedMesh.uv;
                var caps = new List<MullionCap>();
                foreach (var interiorWindowOpening in hall)
                {
                    MeshFilter unused;
                    List<Vector4> lower, upper;
                    if (HallPanes(interiorWindowOpening, out unused, out lower, out upper) && lower.Count == 2)
                        moved += SquareNarrowWindow(new WindowBasis { Center = interiorWindowOpening.GlassCenter, Right = interiorWindowOpening.Right, Up = interiorWindowOpening.Up, Outward = interiorWindowOpening.Outward }, interiorWindowOpening.GlassWidth, interiorWindowOpening.GlassHeight, new[] { frameWorld, glassWorld }, new[] { frameLocal, glassLocal }, new[] { toFrame, toGlass }, new[] { frameTris, null }, new[] { frameTextureCoordinate, null }, (set, index) => set == 1, NARROW_UPPER_GLASS_IN, caps, null);
                    else moved += SquareHallWindow(interiorWindowOpening, frameWorld, glassWorld, frameLocal, glassLocal, toFrame, toGlass);
                }
                frameMeshFilter.sharedMesh.vertices = frameLocal;
                frameMeshFilter.sharedMesh.uv = frameTextureCoordinate;
                AddMullionCaps(frameMeshFilter, caps, hall[0].Up);
                frameMeshFilter.sharedMesh.RecalculateBounds();
                glassMeshFilter.sharedMesh.vertices = glassLocal;
                glassMeshFilter.sharedMesh.RecalculateBounds();
                PerfProbe.Step("hall-squaring", stepStart);
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[HALL-WINDOW] {hall.Count} windows squared, {moved} points moved.");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[HALL-WINDOW] Could not square the windows", exception);
            }
        }

        // The building's own window frames, seen from outside, are squared like the room's, on copies so the scene's meshes stay the game's.
        private const string HALL_SHELL_WINDOWS = "STR_CommunityHallWindowsA_LOD";

        internal static void SquareHallShell(SeamlessInteriorInstance instance, List<ShellAperture> apertures, List<int> roomWindows, List<InteriorWindowOpening> roomOpenings)
        {
            try
            {
                if (instance == null || instance.ExteriorShell == null) return;
                var big = new List<int>();
                var narrow = new List<int>();
                for (int apertureIndex = 0; apertureIndex < apertures.Count && apertureIndex < roomWindows.Count; apertureIndex++)
                {
                    int room = roomWindows[apertureIndex];
                    if (room < 0 || room >= roomOpenings.Count || !HallWindows.IsHallWindow(roomOpenings[room])) continue;
                    MeshFilter glassMeshFilter;
                    List<Vector4> lower, upper;
                    if (HallPanes(roomOpenings[room], out glassMeshFilter, out lower, out upper)) (lower.Count == 2 ? narrow : big).Add(apertureIndex);
                }
                if (big.Count == 0 && narrow.Count == 0) return;
                int moved = 0;
                foreach (var meshFilter in instance.ExteriorShell.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (!meshFilter.name.StartsWith(HALL_SHELL_WINDOWS) || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable) continue;
                    if (!meshFilter.sharedMesh.name.EndsWith("_SI"))
                    {
                        var copy = Object.Instantiate(meshFilter.sharedMesh);
                        copy.name = meshFilter.sharedMesh.name + "_SI";
                        meshFilter.sharedMesh = copy;
                    }
                    var world = WindowSashes.WorldVerts(meshFilter);
                    Vector3[] local = meshFilter.sharedMesh.vertices;
                    var toLocal = meshFilter.transform.worldToLocalMatrix;
                    foreach (int apertureIndex in big)
                    {
                        var aperture = apertures[apertureIndex];
                        moved += SquareWindowGrid(new WindowBasis { Center = aperture.Center, Right = aperture.Right, Up = aperture.Up, Outward = aperture.Outward * -1f }, aperture.Width, aperture.Height, new[] { world }, new[] { local }, new[] { toLocal });
                    }
                    // The narrow ones lose their upper mullion outside too; only the meshes with their own frame faces.
                    var caps = new List<MullionCap>();
                    Vector2[] textureCoordinates = meshFilter.sharedMesh.uv;
                    if (narrow.Count > 0 && textureCoordinates.Length == local.Length)
                    {
                        int[] triangles = meshFilter.sharedMesh.GetTriangles(0);
                        // The glass sheet: its upper panes meet on the middle, so the frost painted from it outside
                        // runs across where the mullion stood.
                        var glass = new HashSet<int>();
                        if (meshFilter.sharedMesh.subMeshCount > 1) foreach (int index in meshFilter.sharedMesh.GetTriangles(1)) glass.Add(index);
                        bool isLodZero = meshFilter.name.EndsWith("LOD0");
                        foreach (int apertureIndex in narrow)
                        {
                            var aperture = apertures[apertureIndex];
                            var pieces = isLodZero ? new List<MullionPiece>() : null;
                            moved += SquareNarrowWindow(new WindowBasis { Center = aperture.Center, Right = aperture.Right, Up = aperture.Up, Outward = aperture.Outward * -1f }, aperture.Width, aperture.Height, new[] { world }, new[] { local }, new[] { toLocal }, new[] { triangles }, new[] { textureCoordinates }, (set, index) => glass.Contains(index), 0f, caps, pieces);
                            if (pieces != null && pieces.Count > 0) AddMullionTop(meshFilter, pieces[0], apertureIndex, MullionTopKey(instance, apertureIndex));
                        }
                        meshFilter.sharedMesh.uv = textureCoordinates;
                    }
                    meshFilter.sharedMesh.vertices = local;
                    meshFilter.sharedMesh.RecalculateBounds();
                    if (meshFilter.name.EndsWith("LOD0")) AddMullionCaps(meshFilter, caps, Vector3.up);
                    // Squared before (the building seen again): its tops were made then.
                    if (meshFilter.name.EndsWith("LOD0"))
                        foreach (int apertureIndex in narrow)
                        {
                            var made = meshFilter.transform.Find(MULLION_TOP + apertureIndex);
                            if (made != null) s_HallMullionTops[MullionTopKey(instance, apertureIndex)] = made.gameObject;
                        }
                }
                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[HALL-WINDOW] {big.Count + narrow.Count} windows squared on the shell, {moved} points moved.");
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[HALL-WINDOW] Could not square the shell's windows", exception);
            }
        }

        internal static MeshFilter FindHallFrames(Transform near)
        {
            foreach (var meshFilter in near.root.GetComponentsInChildren<MeshFilter>(true)) if (meshFilter.name == HallWindows.HALL_FRAMES) return meshFilter;
            return null;
        }

        private static int SquareHallWindow(InteriorWindowOpening opening, Vector3[] frameWorld, Vector3[] glassWorld,
                                            Vector3[] frameLocal, Vector3[] glassLocal, Matrix4x4 toFrame, Matrix4x4 toGlass)
        {
            return SquareWindowGrid(new WindowBasis { Center = opening.GlassCenter, Right = opening.Right, Up = opening.Up, Outward = opening.Outward }, opening.GlassWidth, opening.GlassHeight, new[] { frameWorld, glassWorld }, new[] { frameLocal, glassLocal }, new[] { toFrame, toGlass });
        }

        // The three-column window at c: O points to the side its frame faces are on (into the room inside, out of
        // the building for the shell's), width and height its glass's. Points of each mesh set are moved in local.
        private static int SquareWindowGrid(WindowBasis basis, float width, float height, Vector3[][] worlds, Vector3[][] locals, Matrix4x4[] toLocals)
        {
            float halfWidth = width * 0.5f + 0.05f, halfHeight = height * 0.5f + 0.08f;
            var pts = new List<HallPoint>();
            for (int set = 0; set < worlds.Length; set++)
            {
                var world = worlds[set];
                for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
                {
                    Vector3 cornerOffset = world[innerIndex] - basis.Center;
                    float rightCoordinate = Vector3.Dot(cornerOffset, basis.Right), upCoordinate = Vector3.Dot(cornerOffset, basis.Up), outwardCoordinate = Vector3.Dot(cornerOffset, basis.Outward);
                    if (Mathf.Abs(rightCoordinate) < halfWidth && Mathf.Abs(upCoordinate) < halfHeight && outwardCoordinate > -0.09f && outwardCoordinate < 0.035f)
                        pts.Add(new HallPoint { Set = set, Index = innerIndex, Right = rightCoordinate, Up = upCoordinate, Outward = outwardCoordinate });
                }
            }
            float middleHeight = height * 0.5f + 0.04f;
            System.Func<HallPoint, bool> inLeft = hallPoint => hallPoint.Right > -HallWindows.HALL_MULLION_FAR && hallPoint.Right < -HallWindows.HALL_MULLION_NEAR && Mathf.Abs(hallPoint.Up) < middleHeight;
            System.Func<HallPoint, bool> inRight = hallPoint => hallPoint.Right > HallWindows.HALL_MULLION_NEAR && hallPoint.Right < HallWindows.HALL_MULLION_FAR && Mathf.Abs(hallPoint.Up) < middleHeight;
            System.Func<HallPoint, bool> inTransom = hallPoint => hallPoint.Up > HallWindows.HALL_TRANSOM_LOW && hallPoint.Up < HallWindows.HALL_TRANSOM_HIGH && Mathf.Abs(hallPoint.Right) < halfWidth;

            Vector2 left = FitCentreLine(pts, inLeft, true), right = FitCentreLine(pts, inRight, true), transom = FitCentreLine(pts, inTransom, false);
            if (float.IsNaN(left.x) || float.IsNaN(right.x) || float.IsNaN(transom.x)) return 0;
            // Mullions mirrored about their own middle; the transom level where it crosses that middle.
            float middle = (left.x + right.x) * 0.5f, half = (right.x - left.x) * 0.5f;
            float leftAt = middle - half, rightAt = middle + half, transomAt = transom.x + transom.y * middle;

            // One width for each face of a part, the same on both mullions.
            var mullionSides = new Dictionary<string, Vector2>();
            var transomSides = new Dictionary<string, Vector2>();
            foreach (var hallPoint in pts)
            {
                if (inLeft(hallPoint) || inRight(hallPoint))
                {
                    bool isLeft = inLeft(hallPoint);
                    Vector2 line = isLeft ? left : right;
                    float off = hallPoint.Right - (line.x + line.y * hallPoint.Up);
                    bool inner = isLeft ? off > 0f : off < 0f;
                    Add(mullionSides, Layer(hallPoint.Outward) + (inner ? "in" : "out"), Mathf.Abs(off));
                }
                if (inTransom(hallPoint))
                {
                    float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right);
                    Add(transomSides, Layer(hallPoint.Outward) + (off > 0f ? "+" : "-"), off);
                }
            }

            int moved = 0;
            foreach (var hallPoint in pts)
            {
                float rightCoordinate = hallPoint.Right, upCoordinate = hallPoint.Up;
                if (inLeft(hallPoint) || inRight(hallPoint))
                {
                    bool isLeft = inLeft(hallPoint);
                    Vector2 line = isLeft ? left : right;
                    float off = hallPoint.Right - (line.x + line.y * hallPoint.Up);
                    bool inner = isLeft ? off > 0f : off < 0f;
                    Vector2 side = mullionSides[Layer(hallPoint.Outward) + (inner ? "in" : "out")];
                    float faceWidth = side.x / side.y;
                    rightCoordinate = isLeft ? leftAt + (inner ? faceWidth : -faceWidth) : rightAt + (inner ? -faceWidth : faceWidth);
                }
                if (inTransom(hallPoint))
                {
                    float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right);
                    Vector2 side = transomSides[Layer(hallPoint.Outward) + (off > 0f ? "+" : "-")];
                    upCoordinate = transomAt + side.x / side.y;
                }
                if (rightCoordinate == hallPoint.Right && upCoordinate == hallPoint.Up) continue;
                Vector3 world = basis.Center + basis.Right * rightCoordinate + basis.Up * upCoordinate + basis.Outward * hallPoint.Outward;
                locals[hallPoint.Set][hallPoint.Index] = toLocals[hallPoint.Set].MultiplyPoint3x4(world);
                moved++;
            }
            return moved;
        }

        // The narrow windows: two columns under a transom; the upper pair open as French casements and the mullion ends at the transom.
        private const float NARROW_MULLION_REACH = 0.25f, NARROW_MULLION_ZONE = 0.11f, NARROW_TRANSOM_LOW = -0.33f, NARROW_TRANSOM_HIGH = -0.11f;

        // The glass's inner edges from the middle: under the mullion below, under the meeting stiles above.
        private const float NARROW_LOWER_GLASS_IN = 0.045f, NARROW_UPPER_GLASS_IN = 0.033f;

        // How far each pane reaches past the middle: after the inset the meeting stiles stand 1.6 mm apart.
        internal const float NARROW_MEETING_REACH = 0.0012f;

        // Two cover panes count as one row when their edges agree this closely; the narrow pair's glass stands this far apart at most.
        private const float NARROW_PAIR_ROW_TOLERANCE = 0.02f, NARROW_PAIR_MAXIMUM_GAP = 0.1f;

        // The narrow window's upper casements meet on the middle with no mullion, so their snow bank is one piece across the gap.
        internal static void JoinNarrowHallUpperPanes(List<float[]> panes)
        {
            if (panes == null || panes.Count < 2) return;
            float highestTop = float.MinValue;
            foreach (var pane in panes) highestTop = Mathf.Max(highestTop, pane[3]);
            int firstIndex = -1, secondIndex = -1, topRowCount = 0;
            for (int index = 0; index < panes.Count; index++)
            {
                if (highestTop - panes[index][3] > NARROW_PAIR_ROW_TOLERANCE) continue;
                topRowCount++;
                if (firstIndex < 0) firstIndex = index; else secondIndex = index;
            }
            // The wide windows have three panes on top, each under its own mullions.
            if (topRowCount != 2) return;
            float[] leftPane = panes[firstIndex], rightPane = panes[secondIndex];
            if (leftPane[0] > rightPane[0]) { leftPane = panes[secondIndex]; rightPane = panes[firstIndex]; }
            float gapBetween = rightPane[0] - leftPane[1];
            if (gapBetween < 0f || gapBetween > NARROW_PAIR_MAXIMUM_GAP || Mathf.Abs(leftPane[2] - rightPane[2]) > NARROW_PAIR_ROW_TOLERANCE) return;
            leftPane[1] = rightPane[1];
            leftPane[2] = Mathf.Min(leftPane[2], rightPane[2]);
            leftPane[3] = Mathf.Max(leftPane[3], rightPane[3]);
            leftPane[4] = Mathf.Max(leftPane[4], rightPane[4]);
            panes.Remove(rightPane);
        }

        internal const string MULLION_TOP = "SI_MullionTop_";

        // By the building's window: the upper mullion shown outside while its casements are shut.
        internal static readonly Dictionary<string, GameObject> s_HallMullionTops = new Dictionary<string, GameObject>();

        internal static string MullionTopKey(SeamlessInteriorInstance instance, int aperture)
        {
            return (instance != null && instance.ExteriorShell != null ? instance.ExteriorShell.GetInstanceID() : 0) + ":" + aperture;
        }

        private static void AddMullionTop(MeshFilter shellMeshFilter, MullionPiece piece, int aperture, string key)
        {
            Transform transform = shellMeshFilter.transform;
            var old = transform.Find(MULLION_TOP + aperture);
            if (old != null) { s_HallMullionTops[key] = old.gameObject; return; }
            var shellRenderer = shellMeshFilter.GetComponent<MeshRenderer>();
            if (shellRenderer == null) return;
            var vertices = new Vector3[piece.World.Count];
            var triangles = new int[vertices.Length];
            for (int index = 0; index < vertices.Length; index++) { vertices[index] = transform.InverseTransformPoint(piece.World[index]); triangles[index] = index; }
            var mesh = new Mesh { name = "SI_MullionTop" };
            mesh.vertices = vertices;
            mesh.uv = piece.Uv.ToArray();
            Vector2[] secondTextureCoordinates = shellMeshFilter.sharedMesh.uv2;
            if (secondTextureCoordinates.Length > 0) { var lit = new Vector2[vertices.Length]; for (int index = 0; index < lit.Length; index++) lit[index] = secondTextureCoordinates[piece.Vertex < secondTextureCoordinates.Length ? piece.Vertex : 0]; mesh.uv2 = lit; }
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var gameObject = new GameObject(MULLION_TOP + aperture);
            gameObject.layer = shellMeshFilter.gameObject.layer;
            gameObject.transform.SetParent(transform, false);
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = shellRenderer.sharedMaterial;
            renderer.lightProbeUsage = shellRenderer.lightProbeUsage;
            renderer.lightmapIndex = shellRenderer.lightmapIndex;
            renderer.lightmapScaleOffset = shellRenderer.lightmapScaleOffset;
            s_HallMullionTops[key] = gameObject;
        }

        // Every frame from the open windows' tick: the top stands while the window's casements are shut.
        internal static void ShowMullionTop(SeamlessInteriorInstance instance, int aperture, bool shut)
        {
            GameObject top;
            if (s_HallMullionTops.TryGetValue(MullionTopKey(instance, aperture), out top) && top != null && top.activeSelf != shut) top.SetActive(shut);
        }

        // Squares the mullion on the window's middle and levels the transom; the mullion's upper part is taken down
        // to the transom's top, its texture kept to scale, and the cut end is given to caps.
        private static int SquareNarrowWindow(WindowBasis basis, float width, float height, Vector3[][] worlds, Vector3[][] locals, Matrix4x4[] toLocals, int[][] triangles, Vector2[][] uvs, System.Func<int, int, bool> isGlass, float upperGlassIn, List<MullionCap> caps, List<MullionPiece> pieces)
        {
            CollectNarrowWindowPoints(width, height, worlds, basis, out List<HallPoint> pts, out Dictionary<int, int>[] pointByVertex);
            CollectMullionTriangles(worlds, triangles, pointByVertex, pts, isGlass, out HashSet<int> tall, out List<int> tallTris);
            Vector2 mid = FitMullionCentreLine(tall, pts);
            System.Func<HallPoint, bool> inMid = hallPoint => Mathf.Abs(hallPoint.Right - (mid.x + mid.y * hallPoint.Up)) < NARROW_MULLION_ZONE;
            System.Func<HallPoint, bool> inTransom = hallPoint => hallPoint.Up > NARROW_TRANSOM_LOW && hallPoint.Up < NARROW_TRANSOM_HIGH;
            System.Func<HallPoint, bool> frameMid = hallPoint => !isGlass(hallPoint.Set, hallPoint.Index) && inMid(hallPoint);
            Vector2 transom = FitCentreLine(pts, inTransom, false);
            if (float.IsNaN(transom.x)) return 0;
            float transomAt = transom.x;

            var mullionSides = new Dictionary<string, Vector2>();
            var transomSides = new Dictionary<string, Vector2>();
            foreach (var hallPoint in pts)
            {
                if (frameMid(hallPoint)) Add(mullionSides, Layer(hallPoint.Outward), Mathf.Abs(hallPoint.Right - (mid.x + mid.y * hallPoint.Up)));
                if (inTransom(hallPoint)) { float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right); Add(transomSides, Layer(hallPoint.Outward) + (off > 0f ? "+" : "-"), off); }
            }
            // The transom's top face: its highest layer.
            float top = 0f;
            foreach (var pair in transomSides) if (pair.Key.EndsWith("+")) top = Mathf.Max(top, pair.Value.x / pair.Value.y);
            float transomTop = transomAt + top;

            SquarePoints(pts, inMid, mid, isGlass, transomAt, upperGlassIn, mullionSides, inTransom, transom, transomSides, tall, transomTop, out float[] newRightCoordinates, out float[] newUpCoordinates);

            Dictionary<int, int> partner = FindMullionPartners(tallTris, pts, mid, transomAt);
            System.Func<int, Vector2> textureCoordinateAtTransom = index =>
            {
                var hallPoint = pts[index];
                var textureCoordinates = uvs[hallPoint.Set];
                int innerIndex;
                if (textureCoordinates == null || !partner.TryGetValue(index, out innerIndex)) return textureCoordinates != null ? textureCoordinates[hallPoint.Index] : Vector2.zero;
                var otherHallPoint = pts[innerIndex];
                float share = (transomTop - otherHallPoint.Up) / (hallPoint.Up - otherHallPoint.Up);
                return Vector2.Lerp(textureCoordinates[otherHallPoint.Index], textureCoordinates[hallPoint.Index], share);
            };

            KeepPieceAboveTransom(pieces, tallTris, uvs, pts, transomAt, basis, newRightCoordinates, transomTop, partner, textureCoordinateAtTransom);

            CapShortenedMullion(tall, pts, transomAt, textureCoordinateAtTransom, uvs, tallTris, newRightCoordinates, basis, transomTop, caps);

            int moved = 0;
            for (int index = 0; index < pts.Count; index++)
            {
                var hallPoint = pts[index];
                if (newRightCoordinates[index] == hallPoint.Right && newUpCoordinates[index] == hallPoint.Up) continue;
                locals[hallPoint.Set][hallPoint.Index] = toLocals[hallPoint.Set].MultiplyPoint3x4(basis.Center + basis.Right * newRightCoordinates[index] + basis.Up * newUpCoordinates[index] + basis.Outward * hallPoint.Outward);
                moved++;
            }
            return moved;
        }

        // The corners of every mesh that lie in this window's space, with their window coordinates.
        private static void CollectNarrowWindowPoints(float width, float height, Vector3[][] worlds, WindowBasis basis, out List<HallPoint> pts, out Dictionary<int, int>[] pointByVertex)
        {
            float halfWidth = width * 0.5f + 0.05f, halfHeight = height * 0.5f + 0.1f;
            pts = new List<HallPoint>();
            pointByVertex = new Dictionary<int, int>[worlds.Length];
            for (int set = 0; set < worlds.Length; set++)
            {
                pointByVertex[set] = new Dictionary<int, int>();
                var world = worlds[set];
                for (int innerIndex = 0; innerIndex < world.Length; innerIndex++)
                {
                    Vector3 cornerOffset = world[innerIndex] - basis.Center;
                    float rightCoordinate = Vector3.Dot(cornerOffset, basis.Right), upCoordinate = Vector3.Dot(cornerOffset, basis.Up), outwardCoordinate = Vector3.Dot(cornerOffset, basis.Outward);
                    if (Mathf.Abs(rightCoordinate) < halfWidth && Mathf.Abs(upCoordinate) < halfHeight && outwardCoordinate > -0.12f && outwardCoordinate < 0.06f)
                    {
                        pointByVertex[set][innerIndex] = pts.Count;
                        pts.Add(new HallPoint { Set = set, Index = innerIndex, Right = rightCoordinate, Up = upCoordinate, Outward = outwardCoordinate });
                    }
                }
            }
        }

        // The long triangles near the middle, which make up the mullion.
        private static void CollectMullionTriangles(Vector3[][] worlds, int[][] triangles, Dictionary<int, int>[] pointByVertex, List<HallPoint> pts, System.Func<int, int, bool> isGlass, out HashSet<int> tall, out List<int> tallTris)
        {
            // The mullion: its long triangles near the middle. Some lean 8 cm and widen as they rise (window 2), so
            // its centre line is taken from its own ends, not from the window's middle.
            tall = new HashSet<int>();
            tallTris = new List<int>();
            for (int set = 0; set < worlds.Length; set++)
            {
                if (triangles[set] == null) continue;
                var triangleIndices = triangles[set];
                for (int deepIndex = 0; deepIndex + 2 < triangleIndices.Length; deepIndex += 3)
                {
                    int firstPointIndex, secondPointIndex, thirdPointIndex;
                    if (!pointByVertex[set].TryGetValue(triangleIndices[deepIndex], out firstPointIndex) || !pointByVertex[set].TryGetValue(triangleIndices[deepIndex + 1], out secondPointIndex) || !pointByVertex[set].TryGetValue(triangleIndices[deepIndex + 2], out thirdPointIndex)) continue;
                    var firstHallPoint = pts[firstPointIndex]; var secondHallPoint = pts[secondPointIndex]; var thirdHallPoint = pts[thirdPointIndex];
                    if (Mathf.Abs(firstHallPoint.Right) > NARROW_MULLION_REACH || Mathf.Abs(secondHallPoint.Right) > NARROW_MULLION_REACH || Mathf.Abs(thirdHallPoint.Right) > NARROW_MULLION_REACH) continue;
                    if (Mathf.Max(firstHallPoint.Up, Mathf.Max(secondHallPoint.Up, thirdHallPoint.Up)) - Mathf.Min(firstHallPoint.Up, Mathf.Min(secondHallPoint.Up, thirdHallPoint.Up)) < 1f) continue;
                    if (isGlass(set, triangleIndices[deepIndex]) || isGlass(set, triangleIndices[deepIndex + 1]) || isGlass(set, triangleIndices[deepIndex + 2])) continue;
                    tall.Add(firstPointIndex); tall.Add(secondPointIndex); tall.Add(thirdPointIndex);
                    tallTris.Add(firstPointIndex); tallTris.Add(secondPointIndex); tallTris.Add(thirdPointIndex);
                }
            }
        }

        // The mullion's centre line, taken from its lower and upper ends.
        private static Vector2 FitMullionCentreLine(HashSet<int> tall, List<HallPoint> pts)
        {
            // Already shortened (the room is squared again when seen from outside): it stands straight on the middle.
            Vector2 mid = Vector2.zero;
            if (tall.Count > 0)
            {
                float lowerMinimum = float.MaxValue, lowerMaximum = float.MinValue, upperMinimum = float.MaxValue, upperMaximum = float.MinValue, lowerUpSum = 0f, upperUpSum = 0f, lowerCount = 0f, upperCount = 0f;
                foreach (int index in tall)
                {
                    var hallPoint = pts[index];
                    if (hallPoint.Up < 0f) { lowerMinimum = Mathf.Min(lowerMinimum, hallPoint.Right); lowerMaximum = Mathf.Max(lowerMaximum, hallPoint.Right); lowerUpSum += hallPoint.Up; lowerCount++; }
                    else { upperMinimum = Mathf.Min(upperMinimum, hallPoint.Right); upperMaximum = Mathf.Max(upperMaximum, hallPoint.Right); upperUpSum += hallPoint.Up; upperCount++; }
                }
                if (lowerCount > 0f && upperCount > 0f)
                {
                    float lowerCenter = (lowerMinimum + lowerMaximum) * 0.5f, upperCenter = (upperMinimum + upperMaximum) * 0.5f;
                    lowerUpSum /= lowerCount; upperUpSum /= upperCount;
                    mid.y = (upperCenter - lowerCenter) / (upperUpSum - lowerUpSum);
                    mid.x = lowerCenter - mid.y * lowerUpSum;
                }
            }
            return mid;
        }

        // Moves mullion and transom points onto their squared positions.
        private static void SquarePoints(List<HallPoint> pts, System.Func<HallPoint, bool> inMid, Vector2 mid, System.Func<int, int, bool> isGlass, float transomAt, float upperGlassIn, Dictionary<string, Vector2> mullionSides, System.Func<HallPoint, bool> inTransom, Vector2 transom, Dictionary<string, Vector2> transomSides, HashSet<int> tall, float transomTop, out float[] newRightCoordinates, out float[] newUpCoordinates)
        {
            newRightCoordinates = new float[pts.Count];
            newUpCoordinates = new float[pts.Count];
            for (int index = 0; index < pts.Count; index++)
            {
                var hallPoint = pts[index];
                float rightCoordinate = hallPoint.Right, upCoordinate = hallPoint.Up;
                if (inMid(hallPoint))
                {
                    float side = hallPoint.Right - (mid.x + mid.y * hallPoint.Up) < 0f ? -1f : 1f;
                    if (isGlass(hallPoint.Set, hallPoint.Index)) rightCoordinate = side * (hallPoint.Up > transomAt ? upperGlassIn : NARROW_LOWER_GLASS_IN);
                    else { Vector2 sideSum = mullionSides[Layer(hallPoint.Outward)]; rightCoordinate = side * sideSum.x / sideSum.y; }
                }
                if (inTransom(hallPoint))
                {
                    float off = hallPoint.Up - (transom.x + transom.y * hallPoint.Right);
                    Vector2 side = transomSides[Layer(hallPoint.Outward) + (off > 0f ? "+" : "-")];
                    upCoordinate = transomAt + side.x / side.y;
                }
                if (tall.Contains(index) && hallPoint.Up > transomAt) upCoordinate = transomTop;
                newRightCoordinates[index] = rightCoordinate; newUpCoordinates[index] = upCoordinate;
            }
        }

        // Each mullion point's partner at the other end of its long edge.
        private static Dictionary<int, int> FindMullionPartners(List<int> tallTris, List<HallPoint> pts, Vector2 mid, float transomAt)
        {
            // Each mullion point's partner along its long edge: same depth, same offset from the (leaning) centre line.
            var partner = new Dictionary<int, int>();
            for (int deepIndex = 0; deepIndex + 2 < tallTris.Count; deepIndex += 3)
                for (int cornerInTriangle = 0; cornerInTriangle < 3; cornerInTriangle++)
                {
                    int index = tallTris[deepIndex + cornerInTriangle];
                    if (partner.ContainsKey(index)) continue;
                    var hallPoint = pts[index];
                    float offP = hallPoint.Right - (mid.x + mid.y * hallPoint.Up);
                    for (int otherCornerInTriangle = 0; otherCornerInTriangle < 3; otherCornerInTriangle++)
                    {
                        var otherHallPoint = pts[tallTris[deepIndex + otherCornerInTriangle]];
                        if ((otherHallPoint.Up > transomAt) == (hallPoint.Up > transomAt) || Mathf.Abs(otherHallPoint.Outward - hallPoint.Outward) > 0.005f || Mathf.Abs(otherHallPoint.Right - (mid.x + mid.y * otherHallPoint.Up) - offP) > 0.02f) continue;
                        partner[index] = tallTris[deepIndex + otherCornerInTriangle];
                        break;
                    }
                }
            return partner;
        }

        // Keeps the mullion above the transom as a piece of its own.
        private static void KeepPieceAboveTransom(List<MullionPiece> pieces, List<int> tallTris, Vector2[][] uvs, List<HallPoint> pts, float transomAt, WindowBasis basis, float[] newRightCoordinates, float transomTop, Dictionary<int, int> partner, System.Func<int, Vector2> textureCoordinateAtTransom)
        {
            // The part above the transom, kept as a piece of its own and shown while the casements are shut, since from outside the frame needs its mullion.
            if (pieces != null && tallTris.Count > 0 && uvs[pts[tallTris[0]].Set] != null)
            {
                var piece = new MullionPiece { Vertex = pts[tallTris[0]].Index };
                for (int deepIndex = 0; deepIndex < tallTris.Count; deepIndex++)
                {
                    int index = tallTris[deepIndex];
                    var hallPoint = pts[index];
                    bool up = hallPoint.Up > transomAt;
                    int innerIndex;
                    piece.World.Add(basis.Center + basis.Right * newRightCoordinates[index] + basis.Up * (up ? hallPoint.Up : transomTop) + basis.Outward * hallPoint.Outward);
                    piece.Uv.Add(up ? uvs[hallPoint.Set][hallPoint.Index] : (partner.TryGetValue(index, out innerIndex) ? textureCoordinateAtTransom(innerIndex) : uvs[hallPoint.Set][hallPoint.Index]));
                }
                pieces.Add(piece);
            }
        }

        // Gives the shortened faces their texture and closes the cut end.
        private static void CapShortenedMullion(HashSet<int> tall, List<HallPoint> pts, float transomAt, System.Func<int, Vector2> textureCoordinateAtTransom, Vector2[][] uvs, List<int> tallTris, float[] newRightCoordinates, WindowBasis basis, float transomTop, List<MullionCap> caps)
        {
            // The shortened faces keep their texture's scale: each top point's mapping is taken back along its edge.
            var cap = new MullionCap();
            var capKeys = new HashSet<string>();
            var newTextureCoordinate = new Dictionary<int, Vector2>();
            foreach (int index in tall) if (pts[index].Up > transomAt) newTextureCoordinate[index] = textureCoordinateAtTransom(index);
            foreach (var pair in newTextureCoordinate) { var hallPoint = pts[pair.Key]; if (uvs[hallPoint.Set] != null) uvs[hallPoint.Set][hallPoint.Index] = pair.Value; }
            for (int deepIndex = 0; deepIndex < tallTris.Count; deepIndex++)
            {
                int index = tallTris[deepIndex];
                var hallPoint = pts[index];
                if (hallPoint.Up <= transomAt) continue;
                string key = Mathf.RoundToInt(newRightCoordinates[index] * 1000f) + "|" + Mathf.RoundToInt(hallPoint.Outward * 1000f);
                if (capKeys.Add(key)) { cap.World.Add(basis.Center + basis.Right * newRightCoordinates[index] + basis.Up * transomTop + basis.Outward * hallPoint.Outward); if (cap.Vertex < 0) cap.Vertex = hallPoint.Index; }
            }
            if (cap.World.Count >= 3) caps.Add(cap);
        }

        // A lid on each shortened mullion, lit and textured as the frame round it.
        private static void AddMullionCaps(MeshFilter frameMeshFilter, List<MullionCap> caps, Vector3 up)
        {
            if (caps.Count == 0) return;
            var frameRenderer = frameMeshFilter.GetComponent<MeshRenderer>();
            if (frameRenderer == null) return;
            Vector2[] textureCoordinates = frameMeshFilter.sharedMesh.uv;
            Vector2[] secondTextureCoordinates = frameMeshFilter.sharedMesh.uv2;
            Transform transform = frameMeshFilter.transform;
            for (int capIndex = 0; capIndex < caps.Count; capIndex++)
            {
                var cap = caps[capIndex];
                string name = "SI_MullionCap_" + capIndex;
                if (transform.Find(name) != null) continue;
                Vector3 centre = Vector3.zero;
                foreach (var worldPoint in cap.World) centre += worldPoint;
                centre /= cap.World.Count;
                // Round the middle, seen from above.
                Vector3 radialDirection = Vector3.ProjectOnPlane(cap.World[0] - centre, up).normalized, tangentDirection = Vector3.Cross(up, radialDirection);
                cap.World.Sort((firstPoint, secondPoint) => Mathf.Atan2(Vector3.Dot(firstPoint - centre, tangentDirection), Vector3.Dot(firstPoint - centre, radialDirection))
                                         .CompareTo(Mathf.Atan2(Vector3.Dot(secondPoint - centre, tangentDirection), Vector3.Dot(secondPoint - centre, radialDirection))));
                var vertices = new Vector3[cap.World.Count + 1];
                vertices[0] = transform.InverseTransformPoint(centre);
                for (int innerIndex = 0; innerIndex < cap.World.Count; innerIndex++) vertices[innerIndex + 1] = transform.InverseTransformPoint(cap.World[innerIndex]);
                var triangle = new List<int>();
                for (int innerIndex = 0; innerIndex < cap.World.Count; innerIndex++)
                {
                    int firstIndex = innerIndex + 1, secondIndex = (innerIndex + 1) % cap.World.Count + 1;
                    Vector3 normal = Vector3.Cross(cap.World[secondIndex - 1] - centre, cap.World[firstIndex - 1] - centre);
                    if (Vector3.Dot(normal, up) >= 0f) { triangle.Add(0); triangle.Add(secondIndex); triangle.Add(firstIndex); }
                    else { triangle.Add(0); triangle.Add(firstIndex); triangle.Add(secondIndex); }
                }
                var mesh = new Mesh { name = "SI_MullionCap" };
                mesh.vertices = vertices;
                var capTextureCoordinate = new Vector2[vertices.Length];
                var capTextureCoordinate2 = new Vector2[vertices.Length];
                for (int innerIndex = 0; innerIndex < vertices.Length; innerIndex++)
                {
                    if (cap.Vertex >= 0 && cap.Vertex < textureCoordinates.Length) capTextureCoordinate[innerIndex] = textureCoordinates[cap.Vertex];
                    if (cap.Vertex >= 0 && cap.Vertex < secondTextureCoordinates.Length) capTextureCoordinate2[innerIndex] = secondTextureCoordinates[cap.Vertex];
                }
                mesh.uv = capTextureCoordinate;
                if (secondTextureCoordinates.Length > 0) mesh.uv2 = capTextureCoordinate2;
                mesh.triangles = triangle.ToArray();
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                var gameObject = new GameObject(name);
                gameObject.layer = frameMeshFilter.gameObject.layer;
                gameObject.transform.SetParent(transform, false);
                gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = frameRenderer.sharedMaterial;
                renderer.lightProbeUsage = frameRenderer.lightProbeUsage;
                renderer.lightmapIndex = frameRenderer.lightmapIndex;
                renderer.lightmapScaleOffset = frameRenderer.lightmapScaleOffset;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        // Depth layers a centimetre apart; the glass and the frame's faces on its plane are one.
        private static string Layer(float outwardCoordinate) { return ((int)Mathf.Round(outwardCoordinate * 100f) + 0).ToString() + "|"; }

        private static void Add(Dictionary<string, Vector2> sums, string key, float value)
        {
            Vector2 runningTotal;
            sums.TryGetValue(key, out runningTotal);
            sums[key] = new Vector2(runningTotal.x + value, runningTotal.y + 1f);
        }

        // The part's centre line, across = a + b * along, through the middle of its extent at each level along it.
        private static Vector2 FitCentreLine(List<HallPoint> pts, System.Func<HallPoint, bool> inPart, bool vertical)
        {
            var levels = new Dictionary<int, Vector2>();
            foreach (var hallPoint in pts)
            {
                if (!inPart(hallPoint)) continue;
                float along = vertical ? hallPoint.Up : hallPoint.Right, across = vertical ? hallPoint.Right : hallPoint.Up;
                int key = Mathf.RoundToInt(along * 200f);
                Vector2 span;
                if (!levels.TryGetValue(key, out span)) span = new Vector2(float.MaxValue, float.MinValue);
                levels[key] = new Vector2(Mathf.Min(span.x, across), Mathf.Max(span.y, across));
            }
            double coordinateSum = 0, valueSum = 0, sxx = 0, sxy = 0;
            int sampleCount = 0;
            foreach (var pair in levels)
            {
                if (pair.Value.y - pair.Value.x < 0.05f) continue;   // one side only
                double coordinate = pair.Key / 200.0, centreValue = (pair.Value.x + pair.Value.y) * 0.5;
                coordinateSum += coordinate; valueSum += centreValue; sxx += coordinate * coordinate; sxy += coordinate * centreValue; sampleCount++;
            }
            if (sampleCount < 2) return new Vector2(float.NaN, 0f);
            double slope = (sampleCount * sxy - coordinateSum * valueSum) / (sampleCount * sxx - coordinateSum * coordinateSum);
            return new Vector2((float)((valueSum - slope * coordinateSum) / sampleCount), (float)slope);
        }

        // ─── THE PANES ───

        // The window's panes on the (squared) glass, as (left, right, bottom, top) from its centre; lower row
        // and upper row, each left to right. Pane triangles share a plane and pair into rectangles.
        internal static bool HallPanes(InteriorWindowOpening opening, out MeshFilter glassMeshFilter, out List<Vector4> lower, out List<Vector4> upper)
        {
            lower = new List<Vector4>(); upper = new List<Vector4>();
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
                    // Two halves of one pane share most of their box.
                    // 10 cm: window 6's glass is skewed and its halves differ by 6.
                    if (Mathf.Abs(existingRectangle.x - box.x) < 0.1f && Mathf.Abs(existingRectangle.y - box.y) < 0.1f && Mathf.Abs(existingRectangle.z - box.z) < 0.1f && Mathf.Abs(existingRectangle.w - box.w) < 0.1f)
                    { rectangles[innerIndex] = new Vector4(Mathf.Min(existingRectangle.x, box.x), Mathf.Max(existingRectangle.y, box.y), Mathf.Min(existingRectangle.z, box.z), Mathf.Max(existingRectangle.w, box.w)); merged = true; break; }
                }
                if (!merged) rectangles.Add(box);
            }
            // Six panes on the wide windows, four on the narrow ones (two columns).
            if (rectangles.Count != 6 && rectangles.Count != 4) return false;
            int row = rectangles.Count / 2;
            rectangles.Sort((firstRectangle, secondRectangle) => firstRectangle.z.CompareTo(secondRectangle.z));
            for (int index = 0; index < rectangles.Count; index++) (index < row ? lower : upper).Add(rectangles[index]);
            lower.Sort((firstRectangle, secondRectangle) => firstRectangle.x.CompareTo(secondRectangle.x));
            upper.Sort((firstRectangle, secondRectangle) => firstRectangle.x.CompareTo(secondRectangle.x));
            float lowTop = float.MinValue, highBottom = float.MaxValue;
            foreach (var rectangle in lower) lowTop = Mathf.Max(lowTop, rectangle.w);
            foreach (var rectangle in upper) highBottom = Mathf.Min(highBottom, rectangle.z);
            return lowTop < highBottom;
        }

        // The glass triangles (starts in the list) inside any of these rects.
        internal static HashSet<int> GlassTrianglesIn(MeshFilter glassMeshFilter, InteriorWindowOpening opening, List<Vector4> rectangles)
        {
            var found = new HashSet<int>();
            var world = WindowSashes.WorldVerts(glassMeshFilter);
            var triangles = HallWindows.SharedGlassBaseTriangles(SlideUpSashes.OriginalGlassMesh(glassMeshFilter.sharedMesh));
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 mid = (world[triangles[triangleStart]] + world[triangles[triangleStart + 1]] + world[triangles[triangleStart + 2]]) / 3f - glassCenter;
                float rightCoordinate = Vector3.Dot(mid, rightDirection), upCoordinate = Vector3.Dot(mid, upDirection);
                if (Mathf.Abs(Vector3.Dot(mid, outwardDirection)) > 0.03f) continue;
                foreach (var rectangle in rectangles) if (rightCoordinate > rectangle.x && rightCoordinate < rectangle.y && upCoordinate > rectangle.z && upCoordinate < rectangle.w) { found.Add(triangleStart); break; }
            }
            return found;
        }
    }
}
