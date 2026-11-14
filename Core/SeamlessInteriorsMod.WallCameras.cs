using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── ONE CAMERA PER WALL, NOT ONE PER WINDOW ───
        //
        // Every group of room windows standing on ONE plane with ONE room-to-building offset is drawn
        // by one camera: the player's own lens, moved by the group's offset and narrowed to the screen
        // rectangle round the group's visible windows at one texel per screen pixel. Each window is a
        // grid whose texture coordinates are its own points' screen positions, so the picture lines up
        // with the hole exactly without a frustum per window. Proven in the console as SIWall7
        // (_dev/wall-camera-screen-aligned-v7-console.cs) on the hangar's outer front door pair in a
        // blizzard; owner, 2026-09-22: "It looked great under all conditions."
        //
        // WHAT HAD TO BE TRUE FOR IT TO WORK, each learned the hard way (evidence 0922-24 to 0922-55):
        // - No tilted near plane. The oblique matrix pulled the far cutoff in to a few meters and broke
        //   the fog's depth. So the camera draws from the lens outward, and the building's own shell
        //   between the lens and the glass has to be kept out of it: its pieces reaching up to
        //   WALL_SHELL_HIDE_DEPTH inside the glass are drawn as shadows only while this camera renders.
        //   (The console hid them by layer, which also took their shadows off the ground outside.)
        // - Far distance is the player's, every frame. The borrowed lens carries the player's far (445.5 m
        //   in a blizzard) and the fog turns depth into meters with the camera's near and far; saying
        //   15000 made the fog 34 times too thin, a flat white window.
        // - Drawn after the light absorbers (WINDOW_VIEW_OUT_RENDER_QUEUE), like the other views out.
        // - The texture coordinates must be the frame's own: the camera is placed in the postfix on
        //   vp_FPSCamera.LateUpdate, after the zoom, not in the mod's tick.
        //
        // A WINDOW ALONE IN ITS GROUP is drawn by the per-window camera instead (BuildWallGroups), at the
        // same moment and from the same slots, so a building like the Camp Office, whose room windows
        // are spaced unlike its building's, looks exactly as it did.
        //
        // ONLY FOR PARKED ROOMS. The lens draws everything from the eye outward, which in a parked room
        // is the empty air under the room and then the building. In a room left standing in its
        // building, the eye plus the offset is inside the room, and the room's own walls would be drawn
        // over the glass. Those rooms keep the per-window cameras.
        //
        // A stopped or undrawn wall leaves its windows on the painted pane, never on the per-window
        // cameras (owner's rule). WindowWallCameras off brings the per-window cameras back for the
        // frame-time comparison he asked for; it takes effect at once.

        private const int WALL_GRID = 96;                      // what passed in the console
        // GROUPED BY PLANE AND BY WHERE THE CAMERA MUST STAND (see WallSamePlane below; the plane
        // test was dropped on 2026-09-23 and restored on 2026-09-26). The texture
        // coordinates are screen positions, so members on different planes cost nothing; only the eye
        // has to be shared. Sideways and up, an eye in the wrong place shifts the picture against the
        // hole one for one, so that allowance is tight. Along the view it only changes the scale of
        // what is close outside, by a few percent at 25 cm, so that one is loose. The first two tries
        // grouped by plane: 2 cm split every mirrored pair of the hangar's front doors, 5 cm put door 5
        // with 1 and 6 and left its mirror 2 alone, and the view start inside the offset pushed 3 and
        // 4 11.7 cm apart along the view (2026-09-23).
        private const float WALL_SAME_FACING = 0.999f;
        private const float WALL_SAME_OFFSET_ACROSS = 0.10f;   // sideways and up, every member against every other
        private const float WALL_SAME_OFFSET_ALONG = 0.25f;    // along the facing
        // ONE CAMERA PER PLANE, the owner's rule from the start (agreed 2026-09-22), restored on
        // 2026-09-26 after the agent had dropped it on 2026-09-23 without his agreement ("the plan was
        // always one wall camera per plane, where more than one window matches that plane, and then
        // use masking ... it was wrong"). Every member within this of every other along the facing.
        // The hangar's front doors are four planes in mirror pairs 0.5 to 3.1 cm apart, the nearest
        // doors on different planes 3.9 cm apart (0922-20). Views in and out alike; a live lever.
        internal static float WallSamePlane = 0.035f;

        // WINDOWS ARE OFFERED TO THE GROUPS IN ORDER OF PLACE, NOT OF INDEX (2026-09-26). The groups
        // fill first come, first served, and a member must agree with every other; taken by index,
        // the hangar's pane 12 (1.3 cm from 23) and 25 (0.7 cm from 24) were shut out of groups that
        // had already taken members they do not match. Sorted by facing, then plane, then where the
        // camera stands across and up the wall, neighbors meet first. The rules are unchanged: only
        // the order. A lever for rollback: false = by index, as before.
        internal static bool WallGroupingSorted = true;

        // The order in which windows are offered to the groups. `valid` false = not grouped at all.
        private static List<int> WallGroupingOrder(int count, System.Func<int, bool> valid, System.Func<int, Vector3> facing,
                                                   System.Func<int, float> plane, System.Func<int, Vector3> eye)
        {
            var order = new List<int>(count);
            for (int index = 0; index < count; index++) if (valid(index)) order.Add(index);
            if (!WallGroupingSorted) return order;
            var keys = new Dictionary<int, Vector4>(order.Count);
            foreach (int index in order)
            {
                Vector3 facingDirection = facing(index);
                Vector3 across = Vector3.Cross(Vector3.up, facingDirection).normalized;
                Vector3 eyePoint = eye(index);
                keys[index] = new Vector4(Mathf.Round(Mathf.Atan2(facingDirection.x, facingDirection.z) * Mathf.Rad2Deg), Mathf.Round(plane(index) / Mathf.Max(WallSamePlane, 0.001f)),
                                      Vector3.Dot(eyePoint, across), eyePoint.y);
            }
            order.Sort((firstIndex, secondIndex) =>
            {
                Vector4 firstKey = keys[firstIndex], secondKey = keys[secondIndex];
                int comparison = firstKey.x.CompareTo(secondKey.x); if (comparison != 0) return comparison;
                comparison = firstKey.y.CompareTo(secondKey.y); if (comparison != 0) return comparison;
                comparison = firstKey.z.CompareTo(secondKey.z); if (comparison != 0) return comparison;
                comparison = firstKey.w.CompareTo(secondKey.w); if (comparison != 0) return comparison;
                return firstIndex.CompareTo(secondIndex);
            });
            return order;
        }
        private const float WALL_SHELL_HIDE_DEPTH = 3f;        // what passed: pieces reaching up to 3 m inside the glass
        private const float WALL_SHELL_HIDE_REACH = 40f;       // and within this of the group's glass
        private const int WALL_TARGET_STEP = 128;
        private const int WALL_TARGET_SLACK = 256;             // a target is kept until it is this much too big
        private const int WALL_SCREEN_MARGIN = 2;

        private static MelonPreferences_Entry<bool> s_PrefWindowWallCameras;

        private class WallGroup
        {
            public readonly List<int> Members = new List<int>();
            public Vector3 Offset;
            public Vector3 Outward;
            public float Priority;
            public bool Visible, WasDrawn;
            public bool Alone;                     // one window: drawn by the per-window camera, see BuildWallGroups
            public float MinimumX, MaximumX, MinimumY, MaximumY;           // screen rectangle this frame, pixels
            public List<Renderer> Hidden;          // built on first draw, when the shell is certainly on
            public List<UnityEngine.Rendering.ShadowCastingMode> HiddenModes;
            public List<bool> HiddenOff;           // hidden by switching off (casts nothing anyway)
            public bool Hand;                      // made from the building's row (ViewOutGroups); its members are fixed
            public float SidewaysCentimeters;               // the row's ViewOutGroupSidewaysCm for a hand group: + right looking out
            public int HandIndex = -1;             // which of the row's ViewOutGroups this is; -1 for a group made by the rules
        }

        // Groups made by hand from the building's row (BuildingWindowOverride.ViewOutGroups) come first;
        // the rules group what is left. Live lever, in force at the next entry into a room. False = the
        // rules alone, as before. The views in have OutsideInHandGroups.
        internal static bool WindowHandGroups = true;

        private static bool s_WallCamerasActive, s_WallCamerasFaulted;
        private static readonly List<WallGroup> s_WallGroups = new List<WallGroup>();
        private static int[] s_WallSlotGroup;
        private static readonly List<int> s_WallOrder = new List<int>();

        // Per opening, wall mode only: the grid's world points and its texture coordinates.
        private static readonly List<float[]> s_WallVX = new List<float[]>(), s_WallVY = new List<float[]>(), s_WallVZ = new List<float[]>();
        private static readonly List<Il2CppStructArray<Vector2>> s_WallTextureCoordinate = new List<Il2CppStructArray<Vector2>>();
        private static readonly List<float[]> s_WallUVF = new List<float[]>();

        // THE TEXTURE COORDINATES ARE WRITTEN IN ONE BLOCK, NOT ONE BY ONE. Every element written
        // through the interop array's indexer crosses into the game's memory on its own: 0.23 ms for
        // one window's 9409 points, two thirds of the whole cost, and the wall tick took 10.1 ms a
        // frame at the hangar with 9 cameras drawing (2026-09-23, evidence 0923-09). So the points are
        // worked out in a plain float array and copied in with one Marshal.Copy, 0.0013 ms. Uploading
        // a managed array instead is as quick but allocates a new game-side array every time. The
        // data starts after the array's header, four pointers on this runtime; checked once at
        // setup, and the indexer is used if the check ever fails.
        private static Il2CppStructArray<int> s_WallGridTriangles;
        private static int s_WallTextureCoordinateBlockCopy;   // 0 unchecked, 1 works, -1 use the indexer
        private static readonly List<bool> s_WallMemberOnScreen = new List<bool>();

        private static Camera.CameraCallback s_WallShellPreCull, s_WallShellPostRender;
        private static bool s_WallShellHooked;
        private static int s_WallShellHiddenGroup = -1;

        private static bool WallCamerasWanted(SeamlessInteriorInstance instance)
        {
            // Not the fault flag: a failed wall camera leaves its windows on the painted pane, never on
            // the per-window cameras (owner's rule), so a fault must not switch the mode.
            if (s_PrefWindowWallCameras == null || !s_PrefWindowWallCameras.Value) return false;
            return instance != null && instance.Config != null && instance.Config.IsParked;
        }

        // ─── SETUP ───

        private static GameObject CreateWallQuad(InteriorWindowOpening opening)
        {
            var quad = new GameObject("SI_WallQuad");
            quad.layer = WINDOW_PORTAL_QUAD_LAYER;

            Vector3 firstPoint = opening.PortalCenter - opening.Right * (opening.Width * 0.5f) - opening.Up * (opening.Height * 0.5f);
            float[] gridX, gridY, gridZ;
            Il2CppStructArray<Vector2> textureCoordinates;
            var mesh = BuildScreenGridMesh(firstPoint, opening.Right * opening.Width, opening.Up * opening.Height, out gridX, out gridY, out gridZ, out textureCoordinates);
            int vertexCount = gridX.Length;

            quad.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = quad.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;

            s_WallVX.Add(gridX); s_WallVY.Add(gridY); s_WallVZ.Add(gridZ); s_WallTextureCoordinate.Add(textureCoordinates); s_WallUVF.Add(new float[vertexCount * 2]);
            s_WallMemberOnScreen.Add(false);
            return quad;
        }

        // A flat grid of WALL_GRID x WALL_GRID cells over the rectangle corner + across + up, with its
        // points kept in plain float arrays for WriteScreenGridUVs. Shared by the wall cameras
        // looking out and looking in (OutsideInWallCameras.cs).
        private static Mesh BuildScreenGridMesh(Vector3 corner, Vector3 across, Vector3 upSpan,
                                                out float[] gridX, out float[] gridY, out float[] gridZ, out Il2CppStructArray<Vector2> textureCoordinates)
        {
            // PLAIN FLOATS, NOT Vector3 ARITHMETIC. Each Vector3 operation is a native call in this
            // build: the same loop written with them took 3.29 ms a grid against 0.14, and the 42
            // grids of the hangar held the door's frame for 174 ms of a 271 ms setup (2026-09-23).
            float cornerX = corner.x, cornerY = corner.y, cornerZ = corner.z;
            float rightStepX = across.x / WALL_GRID, rightStepY = across.y / WALL_GRID, rightStepZ = across.z / WALL_GRID;
            float upStepX = upSpan.x / WALL_GRID, upStepY = upSpan.y / WALL_GRID, upStepZ = upSpan.z / WALL_GRID;
            int vertexCount = (WALL_GRID + 1) * (WALL_GRID + 1);
            var vertices = new Vector3[vertexCount];
            gridX = new float[vertexCount]; gridY = new float[vertexCount]; gridZ = new float[vertexCount];
            for (int rowIndex = 0; rowIndex <= WALL_GRID; rowIndex++)
                for (int columnIndex = 0; columnIndex <= WALL_GRID; columnIndex++)
                {
                    int index = rowIndex * (WALL_GRID + 1) + columnIndex;
                    float pointX = cornerX + rightStepX * columnIndex + upStepX * rowIndex, pointY = cornerY + rightStepY * columnIndex + upStepY * rowIndex, pointZ = cornerZ + rightStepZ * columnIndex + upStepZ * rowIndex;
                    gridX[index] = pointX; gridY[index] = pointY; gridZ[index] = pointZ;
                    vertices[index] = new Vector3(pointX, pointY, pointZ);
                }
            // Every grid has the same triangles, so one game-side list serves them all.
            if (s_WallGridTriangles == null)
            {
                var triangles = new int[WALL_GRID * WALL_GRID * 6];
                for (int rowIndex = 0, triangleOffset = 0; rowIndex < WALL_GRID; rowIndex++)
                    for (int columnIndex = 0; columnIndex < WALL_GRID; columnIndex++)
                    {
                        int cornerIndex = rowIndex * (WALL_GRID + 1) + columnIndex;
                        triangles[triangleOffset++] = cornerIndex; triangles[triangleOffset++] = cornerIndex + WALL_GRID + 1; triangles[triangleOffset++] = cornerIndex + WALL_GRID + 2;
                        triangles[triangleOffset++] = cornerIndex; triangles[triangleOffset++] = cornerIndex + WALL_GRID + 2; triangles[triangleOffset++] = cornerIndex + 1;
                    }
                s_WallGridTriangles = triangles;
            }

            textureCoordinates = new Il2CppStructArray<Vector2>(vertexCount);
            var mesh = new Mesh();
            mesh.vertices = vertices;
            mesh.uv = textureCoordinates;
            mesh.triangles = s_WallGridTriangles;
            mesh.RecalculateBounds();
            // Rewritten every frame it is drawn.
            mesh.MarkDynamic();
            if (s_WallTextureCoordinateBlockCopy == 0) s_WallTextureCoordinateBlockCopy = WallTextureCoordinateBlockCopyWorks(textureCoordinates) ? 1 : -1;
            return mesh;
        }

        // Every grid point's own screen position, in the render target's texture coordinates: the
        // target covers screen pixels px0..px0+tw, py0..py0+th of the lens vp.
        // Plain floats: Unity's vector arithmetic is a native call per operation in this build.
        private static void WriteScreenGridUVs(float[] gridX, float[] gridY, float[] gridZ, float[] fractions, Il2CppStructArray<Vector2> uvs,
                                               Matrix4x4 viewProjection, int screenWidth, int screenHeight, int pixelLeft, int pixelBottom, int textureWidth, int textureHeight)
        {
            float viewProjection00 = viewProjection.m00, viewProjection01 = viewProjection.m01, viewProjection02 = viewProjection.m02, viewProjection03 = viewProjection.m03, viewProjection10 = viewProjection.m10, viewProjection11 = viewProjection.m11, viewProjection12 = viewProjection.m12, viewProjection13 = viewProjection.m13, viewProjection30 = viewProjection.m30, viewProjection31 = viewProjection.m31, viewProjection32 = viewProjection.m32, viewProjection33 = viewProjection.m33;
            float scaleX = 0.5f * screenWidth / textureWidth, scaleY = 0.5f * screenHeight / textureHeight, offsetX = (0.5f * screenWidth - pixelLeft) / textureWidth, offsetY = (0.5f * screenHeight - pixelBottom) / textureHeight;
            for (int vertexIndex = 0; vertexIndex < gridX.Length; vertexIndex++)
            {
                float pointX = gridX[vertexIndex], pointY = gridY[vertexIndex], pointZ = gridZ[vertexIndex];
                float clipWidth = viewProjection30 * pointX + viewProjection31 * pointY + viewProjection32 * pointZ + viewProjection33;
                if (clipWidth <= 1e-4f) { fractions[2 * vertexIndex] = 0f; fractions[2 * vertexIndex + 1] = 0f; continue; }
                float clipX = (viewProjection00 * pointX + viewProjection01 * pointY + viewProjection02 * pointZ + viewProjection03) / clipWidth, clipY = (viewProjection10 * pointX + viewProjection11 * pointY + viewProjection12 * pointZ + viewProjection13) / clipWidth;
                fractions[2 * vertexIndex] = clipX * scaleX + offsetX; fractions[2 * vertexIndex + 1] = clipY * scaleY + offsetY;
            }
            if (s_WallTextureCoordinateBlockCopy > 0) System.Runtime.InteropServices.Marshal.Copy(fractions, 0, uvs.Pointer + 4 * System.IntPtr.Size, fractions.Length);
            else for (int vertexIndex = 0; vertexIndex < gridX.Length; vertexIndex++) uvs[vertexIndex] = new Vector2(fractions[2 * vertexIndex], fractions[2 * vertexIndex + 1]);
        }

        private static bool WallTextureCoordinateBlockCopyWorks(Il2CppStructArray<Vector2> textureCoordinates)
        {
            try
            {
                int last = textureCoordinates.Length - 1;
                var probe = new float[textureCoordinates.Length * 2];
                probe[0] = 0.25f; probe[1] = 0.5f; probe[last * 2] = 0.75f; probe[last * 2 + 1] = 1f;
                System.Runtime.InteropServices.Marshal.Copy(probe, 0, textureCoordinates.Pointer + 4 * System.IntPtr.Size, probe.Length);
                bool succeeded = textureCoordinates[0] == new Vector2(0.25f, 0.5f) && textureCoordinates[last] == new Vector2(0.75f, 1f);
                textureCoordinates[0] = Vector2.zero; textureCoordinates[last] = Vector2.zero;
                if (!succeeded) ModLogger.Warning("[WALL-CAMERA] The fast texture coordinate copy read back wrong; using the slow one.");
                return succeeded;
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[WALL-CAMERA] The fast texture coordinate copy failed; using the slow one: {exception.Message}");
                return false;
            }
        }

        // After PairWindowOpeningsToShell: needs each opening's offset and view start.
        private static void BuildWallGroups(string id)
        {
            s_WallGroups.Clear();
            // The room-to-building offset alone. The view start is the per-window cameras' way of
            // leaving the building's own frame out: they start their picture past it. A wall camera
            // hides the frame instead (FindWallShellPieces), so its eye goes exactly where the player's
            // would stand at the building. The console version added the view start; on the pair it
            // was tried on that was 4 and 6 cm, and on the hangar's inner doors it is 52 and 61.
            var offsets = new List<Vector3>(s_WindowPortalOpenings.Count);
            for (int index = 0; index < s_WindowPortalOpenings.Count; index++) offsets.Add(s_WindowPortalDelta[index]);

            // The building's hand-made groups first. A window is taken by the first group naming it;
            // one facing another way than the group's first window is left to the rules.
            var taken = new bool[s_WindowPortalOpenings.Count];
            int handMade = 0;
            SeamlessInteriorInstance rowInstance;
            BuildingWindowOverride row;
            if (WindowHandGroups && id != null && ActiveInteriors.TryGetValue(id, out rowInstance) && rowInstance != null && rowInstance.Config != null
                && TryGetBuildingWindowOverride(rowInstance.Config.ExteriorShellPrefabName, out row) && row.ViewOutGroups != null)
            {
                for (int handGroupIndex = 0; handGroupIndex < row.ViewOutGroups.Length; handGroupIndex++)
                {
                    var hand = row.ViewOutGroups[handGroupIndex];
                    if (hand == null) continue;
                    WallGroup group = null;
                    foreach (int windowIndex in hand)
                    {
                        if (windowIndex < 0 || windowIndex >= s_WindowPortalOpenings.Count || taken[windowIndex]) continue;
                        if (group == null) group = new WallGroup { Outward = s_WindowPortalOpenings[windowIndex].Outward, Hand = true };
                        else if (Vector3.Dot(group.Outward, s_WindowPortalOpenings[windowIndex].Outward) < WALL_SAME_FACING) continue;
                        group.Members.Add(windowIndex);
                        taken[windowIndex] = true;
                    }
                    if (group == null) continue;
                    group.HandIndex = handGroupIndex;
                    if (row.ViewOutGroupSidewaysCentimeters != null && handGroupIndex < row.ViewOutGroupSidewaysCentimeters.Length) group.SidewaysCentimeters = row.ViewOutGroupSidewaysCentimeters[handGroupIndex];
                    s_WallGroups.Add(group);
                    handMade++;
                }
            }

            var groupingOrder = WallGroupingOrder(s_WindowPortalOpenings.Count, index => !taken[index], index => s_WindowPortalOpenings[index].Outward,
                                                  index => Vector3.Dot(s_WindowPortalOpenings[index].PortalCenter, s_WindowPortalOpenings[index].Outward), index => offsets[index]);
            foreach (int index in groupingOrder)
            {
                var opening = s_WindowPortalOpenings[index];
                WallGroup home = null;
                // A window that is not a rectangle stays alone, on its own camera (ShapedViews.cs).
                for (int groupIndex = 0; groupIndex < s_WallGroups.Count && home == null && opening.Outline == null; groupIndex++)
                {
                    var group = s_WallGroups[groupIndex];
                    if (group.Hand) continue;
                    if (s_WindowPortalOpenings[group.Members[0]].Outline != null) continue;
                    if (Vector3.Dot(group.Outward, opening.Outward) < WALL_SAME_FACING) continue;
                    bool agrees = true;
                    for (int memberIndex = 0; memberIndex < group.Members.Count && agrees; memberIndex++)
                    {
                        Vector3 apart = offsets[group.Members[memberIndex]] - offsets[index];
                        float along = Vector3.Dot(apart, group.Outward);
                        float plane = Vector3.Dot(s_WindowPortalOpenings[group.Members[memberIndex]].PortalCenter - opening.PortalCenter, group.Outward);
                        agrees = Mathf.Abs(plane) <= WallSamePlane
                              && Mathf.Abs(along) <= WALL_SAME_OFFSET_ALONG
                              && (apart - group.Outward * along).magnitude <= WALL_SAME_OFFSET_ACROSS;
                    }
                    if (agrees) home = group;
                }
                if (home == null)
                {
                    home = new WallGroup { Outward = opening.Outward };
                    s_WallGroups.Add(home);
                }
                home.Members.Add(index);
            }

            // A WINDOW ALONE IN ITS GROUP KEEPS THE PER-WINDOW CAMERA. It gains nothing from a wall
            // camera, and the wall camera's way of keeping the building out of its view, hiding the
            // building's pieces between the lens and the glass, hides whole meshes: the Camp Office's
            // walls, porch roof and roof snow are one, STR_CampOfficeBase, 12 x 9.4 x 11.9 m, and its
            // front windows lost the porch with its icicles left floating (owner, 2026-09-23). The
            // per-window camera starts its picture at the glass and never had that problem. Its quad is
            // the plain four-corner one that camera draws on.
            foreach (var group in s_WallGroups)
            {
                if (group.Members.Count != 1) continue;
                group.Alone = true;
                int memberIndex = group.Members[0];
                var old = s_WindowPortalQuads[memberIndex];
                if (old != null)
                {
                    var oldFilter = old.GetComponent<MeshFilter>();
                    if (oldFilter != null && oldFilter.sharedMesh != null) Object.Destroy(oldFilter.sharedMesh);
                    Object.Destroy(old);
                }
                s_WindowPortalQuads[memberIndex] = CreateWindowPortalQuad(s_WindowPortalOpenings[memberIndex]);
            }

            var report = new System.Text.StringBuilder();
            for (int groupIndex = 0; groupIndex < s_WallGroups.Count; groupIndex++)
            {
                var group = s_WallGroups[groupIndex];
                Vector3 mean = Vector3.zero;
                foreach (int memberIndex in group.Members) mean += offsets[memberIndex];
                group.Offset = mean / group.Members.Count;
                // Slid along the wall by hand; the report still says how far the members stand from
                // their own mean, and the slide beside it.
                Vector3 meanOffset = group.Offset;
                if (group.SidewaysCentimeters != 0f) group.Offset += Vector3.Cross(Vector3.up, group.Outward).normalized * (group.SidewaysCentimeters / 100f);
                float spread = 0f;
                foreach (int memberIndex in group.Members) spread = Mathf.Max(spread, (offsets[memberIndex] - meanOffset).magnitude);
                report.Append(groupIndex + 1).Append(": ").Append(string.Join(",", group.Members)).Append($" ({spread * 100f:F1}{(group.Hand ? ", by hand" : "")}{(group.SidewaysCentimeters != 0f ? $", slid {group.SidewaysCentimeters:F0} cm" : "")}); ");
            }
            int alone = 0; foreach (var group in s_WallGroups) if (group.Members.Count == 1) alone++;
            ModLogger.Info($"[WALL-CAMERA] {id}: {s_WindowPortalOpenings.Count} windows: {s_WallGroups.Count - alone} wall cameras for grouped windows, {alone} windows alone on their own per-window camera ({handMade} by hand from the building's row; allowance {WALL_SAME_OFFSET_ACROSS * 100f:F0} cm sideways, {WALL_SAME_OFFSET_ALONG * 100f:F0} cm along, plane {WallSamePlane * 100f:F1} cm, {(WallGroupingSorted ? "sorted" : "by index")}). Group: windows (furthest from the group's mean offset, cm): {report}");

            s_WallSlotGroup = new int[s_WindowPortalSlotCount];
            for (int deepIndex = 0; deepIndex < s_WallSlotGroup.Length; deepIndex++) s_WallSlotGroup[deepIndex] = -1;

            if (s_WallShellPreCull == null)
            {
                s_WallShellPreCull = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnWallShellPreCull));
                s_WallShellPostRender = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(OnWallShellPostRender));
            }
            if (!s_WallShellHooked)
            {
                Camera.onPreCull += s_WallShellPreCull;
                Camera.onPostRender += s_WallShellPostRender;
                s_WallShellHooked = true;
            }
        }

        // The shell's pieces standing between the lens and any of this group's panes: from just outside
        // a pane's glass to WALL_SHELL_HIDE_DEPTH inside it, and near that pane. Each member is looked
        // at on its own plane, since a group's windows may stand on several (the hangar's staggered
        // front doors). Read on first draw, when KeepParkedShellOn has certainly had the shell on.
        private static void FindWallShellPieces(WallGroup group, SeamlessInteriorInstance instance)
        {
            group.Hidden = new List<Renderer>();
            group.HiddenModes = new List<UnityEngine.Rendering.ShadowCastingMode>();
            group.HiddenOff = new List<bool>();
            if (instance == null || instance.ExteriorShell == null) return;

            Vector3 outward = group.Outward;
            var renderers = instance.ExteriorShell.GetComponentsInChildren<Renderer>(true);
            for (int index = 0; index < renderers.Length; index++)
            {
                var renderer = renderers[index];
                if (renderer == null) continue;
                var mode = renderer.shadowCastingMode;
                if (mode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) continue;     // never drawn anyway
                Bounds rendererBounds = renderer.bounds;
                float ext = Mathf.Abs(rendererBounds.extents.x * outward.x) + Mathf.Abs(rendererBounds.extents.y * outward.y) + Mathf.Abs(rendererBounds.extents.z * outward.z);
                bool between = false;
                foreach (int memberIndex in group.Members)
                {
                    Vector3 glass = s_WindowPortalOpenings[memberIndex].PortalCenter + group.Offset;
                    float centerDepth = Vector3.Dot(rendererBounds.center - glass, outward);
                    if (centerDepth - ext > 0.05f || centerDepth + ext < -WALL_SHELL_HIDE_DEPTH) continue;
                    if ((rendererBounds.center - glass).magnitude > WALL_SHELL_HIDE_REACH) continue;
                    between = true; break;
                }
                if (!between) continue;
                group.Hidden.Add(renderer);
                group.HiddenModes.Add(mode);
                // Shadows only keeps its shadow on the ground outside. A piece that casts none is
                // switched off instead: ShadowsOnly would give it one.
                group.HiddenOff.Add(mode == UnityEngine.Rendering.ShadowCastingMode.Off);
            }

            AddViewOutHides(group, instance);
        }

        // The building row's ViewOutHides: world objects by name prefix, near this group's glass, hidden
        // from this camera like the shell pieces above. Searched once, on first draw, and only for a row
        // that asks, so no other building pays for the search.
        private static void AddViewOutHides(WallGroup group, SeamlessInteriorInstance instance)
        {
            if (instance.Config == null) return;
            BuildingWindowOverride row;
            if (!TryGetBuildingWindowOverride(instance.Config.ExteriorShellPrefabName, out row) || row.ViewOutHides == null) return;

            Renderer[] all = null;
            foreach (var hide in row.ViewOutHides)
            {
                if (hide == null || hide.RoomWindows == null || hide.NamePrefixes == null) continue;
                bool ours = false;
                foreach (int windowIndex in hide.RoomWindows) if (group.Members.Contains(windowIndex)) { ours = true; break; }
                if (!ours) continue;

                if (all == null) all = Resources.FindObjectsOfTypeAll<Renderer>();
                for (int innerIndex = 0; innerIndex < all.Length; innerIndex++)
                {
                    var renderer = all[innerIndex];
                    if (renderer == null || !renderer.gameObject.activeInHierarchy || group.Hidden.Contains(renderer)) continue;
                    string name = renderer.gameObject.name;
                    bool named = false;
                    foreach (var prefix in hide.NamePrefixes) if (!string.IsNullOrEmpty(prefix) && name.StartsWith(prefix, System.StringComparison.Ordinal)) { named = true; break; }
                    if (!named) continue;
                    bool near = false;
                    foreach (int memberIndex in group.Members)
                    {
                        Vector3 glass = s_WindowPortalOpenings[memberIndex].GlassCenter + group.Offset;
                        if ((renderer.bounds.ClosestPoint(glass) - glass).magnitude <= hide.WithinMeters) { near = true; break; }
                    }
                    if (!near) continue;
                    var mode = renderer.shadowCastingMode;
                    group.Hidden.Add(renderer);
                    group.HiddenModes.Add(mode);
                    group.HiddenOff.Add(mode == UnityEngine.Rendering.ShadowCastingMode.Off);
                }
            }
        }

        // ─── EVERY FRAME, FROM THE POSTFIX ON vp_FPSCamera.LateUpdate ───

        internal static void TickWallCameras()
        {
            if (!s_WallCamerasActive || s_WallCamerasFaulted || s_WindowPortalCams == null || s_WallGroups.Count == 0) return;
            try { DrawWallCameras(); }
            catch (System.Exception exception)
            {
                s_WallCamerasFaulted = true;
                try { StopWallCameras(); } catch { }
                ModLogger.Warning($"[WALL-CAMERA] The wall cameras failed and are off until the game is restarted; the windows show the painted pane: {exception}");
            }
        }

        private static void StopWallCameras()
        {
            RestoreWallShell();
            if (s_WindowPortalCams != null)
                foreach (var camera in s_WindowPortalCams) if (camera != null) camera.enabled = false;
            foreach (var quad in s_WindowPortalQuads)
            {
                if (quad == null) continue;
                var meshRenderer = quad.GetComponent<MeshRenderer>();
                if (meshRenderer != null) meshRenderer.enabled = false;
            }
        }

        private static void DrawWallCameras()
        {
            Camera main = GameManager.GetMainCamera();
            if (main == null) return;

            RestoreParkedRoomShadow();      // the backstops; a camera switched off between its callbacks
            RestoreWindowViewAmbient();     // must not leave its switch in the player's own view
            RestoreWallShell();

            SeamlessInteriorInstance instance = null;
            if (s_WindowPortalInstanceId != null) ActiveInteriors.TryGetValue(s_WindowPortalInstanceId, out instance);

            // Every frame, so the arithmetic below is on the fields: Unity's own Vector3 and Matrix4x4
            // operators, Mathf and "!= null" each leave garbage in the game (NoGarbageMath.cs).
            Vector3 eye = main.transform.position;
            Matrix4x4 view = main.worldToCameraMatrix, proj = main.projectionMatrix;
            Matrix4x4 viewProjection = NoGarbageMath.Mul(proj, view);
            int screenWidth = Screen.width, screenHeight = Screen.height;

            // Which windows are on screen, each group's rectangle round them, and its priority.
            s_WallOrder.Clear();
            for (int groupIndex = 0; groupIndex < s_WallGroups.Count; groupIndex++)
            {
                var group = s_WallGroups[groupIndex];
                group.Visible = false; group.Priority = 0f;
                group.MinimumX = float.MaxValue; group.MaximumX = float.MinValue; group.MinimumY = float.MaxValue; group.MaximumY = float.MinValue;
                foreach (int index in group.Members)
                {
                    s_WallMemberOnScreen[index] = false;
                    var opening = s_WindowPortalOpenings[index];
                    Vector3 corner = NoGarbageMath.AddScaled(NoGarbageMath.AddScaled(opening.PortalCenter, opening.Right, -opening.Width * 0.5f), opening.Up, -opening.Height * 0.5f);
                    float eyeDistance = NoGarbageMath.Dot(NoGarbageMath.Sub(corner, eye), opening.Outward);
                    if (eyeDistance <= WINDOW_PORTAL_MINIMUM_EYE_DISTANCE) continue;
                    // Leaves the visible part in s_WindowPortalPoly.
                    if (!IsWindowOpeningOnScreen(opening, corner)) continue;
                    s_WallMemberOnScreen[index] = true;
                    group.Visible = true;
                    for (int pointIndex = 0; pointIndex < s_WindowPortalPoly.Count; pointIndex++)
                    {
                        Vector3 point = s_WindowPortalPoly[pointIndex];
                        Vector4 clip = NoGarbageMath.MulPoint4(viewProjection, point);
                        if (clip.w <= 1e-5f) continue;
                        float screenX = (clip.x / clip.w * 0.5f + 0.5f) * screenWidth, screenY = (clip.y / clip.w * 0.5f + 0.5f) * screenHeight;
                        if (screenX < group.MinimumX) group.MinimumX = screenX; if (screenX > group.MaximumX) group.MaximumX = screenX;
                        if (screenY < group.MinimumY) group.MinimumY = screenY; if (screenY > group.MaximumY) group.MaximumY = screenY;
                    }
                    // The same nearest-and-largest measure as the per-window cameras, summed over the wall.
                    float straight = System.Math.Max(NoGarbageMath.Distance(opening.PortalCenter, eye), 0.1f);
                    group.Priority += (opening.Width * opening.Height) * (eyeDistance / straight) / (straight * straight);
                }
                if (!group.Visible || group.MaximumX <= group.MinimumX || group.MaximumY <= group.MinimumY) { group.Visible = false; continue; }
                if (group.WasDrawn) group.Priority *= WINDOW_PORTAL_HYSTERESIS;
                s_WallOrder.Add(groupIndex);
            }

            // Nearest and largest first, as many as there are slots.
            s_WallOrder.Sort((firstGroupIndex, secondGroupIndex) => s_WallGroups[secondGroupIndex].Priority.CompareTo(s_WallGroups[firstGroupIndex].Priority));
            int drawCount = System.Math.Min(s_WallOrder.Count, s_WindowPortalSlotCount);

            for (int groupIndex = 0; groupIndex < s_WallGroups.Count; groupIndex++) s_WallGroups[groupIndex].WasDrawn = false;
            for (int deepIndex = 0; deepIndex < s_WallSlotGroup.Length; deepIndex++) s_WallSlotGroup[deepIndex] = -1;

            // Every window not drawn this frame shows the painted pane: its quad off.
            for (int index = 0; index < s_WindowPortalQuads.Count; index++)
            {
                if (!IsAliveDirect(s_WindowPortalQuads[index])) continue;
                var meshRenderer = s_WindowPortalQuads[index].GetComponent<MeshRenderer>();
                if (IsAliveDirect(meshRenderer)) meshRenderer.enabled = false;
            }
            for (int deepIndex = drawCount; deepIndex < s_WindowPortalCams.Length; deepIndex++)
                if (IsAliveDirect(s_WindowPortalCams[deepIndex])) s_WindowPortalCams[deepIndex].enabled = false;

            for (int deepIndex = 0; deepIndex < drawCount; deepIndex++)
            {
                var group = s_WallGroups[s_WallOrder[deepIndex]];
                // Won fairly: it keeps defending its slot even if drawing it fails this frame.
                group.WasDrawn = true;
                if (group.Alone)
                {
                    // The slot's camera may last have drawn a wall with a view matrix of its own.
                    var camera = s_WindowPortalCams[deepIndex];
                    if (IsAliveDirect(camera)) camera.ResetWorldToCameraMatrix();
                    DrawOneWindowPortal(group.Members[0], deepIndex, main, eye);
                    continue;
                }
                if (group.Hidden == null) FindWallShellPieces(group, instance);
                DrawWallGroup(group, s_WallOrder[deepIndex], deepIndex, main, eye, view, proj, viewProjection, screenWidth, screenHeight);
            }
        }

        // ─── THE FOG IN A VIEW OUT COUNTS FROM THE WALL, NOT FROM THE PLAYER'S EYE ───
        //
        // The wall camera stands where the player's eye is, which the perspective needs, and Unity's
        // fog grows with depth from the camera, so the room's own air was fogging the view: from
        // 44.7 m back, something 50 m past the glass carried 16% fog instead of 5%, and a blizzard
        // (0.055) turned the glass white (owner, 2026-09-27: "the fog density is including the volume
        // of the room I'm in... not starting at the window"). A room has no fog.
        //
        // WHAT THE FOG READS: F = k (n . P - h), for P in the player's view space: n the group's
        // outward, h the depth along n of the group's INNERMOST glass (all members, on screen or not,
        // so it never jumps), k = 1 / (n . gaze) so the middle of the view is exact, clamped at a
        // cosine of 0.2. A first version counted from the nearest ON-SCREEN member's glass, and the
        // fog jumped as windows left or entered the screen: "The fog now changes with zoom level",
        // "a sharp cuttof ... by panning up and back down". The wall version: "This looks good enough
        // that I can't see any transition" (LOG-2026-09-27 0927-16, 0927-17). What it costs: at a
        // slant, the fog is exact only at the middle of the view, and a group whose windows stand on
        // two planes (the hangar's sides) fogs its outer row by the planes' distance.
        //
        // Until 2026-09-28 this bent the camera's projection so forward shader fog read F; a bent
        // camera is rendered forward by Unity, so it now only returns the depth for the fog pass
        // (WindowViewFog.cs), which subtracts it. A window alone on its own camera needs none of this:
        // that camera's near plane is the window, and the pass already counts from it.
        private const float FOG_FROM_WALL_MINIMUM_COS = 0.2f;

        // Returns the view depth the fog counts from, h / cos (0: from the camera), for the fog pass
        // (WindowViewFog.cs). Never bends the projection: Unity renders a bent camera forward.
        private static float FogFromTheGlass(WallGroup group, Camera main, Vector3 eye)
        {
            Vector3 outward = group.Outward;
            float nearestGlassDistance = float.MaxValue;
            foreach (int index in group.Members)
            {
                float glassDistance = NoGarbageMath.Dot(NoGarbageMath.Sub(s_WindowPortalOpenings[index].GlassCenter, eye), outward);
                if (glassDistance < nearestGlassDistance) nearestGlassDistance = glassDistance;
            }
            if (nearestGlassDistance == float.MaxValue || nearestGlassDistance <= 0f) return 0f;               // standing past the wall
            Vector3 outwardInViewSpace = NoGarbageMath.MulDirection(main.worldToCameraMatrix, outward); // view space, z toward the viewer
            float cos = -outwardInViewSpace.z;                                             // n . gaze
            if (cos <= 0.01f) return 0f;
            return nearestGlassDistance / System.Math.Max(cos, FOG_FROM_WALL_MINIMUM_COS);
        }

        private static int WallTargetSize(int need, int current)
        {
            if (current >= need && current - need < WALL_TARGET_SLACK) return current;
            return System.Math.Max(WALL_TARGET_STEP, ((need + WALL_TARGET_STEP - 1) / WALL_TARGET_STEP) * WALL_TARGET_STEP);
        }

        // ─── A VIEW'S TEXTURE IS REPLACED A FEW TIMES A MINUTE, NOT SIX TIMES A SECOND ───
        //
        // The texture matches the windows' rectangle on screen, so a camera draws only the pixels that
        // show. With WallTargetSize it was replaced whenever the rectangle grew by one pixel past it or
        // shrank 256 below it, and strafing at the hangar on a 4K screen crossed those lines constantly:
        // 357 replacements in a minute, each a new texture and a new TAA pair for its camera, and one
        // of the five hitches that minute sat on a burst of them (2026-10-24, owner: "Build the coarser
        // texture sizing"). Now a texture grows to the next quarter of the screen, and shrinks only
        // when the rectangle has needed a whole quarter less for WALL_TARGET_SHRINK_SECONDS. The cost:
        // up to a quarter of the screen drawn beyond the windows' rectangle until then.
        private const float WALL_TARGET_SHRINK_SECONDS = 2f;
        private static float[] s_WallTargetShrinkSince = new float[0];

        private static void WallTargetSizes(int slot, int neededWidth, int neededHeight, int currentWidth, int currentHeight, int screenWidth, int screenHeight, out int textureWidth, out int textureHeight)
        {
            if (slot >= s_WallTargetShrinkSince.Length)
            {
                int old = s_WallTargetShrinkSince.Length;
                System.Array.Resize(ref s_WallTargetShrinkSince, slot + 1);
                for (int index = old; index < s_WallTargetShrinkSince.Length; index++) s_WallTargetShrinkSince[index] = -1f;
            }
            int stepWidth = System.Math.Max(WALL_TARGET_STEP, screenWidth / 4), stepHeight = System.Math.Max(WALL_TARGET_STEP, screenHeight / 4);
            textureWidth = currentWidth; textureHeight = currentHeight;
            if (currentWidth < neededWidth || currentHeight < neededHeight)
            {
                textureWidth = WallTargetStepUp(neededWidth, stepWidth, screenWidth); textureHeight = WallTargetStepUp(neededHeight, stepHeight, screenHeight);
                s_WallTargetShrinkSince[slot] = -1f;
                return;
            }
            if (currentWidth - neededWidth < stepWidth && currentHeight - neededHeight < stepHeight) { s_WallTargetShrinkSince[slot] = -1f; return; }
            float now = Time.unscaledTime;
            if (s_WallTargetShrinkSince[slot] < 0f) { s_WallTargetShrinkSince[slot] = now; return; }
            if (now - s_WallTargetShrinkSince[slot] < WALL_TARGET_SHRINK_SECONDS) return;
            textureWidth = WallTargetStepUp(neededWidth, stepWidth, screenWidth); textureHeight = WallTargetStepUp(neededHeight, stepHeight, screenHeight);
            s_WallTargetShrinkSince[slot] = -1f;
        }

        // The next whole step at or above need, but never past the screen unless need itself is.
        private static int WallTargetStepUp(int need, int step, int screen)
        {
            int up = ((need + step - 1) / step) * step;
            return System.Math.Max(need, System.Math.Min(up, screen));
        }

        // THE WALL CAMERA DRAWS NOTHING NEARER THAN ITS WINDOWS. It stands where the player's eye is, carried
        // over to the building, and a room is deeper than its building: from the back of Thompson's Store the
        // lens stood 11.4 m behind the front wall, out in the yard, and everything between was drawn and slid
        // against the strafe (owner, 2026-10-10: "parts of the exterior shell are still visible zooming by").
        // The hide list cannot cover that: it holds whole pieces of the building's own body within 3 m. So the
        // view starts at the nearest point of the group's panes on screen. Only the near distance changes, in
        // the two terms that carry it, so the projection is not bent. One on and off pair at the store showed
        // it; his look from the back of the room is owed. NOT CHECKED: fog and falling snow in these views.
        internal static bool WallCameraStartsAtItsWindows = true;
        private const float WALL_VIEW_STARTS_BEFORE_THE_PANE = 0.05f;

        private static Matrix4x4 StartingAtTheWindows(WallGroup group, Camera main, Vector3 eye, Matrix4x4 projection, out float startsAt)
        {
            startsAt = main.nearClipPlane;
            if (!WallCameraStartsAtItsWindows) return projection;
            Vector3 gaze = main.transform.forward;
            float nearest = float.MaxValue;
            foreach (int index in group.Members)
            {
                if (index >= s_WallVX.Count || !s_WallMemberOnScreen[index]) continue;
                float[] vertexXs = s_WallVX[index], vertexYs = s_WallVY[index], vertexZs = s_WallVZ[index];
                for (int deepIndex = 0; deepIndex < vertexXs.Length; deepIndex++)
                {
                    float depth = (vertexXs[deepIndex] - eye.x) * gaze.x + (vertexYs[deepIndex] - eye.y) * gaze.y + (vertexZs[deepIndex] - eye.z) * gaze.z;
                    if (depth < nearest) nearest = depth;
                }
            }
            float near = nearest - WALL_VIEW_STARTS_BEFORE_THE_PANE, far = main.farClipPlane;
            if (nearest == float.MaxValue || near <= main.nearClipPlane || far - near < 1f) return projection;
            projection.m22 = -(far + near) / (far - near);
            projection.m23 = -2f * far * near / (far - near);
            startsAt = near;
            return projection;
        }

        private static void DrawWallGroup(WallGroup group, int groupIndex, int slot, Camera main, Vector3 eye,
                                          Matrix4x4 view, Matrix4x4 proj, Matrix4x4 viewProjection, int screenWidth, int screenHeight)
        {
            int pixelLeft = System.Math.Max(0, (int)System.Math.Floor(group.MinimumX) - WALL_SCREEN_MARGIN), pixelBottom = System.Math.Max(0, (int)System.Math.Floor(group.MinimumY) - WALL_SCREEN_MARGIN);
            int pixelRight = System.Math.Min(screenWidth, (int)System.Math.Ceiling(group.MaximumX) + WALL_SCREEN_MARGIN), pixelTop = System.Math.Min(screenHeight, (int)System.Math.Ceiling(group.MaximumY) + WALL_SCREEN_MARGIN);
            if (pixelRight <= pixelLeft || pixelTop <= pixelBottom) return;

            var current = s_WindowPortalSlotTargets[slot];
            bool hasCurrent = IsAliveDirect(current);
            int textureWidth, textureHeight;
            WallTargetSizes(slot, pixelRight - pixelLeft, pixelTop - pixelBottom, hasCurrent ? current.width : 0, hasCurrent ? current.height : 0, screenWidth, screenHeight, out textureWidth, out textureHeight);
            if (!EnsureWindowPortalSlot(slot, main, textureWidth, textureHeight)) return;
            Camera camera = s_WindowPortalCams[slot];

            // The player's lens, narrowed to the target's pixels on screen: one texel per pixel.
            float clipLeft = pixelLeft / (float)screenWidth * 2f - 1f, clipRight = (pixelLeft + textureWidth) / (float)screenWidth * 2f - 1f;
            float clipBottom = pixelBottom / (float)screenHeight * 2f - 1f, clipTop = (pixelBottom + textureHeight) / (float)screenHeight * 2f - 1f;
            Matrix4x4 narrow = NoGarbageMath.Identity();
            narrow.m00 = 2f / (clipRight - clipLeft); narrow.m03 = -(clipLeft + clipRight) / (clipRight - clipLeft);
            narrow.m11 = 2f / (clipTop - clipBottom); narrow.m13 = -(clipBottom + clipTop) / (clipTop - clipBottom);

            Vector3 offset = group.Offset;
            camera.transform.SetPositionAndRotation(NoGarbageMath.Add(eye, offset), main.transform.rotation);
            // LOD from the player's field of view, captured after the zoom (see DrawOneWindowPortal).
            // ORDER MATTERS: these reset an explicit projection matrix, so they go first.
            camera.fieldOfView = s_LateFieldOfView;
            camera.aspect = main.aspect;
            // THE CAMERA IS TOLD WHERE ITS VIEW STARTS. Unity turns the depth buffer back into distance from
            // the camera's own near and far, not from the matrix. With the view starting at the windows and
            // the camera still holding the player's near, the far scenery read as a few meters away and the
            // fog left it (owner, 2026-10-10: "the fog is mostly absent from the far distant scenery. It
            // partially comes back if you get right up to the window", "View angle also changes it").
            float startsAt;
            Matrix4x4 lens = StartingAtTheWindows(group, main, eye, NoGarbageMath.Mul(narrow, proj), out startsAt);
            camera.nearClipPlane = startsAt;
            camera.farClipPlane = main.farClipPlane;
            Matrix4x4 roomToBuilding = NoGarbageMath.Translation(NoGarbageMath.Neg(offset));
            camera.worldToCameraMatrix = NoGarbageMath.Mul(view, roomToBuilding);
            camera.projectionMatrix = lens;
            float fogStartsAt = ParkedCullEyeInForce ? FogFromTheGlass(group, main, eye) : 0f;
            UseWindowViewFogPass(camera, slot, main, fogStartsAt, true);   // see WindowViewFog.cs
            SharePlayerBuffersWith(camera, slot, main);   // see WindowViewFog.cs
            TellTaaHowViewMoves(camera, main, roomToBuilding);   // see ViewMotionVectors.cs
            camera.enabled = true;
            s_WallSlotGroup[slot] = groupIndex;

            // Each visible window's grid: every point's own screen position, in the target's pixels.
            Material material = s_WindowPortalSlotMaterials[slot];
            foreach (int index in group.Members)
            {
                if (!s_WallMemberOnScreen[index] || !IsAliveDirect(s_WindowPortalQuads[index])) continue;
                var uvs = s_WallTextureCoordinate[index];
                WriteScreenGridUVs(s_WallVX[index], s_WallVY[index], s_WallVZ[index], s_WallUVF[index], uvs, viewProjection, screenWidth, screenHeight, pixelLeft, pixelBottom, textureWidth, textureHeight);
                var quad = s_WindowPortalQuads[index];
                quad.GetComponent<MeshFilter>().sharedMesh.uv = uvs;
                var renderer = quad.GetComponent<MeshRenderer>();
                // Compared by native object: "!=" on two Unity objects is a call that leaves garbage.
                var shown = renderer.sharedMaterial;
                if ((object)shown == null || shown.Pointer != material.Pointer) renderer.sharedMaterial = material;
                renderer.enabled = true;
                TellTaaWhichSheet(camera, renderer);
            }
        }

        // ─── THE SHELL BETWEEN THE LENS AND THE GLASS, KEPT OUT OF EACH WALL CAMERA ───
        //
        // Per camera, in onPreCull and put back in onPostRender, the same way the parked room's shadow
        // is kept out of the views (ParkedRoomShadow.cs, which also explains the two IL2CPP traps).

        private static int WallSlotOf(Camera camera)
        {
            // By native object, as IsWindowPortalCamera does: "== null" and GetInstanceID leave garbage.
            if (!IsAliveDirect(camera) || s_WindowPortalCams == null) return -1;
            System.IntPtr native = camera.Pointer;
            for (int deepIndex = 0; deepIndex < s_WindowPortalCams.Length; deepIndex++)
                if ((object)s_WindowPortalCams[deepIndex] != null && s_WindowPortalCams[deepIndex].Pointer == native) return deepIndex;
            return -1;
        }

        private static void OnWallShellPreCull(Camera camera)
        {
            try
            {
                if (!s_WallCamerasActive || s_WallShellHiddenGroup >= 0 || s_WallSlotGroup == null) return;
                int slot = WallSlotOf(camera);
                if (slot < 0 || slot >= s_WallSlotGroup.Length) return;
                int groupIndex = s_WallSlotGroup[slot];
                if (groupIndex < 0 || groupIndex >= s_WallGroups.Count || s_WallGroups[groupIndex].Hidden == null) return;
                var group = s_WallGroups[groupIndex];
                s_WallShellHiddenGroup = groupIndex;
                for (int index = 0; index < group.Hidden.Count; index++)
                {
                    var renderer = group.Hidden[index];
                    if (!IsAliveDirect(renderer)) continue;
                    if (group.HiddenOff[index]) renderer.enabled = false;
                    else renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                }
            }
            catch (System.Exception exception) { FaultWallShell(exception); }
        }

        private static void OnWallShellPostRender(Camera camera)
        {
            try
            {
                if (s_WallShellHiddenGroup < 0 || WallSlotOf(camera) < 0) return;
                RestoreWallShell();
            }
            catch (System.Exception exception) { FaultWallShell(exception); }
        }

        private static void RestoreWallShell()
        {
            int hiddenGroupIndex = s_WallShellHiddenGroup;
            if (hiddenGroupIndex < 0) return;
            s_WallShellHiddenGroup = -1;
            if (hiddenGroupIndex >= s_WallGroups.Count || s_WallGroups[hiddenGroupIndex].Hidden == null) return;
            var group = s_WallGroups[hiddenGroupIndex];
            for (int index = 0; index < group.Hidden.Count; index++)
            {
                var renderer = group.Hidden[index];
                if (!IsAliveDirect(renderer)) continue;
                if (group.HiddenOff[index]) renderer.enabled = true;
                else renderer.shadowCastingMode = group.HiddenModes[index];
            }
        }

        private static void FaultWallShell(System.Exception exception)
        {
            if (s_WallCamerasFaulted) return;
            s_WallCamerasFaulted = true;
            try { StopWallCameras(); UnhookWallShell(); } catch { }
            ModLogger.Warning($"[WALL-CAMERA] Keeping the building out of the wall cameras failed; the wall cameras are off until the game is restarted: {exception.Message}");
        }

        private static void UnhookWallShell()
        {
            if (!s_WallShellHooked) return;
            Camera.onPreCull -= s_WallShellPreCull;
            Camera.onPostRender -= s_WallShellPostRender;
            s_WallShellHooked = false;
        }

        private static void TeardownWallCameras()
        {
            try { RestoreWallShell(); } catch { }
            try { UnhookWallShell(); } catch { }
            s_WallGroups.Clear();
            s_WallSlotGroup = null;
            s_WallVX.Clear(); s_WallVY.Clear(); s_WallVZ.Clear(); s_WallTextureCoordinate.Clear(); s_WallUVF.Clear();
            s_WallMemberOnScreen.Clear();
            s_WallCamerasActive = false;
        }
    }
}
