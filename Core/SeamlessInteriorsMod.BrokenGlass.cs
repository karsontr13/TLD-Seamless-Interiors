using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Broken parts of room windows, by building: a sliding sash's pane and the fixed pane above it break apart.
        // A broken window lets the outdoor air in like an open one; its frost stays on the shards, its snow falls away.
        private static readonly Dictionary<string, Dictionary<int, int>> s_RoomWindowBrokenParts = new Dictionary<string, Dictionary<int, int>>();

        // The fixed glass (the whole pane of a window without a sliding sash) and the sliding sash's pane.
        public const int BROKEN_PART_FIXED = 1;
        public const int BROKEN_PART_SASH = 2;
        public const int BROKEN_PART_BOTH = BROKEN_PART_FIXED | BROKEN_PART_SASH;

        // A line this close to running along the glass is not taken as crossing it.
        private const float BROKEN_PANE_MINIMUM_FACING = 0.05f;

        public static int BrokenPartsOf(string instanceId, int roomWindow)
        {
            if (instanceId == null || roomWindow < 0) return 0;
            EnsureWindowStateLoaded(instanceId);
            Dictionary<int, int> windows;
            int parts;
            return s_RoomWindowBrokenParts.TryGetValue(instanceId, out windows) && windows.TryGetValue(roomWindow, out parts) ? parts : 0;
        }

        public static bool IsRoomWindowBroken(string instanceId, int roomWindow) { return BrokenPartsOf(instanceId, roomWindow) != 0; }

        public static void SetRoomWindowBrokenParts(string instanceId, int roomWindow, int parts)
        {
            if (instanceId == null || roomWindow < 0) return;
            EnsureWindowStateLoaded(instanceId);
            Dictionary<int, int> windows;
            if (!s_RoomWindowBrokenParts.TryGetValue(instanceId, out windows)) { windows = new Dictionary<int, int>(); s_RoomWindowBrokenParts[instanceId] = windows; }
            if (parts != 0) windows[roomWindow] = parts; else windows.Remove(roomWindow);
            MarkWindowCoverDirty();
        }

        // A window of the room the player is in.
        private static bool IsPaneBroken(int openingIndex) { return IsRoomWindowBroken(s_WindowPortalInstanceId, openingIndex); }

        // A window of the building seen from outside, through the room window it is paired with.
        private static int RoomWindowOfAperture(int aperture)
        {
            return aperture >= 0 && aperture < s_OutsideIn.ApertureRoomWindow.Count ? s_OutsideIn.ApertureRoomWindow[aperture] : -1;
        }

        private static bool IsApertureBroken(int aperture) { return IsRoomWindowBroken(s_OutsideInInstanceId, RoomWindowOfAperture(aperture)); }

        // Breaks parts of a window of the room the player is in; a window without a sliding sash breaks whole.
        public static void BreakRoomWindow(int openingIndex, int parts)
        {
            if (openingIndex < 0 || openingIndex >= s_WindowPortalOpenings.Count || parts == 0) return;
            GlassSplit split;
            if (!TryGlassSplit(s_WindowPortalInstanceId, openingIndex, out split)) parts = BROKEN_PART_BOTH;
            parts |= BrokenPartsOf(s_WindowPortalInstanceId, openingIndex);
            SetRoomWindowBrokenParts(s_WindowPortalInstanceId, openingIndex, parts);
            // The snow on it falls with the glass, so new glass starts clear of it.
            int window = openingIndex < s_WindowPortalSpot.Count ? s_WindowPortalSpot[openingIndex] : -1;
            if (window >= 0) ClearWindowSnow(s_WindowPortalInstanceId, window, false);
            else ClearWindowSnow(s_WindowPortalInstanceId, openingIndex, true);
            ModLogger.Info($"[BROKEN-GLASS] {s_WindowPortalInstanceId}: window {openingIndex} broken, parts {parts}.");
        }

        public static void BreakRoomWindow(int openingIndex) { BreakRoomWindow(openingIndex, BROKEN_PART_BOTH); }

        // Puts all the glass of a window of the room the player is in back.
        public static void MendRoomWindow(int openingIndex)
        {
            if (openingIndex < 0 || openingIndex >= s_WindowPortalOpenings.Count) return;
            SetRoomWindowBrokenParts(s_WindowPortalInstanceId, openingIndex, 0);
            ModLogger.Info($"[BROKEN-GLASS] {s_WindowPortalInstanceId}: window {openingIndex} mended.");
        }

        // The glass size of a window, where its view was widened past it.
        private static float GlassWidthOf(InteriorWindowOpening opening) { return opening.GlassWidth > 0f ? opening.GlassWidth : opening.Width; }
        private static float GlassHeightOf(InteriorWindowOpening opening) { return opening.GlassHeight > 0f ? opening.GlassHeight : opening.Height; }

        // Where a sliding sash's pane meets the fixed pane: along the sash's slide, metres from the glass centre.
        private struct GlassSplit
        {
            public Vector3 SashUp;
            public float Seam;
        }

        private static readonly Dictionary<string, Dictionary<int, GlassSplit>> s_GlassSplits = new Dictionary<string, Dictionary<int, GlassSplit>>();

        // From the window's sliding sash when one is built, else as last seen this session; false for a window without one.
        private static bool TryGlassSplit(string instanceId, int roomWindow, out GlassSplit split)
        {
            split = default(GlassSplit);
            if (instanceId == null || roomWindow < 0) return false;
            WindowSash found = null;
            if (instanceId == s_WindowPortalInstanceId)
                foreach (var sash in s_WindowSashes) if (sash.Opening == roomWindow && IsSlidingSash(sash)) { found = sash; break; }
            if (found == null)
                foreach (var held in s_OutsideSashes)
                    if (held.InstanceId == instanceId && held.RoomWindow == roomWindow && held.Sash != null && IsSlidingSash(held.Sash)) { found = held.Sash; break; }

            Dictionary<int, GlassSplit> windows;
            if (found != null)
            {
                split.SashUp = found.Up;
                split.Seam = found.Seam;
                if (!s_GlassSplits.TryGetValue(instanceId, out windows)) { windows = new Dictionary<int, GlassSplit>(); s_GlassSplits[instanceId] = windows; }
                windows[roomWindow] = split;
                return true;
            }
            return s_GlassSplits.TryGetValue(instanceId, out windows) && windows.TryGetValue(roomWindow, out split);
        }

        private static bool IsSlidingSash(WindowSash sash)
        {
            return (sash.HingedPanes == null || sash.HingedPanes.Count == 0) && !sash.SharedGlass && sash.StateId < 0;
        }

        // A broken part's extent along the sash's slide, from the glass centre.
        private static void BrokenPartRange(int part, GlassSplit split, float halfExtent, out float from, out float to)
        {
            float seam = Mathf.Clamp(split.Seam, -halfExtent, halfExtent);
            if (part == BROKEN_PART_SASH) { from = -halfExtent; to = seam; }
            else { from = seam; to = halfExtent; }
        }

        // The broken glass of a room window as climb gaps in the window's across and up, joined under stateKey with its open sash's gap.
        private static void AddBrokenPartGaps(string instanceId, int roomWindow, InteriorWindowOpening opening, int stateKey)
        {
            int parts = BrokenPartsOf(instanceId, roomWindow);
            if (parts == 0) return;
            float halfWidth = GlassWidthOf(opening) * 0.5f, halfHeight = GlassHeightOf(opening) * 0.5f;
            GlassSplit split;
            if (parts == BROKEN_PART_BOTH || !TryGlassSplit(instanceId, roomWindow, out split))
            {
                JoinClimbGap(stateKey, -halfWidth, halfWidth, -halfHeight, halfHeight);
                return;
            }
            Vector3 across = ClimbAcross(opening.Up, opening.Outward);
            float alongUp = Vector3.Dot(split.SashUp, opening.Up), alongAcross = Vector3.Dot(split.SashUp, across);
            bool vertical = Mathf.Abs(alongUp) >= Mathf.Abs(alongAcross);
            float from, to;
            BrokenPartRange(parts, split, vertical ? halfHeight : halfWidth, out from, out to);
            if ((vertical ? alongUp : alongAcross) < 0f) { float swapped = from; from = -to; to = -swapped; }
            if (vertical) JoinClimbGap(stateKey, -halfWidth, halfWidth, from, to);
            else JoinClimbGap(stateKey, from, to, -halfHeight, halfHeight);
        }

        // Whether a point on a room window's glass plane lies on its broken glass; the sash's part moves as far as the sash is raised.
        private static bool IsOnBrokenGlass(int openingIndex, InteriorWindowOpening opening, Vector3 fromGlass)
        {
            int parts = BrokenPartsOf(s_WindowPortalInstanceId, openingIndex);
            if (parts == 0) return false;
            float halfWidth = GlassWidthOf(opening) * 0.5f, halfHeight = GlassHeightOf(opening) * 0.5f;
            if (System.Math.Abs(NoGarbageMath.Dot(fromGlass, opening.Right)) > halfWidth || System.Math.Abs(NoGarbageMath.Dot(fromGlass, opening.Up)) > halfHeight) return false;
            GlassSplit split;
            if (parts == BROKEN_PART_BOTH || !TryGlassSplit(s_WindowPortalInstanceId, openingIndex, out split)) return true;
            bool vertical = System.Math.Abs(NoGarbageMath.Dot(split.SashUp, opening.Up)) >= System.Math.Abs(NoGarbageMath.Dot(split.SashUp, opening.Right));
            float from, to;
            BrokenPartRange(parts, split, vertical ? halfHeight : halfWidth, out from, out to);
            if (parts == BROKEN_PART_SASH)
            {
                WindowSash sash = SashOf(openingIndex);
                if (sash != null && sash.Shown > 0f) { from += sash.Slide * sash.Shown; to += sash.Slide * sash.Shown; }
            }
            float along = NoGarbageMath.Dot(fromGlass, split.SashUp);
            return along >= from && along <= to;
        }

        // The nearest broken glass this line crosses going out, within maximumDistance and nearer than hitDistance; -1 for none.
        private static int FindBrokenPaneCrossing(Vector3 from, Vector3 direction, float maximumDistance, ref float hitDistance, ref Vector3 hit)
        {
            // Per projectile per frame: Unity's math leaves garbage (NoGarbageMath.cs).
            int best = -1;
            for (int index = 0; index < s_WindowPortalOpenings.Count && index < s_WindowPortalDelta.Count; index++)
            {
                if (!IsPaneBroken(index)) continue;
                var opening = s_WindowPortalOpenings[index];
                float facing = NoGarbageMath.Dot(direction, opening.Outward);
                if (facing < BROKEN_PANE_MINIMUM_FACING) continue;
                float distanceAlongRay = NoGarbageMath.Dot(NoGarbageMath.Sub(opening.GlassCenter, from), opening.Outward) / facing;
                if (distanceAlongRay <= 0f || distanceAlongRay >= hitDistance || distanceAlongRay > maximumDistance) continue;
                Vector3 crossingPoint = NoGarbageMath.AddScaled(from, direction, distanceAlongRay);
                if (!IsOnBrokenGlass(index, opening, NoGarbageMath.Sub(crossingPoint, opening.GlassCenter))) continue;
                best = index; hitDistance = distanceAlongRay; hit = crossingPoint;
            }
            return best;
        }

        private static bool AnyPaneBroken()
        {
            if (s_WindowPortalInstanceId == null) return false;
            EnsureWindowStateLoaded(s_WindowPortalInstanceId);
            Dictionary<int, int> broken;
            return s_RoomWindowBrokenParts.TryGetValue(s_WindowPortalInstanceId, out broken) && broken.Count > 0;
        }

        // Whether the opening's glass is the whole building's (the hall), which stays solid.
        private static bool HasSharedGlass(int openingIndex)
        {
            foreach (var sash in s_WindowSashes) if (sash.Opening == openingIndex && sash.SharedGlass) return true;
            return false;
        }

        // ---- The look: the window's own glass layer with jagged holes punched in its texture, a bright rim and cracks. ----

        // Points round a hole's edge, besides its four corners.
        private const int BROKEN_GLASS_EDGE_POINTS_FEWEST = 16;
        private const int BROKEN_GLASS_EDGE_POINTS_MOST = 24;
        // How far a point may drift from its even spacing, as a share of that spacing.
        private const float BROKEN_GLASS_ANGLE_JITTER = 0.8f;
        // The glass left from the frame toward the middle, as a share of the way: a few long shards, the rest short.
        private const float BROKEN_GLASS_LONG_SHARD_CHANCE = 0.3f;
        private const float BROKEN_GLASS_SHARD_SHORTEST = 0.25f;
        private const float BROKEN_GLASS_SHARD_LONGEST = 0.6f;
        private const float BROKEN_GLASS_NOTCH_SHORTEST = 0.03f;
        private const float BROKEN_GLASS_NOTCH_LONGEST = 0.18f;
        // How far the hole's middle may sit off the pane's, as a share of the pane.
        private const float BROKEN_GLASS_CENTRE_DRIFT = 0.12f;
        // The bright edge where the glass broke, in texture pixels, and how white it is.
        private const float BROKEN_GLASS_RIM_PIXELS = 2.5f;
        private const float BROKEN_GLASS_RIM_WHITE = 0.85f;
        // Cracks running from the hole into the glass left standing.
        private const int BROKEN_GLASS_CRACKS_FEWEST = 4;
        private const int BROKEN_GLASS_CRACKS_MOST = 8;
        private const int BROKEN_GLASS_CRACK_BENDS = 3;
        private const float BROKEN_GLASS_CRACK_BEND_RADIANS = 0.35f;
        private const float BROKEN_GLASS_CRACK_SHORTEST_SHARE = 0.5f;
        private const float BROKEN_GLASS_CRACK_WHITE = 0.7f;
        private const float BROKEN_GLASS_CRACK_SIDE_WHITE = 0.3f;
        // Masks kept for windows seen again; dropped all at once past this many.
        private const int BROKEN_GLASS_MASKS_KEPT = 24;
        private const int BROKEN_GLASS_SEED_PRIME = 7919;
        private static readonly float FULL_TURN = Mathf.PI * 2f;

        // A pixel's colour and opacity where it is white: the bright edge and the cracks.
        private const float BROKEN_GLASS_WHITE_RED = 0.93f, BROKEN_GLASS_WHITE_GREEN = 0.96f, BROKEN_GLASS_WHITE_BLUE = 1f;
        private const float BROKEN_GLASS_WHITE_ALPHA = 0.9f;

        private sealed class BrokenGlassMask
        {
            public float[] Opacity;   // 0 in a hole, 1 on glass
            public float[] White;     // how far a pixel turns white
        }

        private static readonly Dictionary<string, BrokenGlassMask> s_BrokenGlassMasks = new Dictionary<string, BrokenGlassMask>();

        // Brings a cover layer to its window's broken parts, filling its texture again when they change.
        private static void FollowCoverBroken(WindowCoverLayer layer, string instanceId, int roomWindow, InteriorWindowOpening opening, float frost)
        {
            if (layer == null || layer.Tables == null) return;
            int parts = BrokenPartsOf(instanceId, roomWindow);
            if (layer.BrokenParts == parts) return;
            layer.BrokenParts = parts;
            layer.BrokenMask = parts != 0 ? BrokenMaskFor(layer, instanceId, roomWindow, opening, parts) : null;
            layer.FillTarget = frost;
            layer.FillNext = 0;
        }

        private static BrokenGlassMask BrokenMaskFor(WindowCoverLayer layer, string instanceId, int roomWindow, InteriorWindowOpening opening, int parts)
        {
            // The parts' rectangles in the texture, each holding its own hole; -1 for one hole over the whole pane.
            float splitShare = -1f;
            bool splitAcross = false, sashLow = true;
            GlassSplit split;
            if (TryGlassSplit(instanceId, roomWindow, out split))
            {
                float alongUp = Vector3.Dot(split.SashUp, layer.TextureUp), alongRight = Vector3.Dot(split.SashUp, layer.TextureRight);
                splitAcross = Mathf.Abs(alongRight) > Mathf.Abs(alongUp);
                float halfExtent = (splitAcross ? GlassWidthOf(opening) : GlassHeightOf(opening)) * 0.5f;
                splitShare = Mathf.Clamp01((split.Seam + halfExtent) / Mathf.Max(halfExtent * 2f, 0.01f));
                if ((splitAcross ? alongRight : alongUp) < 0f) { splitShare = 1f - splitShare; sashLow = false; }
            }
            // A sash's pane broken before its sash was seen this session: taken as the lower half.
            else if (parts != BROKEN_PART_BOTH) splitShare = 0.5f;

            string key = layer.FrostSize + ":" + layer.Seed + ":" + layer.Aspect.ToString("F3") + ":" + parts + ":" + splitShare.ToString("F3") + ":" + splitAcross + ":" + sashLow;
            BrokenGlassMask mask;
            if (s_BrokenGlassMasks.TryGetValue(key, out mask)) return mask;
            if (s_BrokenGlassMasks.Count >= BROKEN_GLASS_MASKS_KEPT) s_BrokenGlassMasks.Clear();

            int size = layer.FrostSize;
            mask = new BrokenGlassMask { Opacity = new float[size * size], White = new float[size * size] };
            for (int index = 0; index < mask.Opacity.Length; index++) mask.Opacity[index] = 1f;
            var random = new System.Random(layer.Seed * BROKEN_GLASS_SEED_PRIME + parts);
            if (splitShare < 0f) PunchBrokenHole(mask, size, layer.Aspect, 0f, 1f, 0f, 1f, random);
            else
            {
                for (int part = BROKEN_PART_FIXED; part <= BROKEN_PART_SASH; part <<= 1)
                {
                    if ((parts & part) == 0) continue;
                    bool low = (part == BROKEN_PART_SASH) == sashLow;
                    float start = low ? 0f : splitShare, end = low ? splitShare : 1f;
                    if (splitAcross) PunchBrokenHole(mask, size, layer.Aspect, start, end, 0f, 1f, random);
                    else PunchBrokenHole(mask, size, layer.Aspect, 0f, 1f, start, end, random);
                }
            }
            s_BrokenGlassMasks[key] = mask;
            return mask;
        }

        // One jagged hole in the texture rectangle [left, right] x [bottom, top], rows from the bottom; across runs aspect times up.
        private static void PunchBrokenHole(BrokenGlassMask mask, int size, float aspect, float left, float right, float bottom, float top, System.Random random)
        {
            float minimumX = left * aspect, maximumX = right * aspect, minimumY = bottom, maximumY = top;
            float centreX = (minimumX + maximumX) * 0.5f + (float)(random.NextDouble() * 2.0 - 1.0) * BROKEN_GLASS_CENTRE_DRIFT * (maximumX - minimumX);
            float centreY = (minimumY + maximumY) * 0.5f + (float)(random.NextDouble() * 2.0 - 1.0) * BROKEN_GLASS_CENTRE_DRIFT * (maximumY - minimumY);

            int pointCount = random.Next(BROKEN_GLASS_EDGE_POINTS_FEWEST, BROKEN_GLASS_EDGE_POINTS_MOST + 1);
            var angles = new List<float>(pointCount + 4);
            float spacing = FULL_TURN / pointCount;
            for (int index = 0; index < pointCount; index++) angles.Add(spacing * (index + (float)random.NextDouble() * BROKEN_GLASS_ANGLE_JITTER));
            angles.Add(NormalisedAngle(Mathf.Atan2(maximumY - centreY, maximumX - centreX)));
            angles.Add(NormalisedAngle(Mathf.Atan2(maximumY - centreY, minimumX - centreX)));
            angles.Add(NormalisedAngle(Mathf.Atan2(minimumY - centreY, minimumX - centreX)));
            angles.Add(NormalisedAngle(Mathf.Atan2(minimumY - centreY, maximumX - centreX)));
            angles.Sort();

            int count = angles.Count;
            var edgeX = new float[count];
            var edgeY = new float[count];
            var borderReach = new float[count];
            for (int index = 0; index < count; index++)
            {
                float cosine = Mathf.Cos(angles[index]), sine = Mathf.Sin(angles[index]);
                float toBorder = DistanceToBorder(centreX, centreY, cosine, sine, minimumX, maximumX, minimumY, maximumY);
                bool longShard = random.NextDouble() < BROKEN_GLASS_LONG_SHARD_CHANCE;
                float shortest = longShard ? BROKEN_GLASS_SHARD_SHORTEST : BROKEN_GLASS_NOTCH_SHORTEST;
                float longest = longShard ? BROKEN_GLASS_SHARD_LONGEST : BROKEN_GLASS_NOTCH_LONGEST;
                float reach = toBorder * (1f - (shortest + (float)random.NextDouble() * (longest - shortest)));
                edgeX[index] = centreX + cosine * reach;
                edgeY[index] = centreY + sine * reach;
                borderReach[index] = toBorder;
            }

            float pixel = 1f / size;
            int firstColumn = Mathf.Clamp(Mathf.FloorToInt(left * size), 0, size), lastColumn = Mathf.Clamp(Mathf.CeilToInt(right * size), 0, size);
            int firstRow = Mathf.Clamp(Mathf.FloorToInt(bottom * size), 0, size), lastRow = Mathf.Clamp(Mathf.CeilToInt(top * size), 0, size);
            for (int row = firstRow; row < lastRow; row++)
            {
                float y = (row + 0.5f) * pixel - centreY;
                for (int column = firstColumn; column < lastColumn; column++)
                {
                    float x = (column + 0.5f) * pixel * aspect - centreX;
                    float distance = Mathf.Sqrt(x * x + y * y);
                    float angle = NormalisedAngle(Mathf.Atan2(y, x));
                    if (angle < angles[0]) angle += FULL_TURN;
                    // The edge segment this pixel's ray from the middle crosses.
                    int low = 0, high = count - 1;
                    while (low < high) { int middle = (low + high + 1) >> 1; if (angles[middle] <= angle) low = middle; else high = middle - 1; }
                    int next = (low + 1) % count;
                    float startX = edgeX[low] - centreX, startY = edgeY[low] - centreY;
                    float segmentX = edgeX[next] - edgeX[low], segmentY = edgeY[next] - edgeY[low];
                    float directionX = distance > 0f ? x / distance : 1f, directionY = distance > 0f ? y / distance : 0f;
                    float denominator = directionX * segmentY - directionY * segmentX;
                    float edgeDistance = System.Math.Abs(denominator) > 0.000001f ? (startX * segmentY - startY * segmentX) / denominator : Mathf.Sqrt(startX * startX + startY * startY);
                    float pixelsPastEdge = (distance - edgeDistance) / pixel;
                    int index = row * size + column;
                    mask.Opacity[index] = Mathf.Min(mask.Opacity[index], Mathf.Clamp01(pixelsPastEdge + 0.5f));
                    if (pixelsPastEdge > -0.5f && pixelsPastEdge < BROKEN_GLASS_RIM_PIXELS)
                        mask.White[index] = Mathf.Max(mask.White[index], BROKEN_GLASS_RIM_WHITE * (1f - Mathf.Clamp01(pixelsPastEdge / BROKEN_GLASS_RIM_PIXELS)));
                }
            }

            // Cracks from points on the hole's edge out toward the frame, bending a little on the way.
            int crackCount = random.Next(BROKEN_GLASS_CRACKS_FEWEST, BROKEN_GLASS_CRACKS_MOST + 1);
            for (int crack = 0; crack < crackCount; crack++)
            {
                int point = random.Next(count);
                float x = edgeX[point], y = edgeY[point];
                float heading = angles[point];
                float remaining = borderReach[point] - Mathf.Sqrt((x - centreX) * (x - centreX) + (y - centreY) * (y - centreY));
                float length = remaining * (BROKEN_GLASS_CRACK_SHORTEST_SHARE + (float)random.NextDouble() * (1f - BROKEN_GLASS_CRACK_SHORTEST_SHARE));
                for (int bend = 0; bend < BROKEN_GLASS_CRACK_BENDS; bend++)
                {
                    heading += (float)(random.NextDouble() * 2.0 - 1.0) * BROKEN_GLASS_CRACK_BEND_RADIANS;
                    float step = length / BROKEN_GLASS_CRACK_BENDS;
                    float endX = Mathf.Clamp(x + Mathf.Cos(heading) * step, minimumX, maximumX), endY = Mathf.Clamp(y + Mathf.Sin(heading) * step, minimumY, maximumY);
                    DrawCrack(mask, size, aspect, x, y, endX, endY);
                    x = endX; y = endY;
                }
            }
        }

        private static void DrawCrack(BrokenGlassMask mask, int size, float aspect, float startX, float startY, float endX, float endY)
        {
            float startColumn = startX / aspect * size, startRow = startY * size, endColumn = endX / aspect * size, endRow = endY * size;
            int steps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Mathf.Abs(endColumn - startColumn), Mathf.Abs(endRow - startRow)) * 2f));
            for (int step = 0; step <= steps; step++)
            {
                float share = (float)step / steps;
                int column = Mathf.FloorToInt(startColumn + (endColumn - startColumn) * share), row = Mathf.FloorToInt(startRow + (endRow - startRow) * share);
                WhitenPixel(mask, size, column, row, BROKEN_GLASS_CRACK_WHITE);
                WhitenPixel(mask, size, column + 1, row, BROKEN_GLASS_CRACK_SIDE_WHITE);
                WhitenPixel(mask, size, column, row + 1, BROKEN_GLASS_CRACK_SIDE_WHITE);
            }
        }

        private static void WhitenPixel(BrokenGlassMask mask, int size, int column, int row, float white)
        {
            if (column < 0 || row < 0 || column >= size || row >= size) return;
            int index = row * size + column;
            if (mask.Opacity[index] <= 0f) return;
            if (white > mask.White[index]) mask.White[index] = white;
        }

        private static float DistanceToBorder(float fromX, float fromY, float cosine, float sine, float minimumX, float maximumX, float minimumY, float maximumY)
        {
            float alongX = cosine > 0.0001f ? (maximumX - fromX) / cosine : cosine < -0.0001f ? (minimumX - fromX) / cosine : float.MaxValue;
            float alongY = sine > 0.0001f ? (maximumY - fromY) / sine : sine < -0.0001f ? (minimumY - fromY) / sine : float.MaxValue;
            return Mathf.Max(0f, Mathf.Min(alongX, alongY));
        }

        private static float NormalisedAngle(float angle) { return angle < 0f ? angle + FULL_TURN : angle; }
    }
}
