using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // The same frost and snow seen from outside the building (owner, 2026-10-13): the room's frost
        // pattern on the building's glass, read from the other side, and the same bank outside, both from
        // the window's own record. They stand in for the building's painted frost overlay and the copied
        // room slabs (OutsideInPortals.cs), which only knew cleaned or not.
        private const int COVER_OUTSIDE_FROST_SIZE = 256;

        // The bank stays this far behind the frame's outer face, so the frame and bars cover its ends.
        private const float OUTSIDE_BANK_BEHIND_FRAME = 0.004f;
        // The bars in front of the glass hide about this much of a pane's top.
        private const float OUTSIDE_BANK_UNDER_BAR = 0.04f;
        // A bar standing less than this in front of the frost is drawn over by it, so the frost is cut there.
        private const float OUTSIDE_SHALLOW_BAR = 0.01f;
        private const int OUTSIDE_BANKS_PER_FRAME = 1;

        // Built with the building's dressing, after its glass has been measured.
        private static void BuildOutsideCovers(SeamlessInteriorInstance instance)
        {
            long perf = PerfProbe.Begin();
            try { BuildOutsideCoversTimed(instance); } finally { PerfProbe.End(PerfProbe.Section.CoverBuild, perf); }
        }

        private static void BuildOutsideCoversTimed(SeamlessInteriorInstance instance)
        {
            DestroyOutsideCovers();
            if (!WindowCoverLayers || instance == null) return;
            var trace = PerfProbe.Trace.Start();
            // The shell is read only when a window has not been measured yet this session.
            Vector3[] shellWorld = null; int[] shellTriangles = null; bool shellRead = false;
            double measureMilliseconds = 0, frostMilliseconds = 0, bankMilliseconds = 0; long stageStartTimestamp;
            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count; apertureIndex++)
            {
                s_OutsideIn.Covers.Add(null);
                var pane = s_OutsideInApertures[apertureIndex];
                // Pretend panes keep theirs (FarmHouse's half windows were bare, 2026-10-14); the lighthouse
                // lantern's panes are unpaired since their eye must land in the room.
                if (!pane.Paired || IsLeftAloneAt(instance.Config.ExteriorShellPrefabName, apertureIndex)) continue;
                Vector4 glass = apertureIndex < s_OutsideInGlassRectangles.Count ? s_OutsideInGlassRectangles[apertureIndex]
                              : new Vector4(-pane.Width * 0.5f, pane.Width * 0.5f, -pane.Height * 0.5f, pane.Height * 0.5f);
                float width = glass.y - glass.x, height = glass.w - glass.z;
                if (width < 0.05f || height < 0.05f) continue;

                // Across runs the room's way (the building's right is the room's left), so the room's
                // frost pattern lands where it is seen from inside.
                var layer = new WindowCoverLayer { Opening = apertureIndex, Seed = apertureIndex, FrostSize = COVER_OUTSIDE_FROST_SIZE };
                Vector3 across = -pane.Right;
                Vector3 frostCenter = pane.Center + pane.Right * ((glass.x + glass.y) * 0.5f) + pane.Up * ((glass.z + glass.w) * 0.5f)
                                    + pane.Outward * (pane.Toward + OUTSIDE_IN_FROST_PROUD_OF_QUAD);
                stageStartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                if (!MakeCoverFrost(layer, "SeamlessInteriors_OutsideFrost_" + apertureIndex, frostCenter, across, pane.Up, pane.Outward,
                                    width, height, WINDOW_VIEW_FADE_RENDER_QUEUE + 10)) continue;
                frostMilliseconds += CoverElapsedMilliseconds(stageStartTimestamp); stageStartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

                string shapeKey = s_OutsideInInstanceId + ":" + apertureIndex + ":" + glass.x.ToString("F3") + "," + glass.y.ToString("F3") + "," + glass.z.ToString("F3") + "," + glass.w.ToString("F3");
                OutsideCoverShape shape;
                if (!s_OutsideCoverShapes.TryGetValue(shapeKey, out shape))
                {
                    if (!shellRead)
                    {
                        shellRead = true;
                        long modelStartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                        TryGetShellWorldMesh(instance, out shellWorld, out shellTriangles);
                        trace?.Add("model", CoverElapsedMilliseconds(modelStartTimestamp));
                    }
                    shape = MeasureOutsideCoverShape(apertureIndex, pane, glass, shellWorld, shellTriangles);
                    s_OutsideCoverShapes[shapeKey] = shape;
                }
                layer.BankDepth = shape.BankDepth; layer.BankReach = shape.BankReach;
                layer.BankTuck = 0f; layer.BankUnderBar = shape.BankUnderBar;
                layer.FrostMask = shape.FrostMask;
                layer.Panes = new List<float[]>();
                foreach (var paneRectangle in shape.Panes) layer.Panes.Add((float[])paneRectangle.Clone());
                layer.Center = pane.Center + pane.Outward * pane.Toward; layer.Right = across; layer.Up = pane.Up; layer.Outward = pane.Outward;
                // The quad is the glass's own rectangle here, so the cut is the fraction itself.
                if (CleansLowerThirdOnly(s_OutsideInInstanceId, apertureIndex)) layer.CleanTop = CLEAN_REACH_FRACTION;
                var opening = apertureIndex < s_OutsideIn.ApertureOpenings.Count ? s_OutsideIn.ApertureOpenings[apertureIndex] : default(InteriorWindowOpening);
                measureMilliseconds += CoverElapsedMilliseconds(stageStartTimestamp); stageStartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                MakeCoverBank(layer, CoverBankMaterial(opening), "SeamlessInteriors_OutsideSnow_" + apertureIndex);
                // Built one a frame from TickOutsideCovers: all at once they stalled the dressing.
                bankMilliseconds += CoverElapsedMilliseconds(stageStartTimestamp);
                StartCoverTables(layer, width / height);
                s_OutsideIn.Covers[apertureIndex] = layer;
            }
            if (trace != null)
            {
                trace.Add("measure", measureMilliseconds); trace.Add("frost", frostMilliseconds); trace.Add("snow", bankMilliseconds);
                trace.Log("PERF-COVER-OUTSIDE", s_OutsideInInstanceId, (shellRead ? (shellTriangles != null ? shellTriangles.Length / 3 : 0) + " triangles measured, " : "measurements were ready, ") + s_OutsideInApertures.Count + " windows");
            }
        }

        // What a building window's frame makes of the bank, measured once a session: the shell does not change,
        // and its dressing is made again each time the player comes near (14 to 20 ms a building, 2026-10-14).
        private sealed class OutsideCoverShape
        {
            public float BankDepth, BankReach, BankUnderBar;
            public float[] FrostMask;
            public List<float[]> Panes;
        }

        private static readonly Dictionary<string, OutsideCoverShape> s_OutsideCoverShapes = new Dictionary<string, OutsideCoverShape>();

        private static OutsideCoverShape MeasureOutsideCoverShape(int apertureIndex, ShellAperture pane, Vector4 glass, Vector3[] shellWorld, int[] shellTriangles)
        {
            var shape = new OutsideCoverShape { BankUnderBar = OUTSIDE_BANK_UNDER_BAR };

            // In front of the picture of the room, and behind the frame's outer face: the frame then
            // covers the bank's ends from any side. Further out, it stood past the frame and over the
            // middle bar (owner, 2026-10-13; Camp Office frames stand 3.1 cm out from the glass).
            int[] near = shellWorld != null ? TrianglesNearWindow(shellWorld, shellTriangles, pane, glass) : null;
            float relief;
            if (shellWorld == null || !TryMeasureWindowRelief(pane, glass, shellWorld, near, out relief)) relief = 0.03f;
            float room = Mathf.Max(relief - pane.Toward - 0.004f - OUTSIDE_BANK_BEHIND_FRAME, 0.006f);
            shape.BankDepth = room * 0.55f; shape.BankReach = room * 0.45f;

            // Trapper's bar is a single sheet of glass behind a bar 1 cm proud (2026-10-13): the frost
            // and the bank stood in front of it. They are cut at the bar instead of going behind it.
            float barLow = 0f, barHigh = 0f;
            bool bar = shellWorld != null && TryMeasureShellBar(pane, near, shellWorld, out barLow, out barHigh);
            bool shallowBar = bar && relief < pane.Toward + OUTSIDE_IN_FROST_PROUD_OF_QUAD + OUTSIDE_SHALLOW_BAR;
            if (shallowBar)
            {
                shape.BankUnderBar = 0f;
                shape.FrostMask = BarFrostMask(COVER_OUTSIDE_FROST_SIZE, glass, barLow, barHigh);
            }
            shape.Panes = ShellPanes(apertureIndex, pane, glass, bar, barLow, barHigh);
            if (shellWorld != null)
            {
                var posts = MeasureShellPosts(pane, glass, shellWorld, near);
                SplitPanesAtPosts(shape.Panes, posts);
                // The bank stays behind the posts' front, as it does behind the frame's.
                float front = PostFront(shellWorld, near, pane.Center, -pane.Right, pane.Outward, posts);
                float reaches = pane.Toward + 0.004f + shape.BankDepth + shape.BankReach, allowed = front - OUTSIDE_BANK_BEHIND_FRAME;
                if (front > 0f && reaches > allowed)
                {
                    float scale = Mathf.Max(allowed - pane.Toward - 0.004f, 0.004f) / (shape.BankDepth + shape.BankReach);
                    shape.BankDepth *= scale; shape.BankReach *= scale;
                }
            }
            return shape;
        }

        // The shell's triangles around one window, as a triangle list of its own. Every measure of a window
        // (frame depth, bar, posts) walked the whole shell, four or five times a window: 0.3 to 0.4 s at
        // Community Hall's dressing (2026-10-14). Plain float math; Vector3 calls cost a call into the game each.
        private const float COVER_NEAR_MARGIN = 0.3f, COVER_NEAR_DEPTH = 0.16f;
        private static readonly List<int> s_CoverNearTriangles = new List<int>();

        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]

        private static int[] TrianglesNearWindow(Vector3[] world, int[] triangles, ShellAperture pane, Vector4 glass)
        {
            s_CoverNearTriangles.Clear();
            Vector3 paneCenter = pane.Center, paneRight = pane.Right, paneUp = pane.Up, paneOutward = pane.Outward;
            float minimumAcross = glass.x - COVER_NEAR_MARGIN, maximumAcross = glass.y + COVER_NEAR_MARGIN;
            float minimumUp = glass.z - COVER_NEAR_MARGIN, maximumUp = glass.w + COVER_NEAR_MARGIN;
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                Vector3 firstPoint = world[triangles[triangleStart]], secondPoint = world[triangles[triangleStart + 1]], thirdPoint = world[triangles[triangleStart + 2]];
                float middleOffsetX = (firstPoint.x + secondPoint.x + thirdPoint.x) / 3f - paneCenter.x, middleOffsetY = (firstPoint.y + secondPoint.y + thirdPoint.y) / 3f - paneCenter.y, middleOffsetZ = (firstPoint.z + secondPoint.z + thirdPoint.z) / 3f - paneCenter.z;
                float across = middleOffsetX * paneRight.x + middleOffsetY * paneRight.y + middleOffsetZ * paneRight.z;
                if (across < minimumAcross || across > maximumAcross) continue;
                float up = middleOffsetX * paneUp.x + middleOffsetY * paneUp.y + middleOffsetZ * paneUp.z;
                if (up < minimumUp || up > maximumUp) continue;
                float outward = middleOffsetX * paneOutward.x + middleOffsetY * paneOutward.y + middleOffsetZ * paneOutward.z;
                if (outward > COVER_NEAR_DEPTH || outward < -COVER_NEAR_DEPTH) continue;
                s_CoverNearTriangles.Add(triangles[triangleStart]); s_CoverNearTriangles.Add(triangles[triangleStart + 1]); s_CoverNearTriangles.Add(triangles[triangleStart + 2]);
            }
            return s_CoverNearTriangles.ToArray();
        }

        private static double CoverElapsedMilliseconds(long start) { return (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }

        // The building's own panes: the rectangles of its glass triangles (the frost overlay was cut from
        // them), in the cover's across. The room's panes laid onto the building put the middle bar on the
        // wrong side on half the Camp Office's windows.
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static List<float[]> ShellPanes(int aperture, ShellAperture pane, Vector4 glass, bool bar, float barLow, float barHigh)
        {
            var panes = new List<float[]>();
            var overlay = aperture < s_OutsideInFrostOverlays.Count ? s_OutsideInFrostOverlays[aperture] : null;
            var filter = overlay != null ? overlay.GetComponent<MeshFilter>() : null;
            var mesh = filter != null ? filter.sharedMesh : null;
            if (mesh != null)
            {
                var vertices = mesh.vertices;
                for (int deepIndex = 0; deepIndex + 2 < vertices.Length; deepIndex += 3)
                {
                    float minimumRight = float.MaxValue, maximumRight = float.MinValue, minimumUp = float.MaxValue, maximumUp = float.MinValue;
                    for (int innerIndex = 0; innerIndex < 3; innerIndex++)
                    {
                        var cornerOffset = vertices[deepIndex + innerIndex] - pane.Center;
                        float rightCoordinate = -Vector3.Dot(cornerOffset, pane.Right), upCoordinate = Vector3.Dot(cornerOffset, pane.Up);
                        minimumRight = Mathf.Min(minimumRight, rightCoordinate); maximumRight = Mathf.Max(maximumRight, rightCoordinate); minimumUp = Mathf.Min(minimumUp, upCoordinate); maximumUp = Mathf.Max(maximumUp, upCoordinate);
                    }
                    if (maximumUp - minimumUp < 0.05f || maximumRight - minimumRight < 0.05f) continue;
                    bool seen = false;
                    foreach (var knownPane in panes)
                        if (Mathf.Abs(knownPane[0] - minimumRight) < 0.01f && Mathf.Abs(knownPane[1] - maximumRight) < 0.01f && Mathf.Abs(knownPane[2] - minimumUp) < 0.01f && Mathf.Abs(knownPane[3] - maximumUp) < 0.01f) { seen = true; break; }
                    if (!seen) panes.Add(new[] { minimumRight, maximumRight, minimumUp, maximumUp, 0f });
                }
            }
            if (panes.Count == 0) panes.Add(new[] { -glass.y, -glass.x, glass.z, glass.w, 0f });
            MergeTouchingPanes(panes);
            if (bar) SplitPanesAtBar(panes, barLow, barHigh);
            MarkBarsAbove(panes);
            return panes;
        }

        // The shell's upright posts across one window, as spans in the cover's across (-Right): the side faces
        // that run most of the glass's height inside its width. Thompson's Store's long window is one sheet
        // of glass behind a post, and the bank stood in front of the post's lower half (2026-10-13).
        private static List<Vector2> MeasureShellPosts(ShellAperture pane, Vector4 glass, Vector3[] world, int[] triangles)
        {
            var sides = new List<float>();
            CollectPostSides(world, triangles, pane.Center, -pane.Right, pane.Up, pane.Outward, -glass.y, -glass.x, glass.z, glass.w, sides);
            return ClusterPosts(sides);
        }

        // The frost texture's rows behind the bar, left out (row 0 is the glass's bottom).
        [System.Runtime.CompilerServices.MethodImpl(CoverOptimised)]
        private static float[] BarFrostMask(int size, Vector4 glass, float barLow, float barHigh)
        {
            var mask = new float[size * size];
            float height = glass.w - glass.z;
            for (int rowIndex = 0; rowIndex < size; rowIndex++)
            {
                float up = glass.z + (rowIndex + 0.5f) / size * height;
                float maskValue = up > barLow && up < barHigh ? 0f : 1f;
                for (int columnIndex = 0; columnIndex < size; columnIndex++) mask[rowIndex * size + columnIndex] = maskValue;
            }
            return mask;
        }

        // Whether this window's frost is drawn by the cover rather than the old overlay.
        private static bool OutsideCoverShown(int aperture)
        {
            return aperture < s_OutsideIn.Covers.Count && s_OutsideIn.Covers[aperture] != null && s_OutsideIn.Covers[aperture].Shown;
        }

        // Whether the building's old frost overlay (frost true) or copied drift shows. The bank is made
        // with the dressing and needs no tables, so its window never shows the old drift. The frost waits
        // for its tables; until then the old overlay shows by the record, not by "cleaned": a window
        // cleaned from inside keeps its snow and may be frosting again (owner, 2026-10-13).
        private static bool OutsideOldDressingShows(int aperture, bool frost)
        {
            // Asked every time: asking is what lets a cleaned window frost over again (WindowFrostState.cs).
            bool cleaned = IsWindowCleaned(s_OutsideInInstanceId, aperture);
            var layer = WindowCoverLayers && aperture < s_OutsideIn.Covers.Count ? s_OutsideIn.Covers[aperture] : null;
            if (frost && layer != null && layer.CleanTop < 1f && layer.Shown) return false;
            // Build-up off: the game's frost and drift until cleaned; a cleaned pane shows the clean glass layer.
            if (!WindowCoverBuildUp) return !cleaned || (frost && (layer == null || !layer.Shown || layer.FrostShown != 0f));
            if (layer == null) return !cleaned;
            if (!frost) return layer.BankGameObject == null && !cleaned;
            if (layer.Shown && layer.FrostShown >= 0f) return false;
            float frostCover, snowCover;
            GetWindowCover(s_OutsideInInstanceId, aperture, false, out frostCover, out snowCover);
            return frostCover >= 0.5f;
        }

        // The bank follows the record right away. A bank is a few milliseconds; held to two updates a
        // second with the frost, the last window's snow came eight seconds after the building was dressed.
        private static void FollowOutsideBank(WindowCoverLayer layer, int aperture)
        {
            if (layer.BankGameObject == null) return;
            float frost, snow;
            GetWindowCover(s_OutsideInInstanceId, aperture, false, out frost, out snow);
            float bankSnow = InsideOutShowSnowSlab ? snow : 0f;
            if (layer.SnowShown < 0f || Mathf.Abs(bankSnow - layer.SnowShown) >= COVER_SNOW_STEP || (bankSnow == 0f) != (layer.SnowShown == 0f))
                BuildCoverBank(layer, bankSnow);
            bool show = layer.SnowShown > 0f;
            if (layer.BankGameObject.activeSelf != show) layer.BankGameObject.SetActive(show);
        }

        // From UpdateOutsideInDressing, for the building bound now. The frost shows where the old overlay
        // did (with the view drawn behind it); the bank is outside geometry and shows whenever it has snow.
        private static void TickOutsideCovers(bool live)
        {
            long perf = PerfProbe.Begin();
            try { TickOutsideCoversTimed(live); } finally { PerfProbe.End(PerfProbe.Section.CoverOutside, perf); }
        }

        private static void TickOutsideCoversTimed(bool live)
        {
            var covers = s_OutsideIn.Covers;
            if (covers.Count == 0) return;
            PumpCoverFills(covers);

            // Banks not built yet: one a frame, every frame, so the snow is up a few frames after dressing.
            int banks = 0;
            for (int apertureIndex = 0; apertureIndex < covers.Count && banks < OUTSIDE_BANKS_PER_FRAME; apertureIndex++)
            {
                var layer = covers[apertureIndex];
                if (layer == null || layer.BankGameObject == null || layer.SnowShown >= 0f) continue;
                FollowOutsideBank(layer, apertureIndex);
                banks++;
            }

            bool force = false;
            for (int apertureIndex = 0; apertureIndex < covers.Count; apertureIndex++)
            {
                var layer = covers[apertureIndex];
                if (layer == null || layer.Shown || !layer.Ready) continue;
                if (layer.Error != null)
                {
                    ModLogger.Warning($"[OUTSIDE-COVER] {s_OutsideInInstanceId} window {apertureIndex}: {layer.Error}");
                    DestroyCoverLayer(layer);
                    covers[apertureIndex] = null;
                    continue;
                }
                layer.Shown = true;
                force = true;
            }

            float real = Time.realtimeSinceStartup;
            if (!force && !s_CoverDirty && real < s_OutsideIn.CoversNextTick && live == s_OutsideIn.CoversLive) return;
            // Cleared here too: left set, this ran every frame and restarted a refrosting window's fill each time.
            s_CoverDirty = false;
            s_OutsideIn.CoversNextTick = real + 1f;
            s_OutsideIn.CoversLive = live;

            Color light = CoverSnowLight();
            int fills = 0, firstFills = 0;
            for (int apertureIndex = 0; apertureIndex < covers.Count; apertureIndex++)
            {
                var layer = covers[apertureIndex];
                if (layer == null) continue;
                if (layer.SnowShown >= 0f) FollowOutsideBank(layer, apertureIndex);
                if (!layer.Shown) continue;
                float frost, snow;
                GetWindowCover(s_OutsideInInstanceId, apertureIndex, false, out frost, out snow);
                // One first fill a frame (eight at once stalled the frame); a change at most two a tick.
                bool fresh = layer.FrostShown < 0f;
                if (fresh && firstFills >= 1) { s_OutsideIn.CoversNextTick = 0f; continue; }
                if (fresh || (fills < 2 && (Mathf.Abs(frost - layer.FrostShown) >= COVER_FROST_STEP || (frost == 0f) != (layer.FrostShown == 0f))))
                {
                    FillCoverFrost(layer, frost);
                    if (fresh) firstFills++; else fills++;
                }
                if (layer.FrostMaterial.color != light) layer.FrostMaterial.color = light;
                // With build-up off the old overlay carries the frost, but only where the building's own glass
                // sheet has a pane for it. The hangar's sheet covers 1 of its 42 windows, so the other 41 looked
                // clear from outside while frosted inside (owner, 2026-10-23). Those wear the cover's frost.
                bool showFrost = live && OutsideInFrostedPane && layer.FrostShown >= 0f
                                 && (WindowCoverBuildUp || layer.FrostShown == 0f || !HasOldOutsideFrost(apertureIndex));
                if (layer.FrostGameObject.activeSelf != showFrost) layer.FrostGameObject.SetActive(showFrost);
            }
        }

        // A window cleaned only part way up never uses the old overlay, which is all frost or none.
        private static bool HasOldOutsideFrost(int aperture)
        {
            if (aperture < s_OutsideIn.Covers.Count && s_OutsideIn.Covers[aperture] != null && s_OutsideIn.Covers[aperture].CleanTop < 1f) return false;
            return aperture < s_OutsideInFrostOverlays.Count && s_OutsideInFrostOverlays[aperture] != null;
        }

        private static void DestroyOutsideCovers()
        {
            foreach (var layer in s_OutsideIn.Covers) DestroyCoverLayer(layer);
            s_OutsideIn.Covers.Clear();
        }
    }
}
