using Il2Cpp;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class BrokenGlass
    {
        // Broken parts of room windows, by building: a sliding sash's pane and the fixed pane above it break apart.
        // A broken window lets the outdoor air in like an open one; its frost stays on the shards, its snow falls away.
        internal static readonly Dictionary<string, Dictionary<int, int>> s_RoomWindowBrokenParts = new Dictionary<string, Dictionary<int, int>>();

        // The fixed glass (the whole pane of a window without a sliding sash) and the sliding sash's pane.
        public const int BROKEN_PART_FIXED = 1;
        public const int BROKEN_PART_SASH = 2;
        public const int BROKEN_PART_BOTH = BROKEN_PART_FIXED | BROKEN_PART_SASH;
        // Kept with the parts of a window whose glass was taken out whole: its frame stands empty, with no shards.
        public const int GLASS_REMOVED_FLAG = 4;

        // A line this close to running along the glass is not taken as crossing it.
        private const float BROKEN_PANE_MINIMUM_FACING = 0.05f;

        public static int BrokenPartsOf(string instanceId, int roomWindow) { return StoredBrokenParts(instanceId, roomWindow) & BROKEN_PART_BOTH; }

        // The broken parts with the removed-glass flag.
        private static int StoredBrokenParts(string instanceId, int roomWindow)
        {
            if (instanceId == null || roomWindow < 0) return 0;
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            Dictionary<int, int> windows;
            int parts;
            return s_RoomWindowBrokenParts.TryGetValue(instanceId, out windows) && windows.TryGetValue(roomWindow, out parts) ? parts : 0;
        }

        public static bool IsRoomWindowBroken(string instanceId, int roomWindow) { return BrokenPartsOf(instanceId, roomWindow) != 0; }

        public static void SetRoomWindowBrokenParts(string instanceId, int roomWindow, int parts)
        {
            if (instanceId == null || roomWindow < 0) return;
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            Dictionary<int, int> windows;
            if (!s_RoomWindowBrokenParts.TryGetValue(instanceId, out windows)) { windows = new Dictionary<int, int>(); s_RoomWindowBrokenParts[instanceId] = windows; }
            if (parts != 0) windows[roomWindow] = parts; else windows.Remove(roomWindow);
            CoverLayers.MarkWindowCoverDirty();
        }

        // A window of the room the player is in.
        internal static bool IsPaneBroken(int openingIndex) { return IsRoomWindowBroken(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex); }

        // A window of the building seen from outside, through the room window it is paired with.
        private static int RoomWindowOfAperture(int aperture)
        {
            return aperture >= 0 && aperture < SeamlessInteriorsMod.s_OutsideIn.ApertureRoomWindow.Count ? SeamlessInteriorsMod.s_OutsideIn.ApertureRoomWindow[aperture] : -1;
        }

        // A building window with no room window behind it is kept under its own key, past any room window's number.
        private const int PRETEND_PANE_BROKEN_KEY_BASE = 10000;

        // The key a building window's broken glass is kept under: its room window's, a pretend pane's own, or -1.
        internal static int BrokenKeyOfAperture(SeamlessInteriorsMod.OutsideInBuilding building, int aperture)
        {
            int glassAperture = GlassApertureOf(building, aperture);
            if (glassAperture < 0) return -1;
            int roomWindow = glassAperture < building.ApertureRoomWindow.Count ? building.ApertureRoomWindow[glassAperture] : -1;
            if (roomWindow >= 0) return roomWindow;
            var pane = building.Apertures[aperture];
            return pane.Paired && pane.Pretend ? PRETEND_PANE_BROKEN_KEY_BASE + aperture : -1;
        }

        // The building window whose room window holds this one's glass: a double window's second half follows the first's.
        internal static int GlassApertureOf(SeamlessInteriorsMod.OutsideInBuilding building, int aperture)
        {
            if (building == null || aperture < 0 || aperture >= building.Apertures.Count) return -1;
            var pane = building.Apertures[aperture];
            int leader = pane.Pretend ? pane.ViewFollows : -1;
            if (leader >= 0 && leader < building.Apertures.Count && leader < building.ApertureRoomWindow.Count && building.ApertureRoomWindow[leader] >= 0) return leader;
            return aperture;
        }

        internal static bool IsPretendPaneKey(int brokenKey) { return brokenKey >= PRETEND_PANE_BROKEN_KEY_BASE; }

        internal static bool IsApertureBroken(int aperture) { return IsRoomWindowBroken(SeamlessInteriorsMod.s_OutsideInInstanceId, BrokenKeyOfAperture(SeamlessInteriorsMod.s_OutsideIn, aperture)); }

        // Breaks parts of a window of the room the player is in; a window without a sliding sash breaks whole.
        public static void BreakRoomWindow(int openingIndex, int parts)
        {
            if (openingIndex < 0 || openingIndex >= SeamlessInteriorsMod.s_WindowPortalOpenings.Count || parts == 0) return;
            GlassSplit split;
            if (!TryGlassSplit(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex, out split)) parts = BROKEN_PART_BOTH;
            parts |= BrokenPartsOf(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex);
            SetRoomWindowBrokenParts(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex, parts);
            // The snow on it falls with the glass, so new glass starts clear of it.
            int window = openingIndex < SeamlessInteriorsMod.s_WindowPortalSpot.Count ? SeamlessInteriorsMod.s_WindowPortalSpot[openingIndex] : -1;
            if (window >= 0) WindowCover.ClearWindowSnow(SeamlessInteriorsMod.s_WindowPortalInstanceId, window, false);
            else WindowCover.ClearWindowSnow(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex, true);
            ModLogger.Info($"[BROKEN-GLASS] {SeamlessInteriorsMod.s_WindowPortalInstanceId}: window {openingIndex} broken, parts {parts}.");
        }

        public static void BreakRoomWindow(int openingIndex) { BreakRoomWindow(openingIndex, BROKEN_PART_BOTH); }

        // Puts all the glass of a window of the room the player is in back.
        public static void MendRoomWindow(int openingIndex)
        {
            if (openingIndex < 0 || openingIndex >= SeamlessInteriorsMod.s_WindowPortalOpenings.Count) return;
            SetRoomWindowBrokenParts(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex, 0);
            ModLogger.Info($"[BROKEN-GLASS] {SeamlessInteriorsMod.s_WindowPortalInstanceId}: window {openingIndex} mended.");
        }

        // The glass size of a window, where its view was widened past it.
        internal static float GlassWidthOf(InteriorWindowOpening opening) { return opening.GlassWidth > 0f ? opening.GlassWidth : opening.Width; }
        internal static float GlassHeightOf(InteriorWindowOpening opening) { return opening.GlassHeight > 0f ? opening.GlassHeight : opening.Height; }

        private static readonly Dictionary<string, Dictionary<int, GlassSplit>> s_GlassSplits = new Dictionary<string, Dictionary<int, GlassSplit>>();

        // From the window's sliding sash when one is built, else as last seen this session; false for a window without one.
        private static bool TryGlassSplit(string instanceId, int roomWindow, out GlassSplit split)
        {
            split = default(GlassSplit);
            if (instanceId == null || roomWindow < 0) return false;
            WindowSash found = LiveSlidingSash(instanceId, roomWindow);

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

        // The window's sliding sash as built now: the room's while the player is in it, the one held for the view from outside otherwise.
        private static WindowSash LiveSlidingSash(string instanceId, int roomWindow)
        {
            if (instanceId == null || roomWindow < 0) return null;
            if (instanceId == SeamlessInteriorsMod.s_WindowPortalInstanceId)
                foreach (var sash in WindowSashes.s_WindowSashes) if (sash.Opening == roomWindow && IsSlidingSash(sash)) return sash;
            foreach (var held in WindowSashes.s_OutsideSashes)
                if (held.InstanceId == instanceId && held.RoomWindow == roomWindow && held.Sash != null && IsSlidingSash(held.Sash)) return held.Sash;
            return null;
        }

        private static bool IsSlidingSash(WindowSash sash)
        {
            return (sash.HingedPanes == null || sash.HingedPanes.Count == 0) && !sash.SharedGlass && sash.StateId < 0;
        }

        // The way through a broken part along the sash's slide, from the glass centre: a raised sash's whole pane covers the
        // fixed pane's hole it stands over, and the fixed pane's whole glass stands behind the sash's hole where the two overlap.
        private static void BrokenPartRange(int part, GlassSplit split, float halfExtent, float raised, out float from, out float to)
        {
            float seam = Mathf.Clamp(split.Seam, -halfExtent, halfExtent);
            if (part == BROKEN_PART_SASH) { from = -halfExtent + raised; to = Mathf.Min(seam + raised, seam); }
            else { from = seam + raised; to = halfExtent; }
        }

        // A broken part's gap gets its own key apart from the sash's open gap, which it does not touch.
        private const int BROKEN_FIXED_PANE_CLIMB_STATE_KEY = -2;

        // The broken glass of a room window as climb gaps in the window's across and up, joined under stateKey with its open sash's gap.
        internal static void AddBrokenPartGaps(string instanceId, int roomWindow, InteriorWindowOpening opening, int stateKey)
        {
            int parts = BrokenPartsOf(instanceId, roomWindow);
            if (parts == 0) return;
            float halfWidth = GlassWidthOf(opening) * 0.5f, halfHeight = GlassHeightOf(opening) * 0.5f;
            GlassSplit split;
            if (parts == BROKEN_PART_BOTH || !TryGlassSplit(instanceId, roomWindow, out split))
            {
                WindowClimb.JoinClimbGap(stateKey, -halfWidth, halfWidth, -halfHeight, halfHeight);
                return;
            }
            Vector3 across = WindowClimb.ClimbAcross(opening.Up, opening.Outward);
            float alongUp = Vector3.Dot(split.SashUp, opening.Up), alongAcross = Vector3.Dot(split.SashUp, across);
            bool vertical = Mathf.Abs(alongUp) >= Mathf.Abs(alongAcross);
            WindowSash sash = LiveSlidingSash(instanceId, roomWindow);
            float raised = sash != null && sash.Shown > 0f ? sash.Slide * sash.Shown : 0f;
            float from, to;
            BrokenPartRange(parts, split, vertical ? halfHeight : halfWidth, raised, out from, out to);
            if (to <= from) return;
            if ((vertical ? alongUp : alongAcross) < 0f) { float swapped = from; from = -to; to = -swapped; }
            // The sash's hole meets the gap under the raised sash and joins it; the fixed pane's hole stands apart.
            int key = parts == BROKEN_PART_SASH ? stateKey : BROKEN_FIXED_PANE_CLIMB_STATE_KEY;
            if (vertical) WindowClimb.JoinClimbGap(key, -halfWidth, halfWidth, from, to);
            else WindowClimb.JoinClimbGap(key, from, to, -halfHeight, halfHeight);
        }

        // The glass part a point on a room window's plane lies on, the sash's part where the sash now stands; 0 off the glass or in a raised sash's gap.
        private static int GlassPartAt(string instanceId, int roomWindow, InteriorWindowOpening opening, Vector3 fromGlass)
        {
            float halfWidth = GlassWidthOf(opening) * 0.5f, halfHeight = GlassHeightOf(opening) * 0.5f;
            if (System.Math.Abs(NoGarbageMath.Dot(fromGlass, opening.Right)) > halfWidth || System.Math.Abs(NoGarbageMath.Dot(fromGlass, opening.Up)) > halfHeight) return 0;
            GlassSplit split;
            if (!TryGlassSplit(instanceId, roomWindow, out split)) return BROKEN_PART_BOTH;
            bool vertical = System.Math.Abs(NoGarbageMath.Dot(split.SashUp, opening.Up)) >= System.Math.Abs(NoGarbageMath.Dot(split.SashUp, opening.Right));
            float half = vertical ? halfHeight : halfWidth;
            float seam = Mathf.Clamp(split.Seam, -half, half);
            WindowSash sash = LiveSlidingSash(instanceId, roomWindow);
            float raised = sash != null && sash.Shown > 0f ? sash.Slide * sash.Shown : 0f;
            float along = NoGarbageMath.Dot(fromGlass, split.SashUp);
            bool onSash = along >= -half + raised && along <= seam + raised;
            bool onFixed = along >= seam && along <= half;
            // Where a raised sash stands over the fixed pane, a hit goes through both panes.
            if (onSash && onFixed) return BROKEN_PART_BOTH;
            if (onSash) return BROKEN_PART_SASH;
            if (onFixed) return BROKEN_PART_FIXED;
            return 0;
        }

        private static bool IsBrokenPart(string instanceId, int roomWindow, int part)
        {
            return part != 0 && (BrokenPartsOf(instanceId, roomWindow) & part) == part;
        }

        // Whether a point on a room window's glass plane lies on its broken glass.
        private static bool IsOnBrokenGlass(int openingIndex, InteriorWindowOpening opening, Vector3 fromGlass)
        {
            if (!IsPaneBroken(openingIndex)) return false;
            return IsBrokenPart(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex, GlassPartAt(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex, opening, fromGlass));
        }

        // The nearest broken glass this line crosses going out, within maximumDistance and nearer than hitDistance; -1 for none.
        internal static int FindBrokenPaneCrossing(Vector3 from, Vector3 direction, float maximumDistance, ref float hitDistance, ref Vector3 hit)
        {
            // Per projectile per frame: Unity's math leaves garbage (NoGarbageMath.cs).
            int best = -1;
            for (int index = 0; index < SeamlessInteriorsMod.s_WindowPortalOpenings.Count && index < SeamlessInteriorsMod.s_WindowPortalDelta.Count; index++)
            {
                if (!IsPaneBroken(index)) continue;
                var opening = SeamlessInteriorsMod.s_WindowPortalOpenings[index];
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

        internal static bool AnyPaneBroken()
        {
            if (SeamlessInteriorsMod.s_WindowPortalInstanceId == null) return false;
            WindowFrostState.EnsureWindowStateLoaded(SeamlessInteriorsMod.s_WindowPortalInstanceId);
            Dictionary<int, int> broken;
            return s_RoomWindowBrokenParts.TryGetValue(SeamlessInteriorsMod.s_WindowPortalInstanceId, out broken) && broken.Count > 0;
        }

        // Whether the opening's glass is the whole building's (the hall), whose collider stays on.
        internal static bool HasSharedGlass(int openingIndex)
        {
            foreach (var sash in WindowSashes.s_WindowSashes) if (sash.Opening == openingIndex && sash.SharedGlass) return true;
            return false;
        }

        // ---- Breaking: a stone, torch, flare, arrow or bullet striking closed glass breaks the part it strikes. ----

        // Slower than this a thrown or loosed thing bounces off the glass.
        private const float GLASS_BREAK_MINIMUM_SPEED = 4f;
        private const string GLASS_BREAK_SOUND = "Play_Decoration_FrameGlass_Destroy";
        // A bullet from outside breaks a window only when nothing stands nearer than this short of the glass.
        private const float GLASS_BREAK_SHOT_CLEARANCE = 0.2f;
        private static GameObject s_GlassBreakSoundSource;
        // The game's sound for it is the smashing loop of breaking a frame down, which runs until stopped: cut after the smash.
        private const float GLASS_BREAK_SOUND_SECONDS = 0.9f;
        private const int GLASS_BREAK_SOUND_FADE_MILLISECONDS = 300;
        private static uint s_GlassBreakSoundId;
        private static float s_GlassBreakSoundStopAt;
        // The game may post it on an emitter of its own: after the fade the event is stopped wherever it plays.
        private static float s_GlassBreakSoundHardStopAt = -1f;

        internal static bool IsFastEnoughToBreakGlass(Vector3 velocity)
        {
            return SeamlessInteriorsMod.BreakableGlass && NoGarbageMath.SquaredLength(velocity) >= GLASS_BREAK_MINIMUM_SPEED * GLASS_BREAK_MINIMUM_SPEED;
        }

        // Whether there is glass near the player that a throw or a shot could break.
        internal static bool AnyGlassToBreak()
        {
            if (SeamlessInteriorsMod.s_IsPlayerInsideClone) return SeamlessInteriorsMod.s_WindowPortalOpenings.Count > 0;
            foreach (var outsideInBuilding in SeamlessInteriorsMod.s_OutsideInBuildings) if (outsideInBuilding != null && outsideInBuilding.Borrowed) return true;
            return false;
        }

        // The nearest closed, whole glass of the player's room this line crosses going out; -1 for none.
        internal static int FindClosedGlassCrossing(Vector3 from, Vector3 direction, float maximumDistance, out float hitDistance, out Vector3 hit, out int part)
        {
            int best = -1; hitDistance = float.MaxValue; hit = new Vector3(0f, 0f, 0f); part = 0;
            string instanceId = SeamlessInteriorsMod.s_WindowPortalInstanceId;
            for (int index = 0; index < SeamlessInteriorsMod.s_WindowPortalOpenings.Count; index++)
            {
                var opening = SeamlessInteriorsMod.s_WindowPortalOpenings[index];
                float facing = NoGarbageMath.Dot(direction, opening.Outward);
                if (facing < BROKEN_PANE_MINIMUM_FACING) continue;
                float distanceAlongRay = NoGarbageMath.Dot(NoGarbageMath.Sub(opening.GlassCenter, from), opening.Outward) / facing;
                if (distanceAlongRay <= 0f || distanceAlongRay >= hitDistance || distanceAlongRay > maximumDistance) continue;
                Vector3 crossingPoint = NoGarbageMath.AddScaled(from, direction, distanceAlongRay);
                int struck = GlassPartAt(instanceId, index, opening, NoGarbageMath.Sub(crossingPoint, opening.GlassCenter));
                if (struck == 0 || IsBrokenPart(instanceId, index, struck)) continue;
                best = index; hitDistance = distanceAlongRay; hit = crossingPoint; part = struck;
            }
            return best;
        }

        // A thing going in through a building's window from outside: through a broken part (breakPart 0) or striking closed glass (the part it breaks).
        internal static bool FindOutsideGlassCrossing(Vector3 from, Vector3 direction, float maximumDistance, out Vector3 inRoom, out int roomWindow, out SeamlessInteriorsMod.OutsideInBuilding room, out int aperture, out int breakPart, out float hitDistance)
        {
            inRoom = Vector3.zero; roomWindow = -1; room = null; aperture = -1; breakPart = 0; hitDistance = float.MaxValue;
            foreach (var outsideInBuilding in SeamlessInteriorsMod.s_OutsideInBuildings)
            {
                if (outsideInBuilding == null || !outsideInBuilding.Borrowed) continue;
                if (outsideInBuilding.Instance == null || outsideInBuilding.Instance.Config == null || !outsideInBuilding.Instance.Config.IsParked) continue;
                int count = System.Math.Min(outsideInBuilding.ApertureRoomWindow.Count, System.Math.Min(outsideInBuilding.Apertures.Count, outsideInBuilding.ApertureOpenings.Count));
                for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
                {
                    int window = BrokenKeyOfAperture(outsideInBuilding, apertureIndex);
                    if (window < 0) continue;
                    var pane = outsideInBuilding.Apertures[apertureIndex];
                    if (!pane.Paired) continue;
                    float facing = Vector3.Dot(direction, pane.Outward);
                    if (facing > -BROKEN_PANE_MINIMUM_FACING) continue;   // only going in
                    float distanceAlongRay = Vector3.Dot(pane.Center - from, pane.Outward) / facing;
                    if (distanceAlongRay <= 0f || distanceAlongRay >= hitDistance || distanceAlongRay > maximumDistance) continue;
                    if (IsPretendPaneKey(window))
                    {
                        // No room window behind it: the building's pane breaks whole, and nothing goes through.
                        Vector3 fromPane = from + direction * distanceAlongRay - pane.Center;
                        if (Mathf.Abs(Vector3.Dot(fromPane, pane.Right)) > pane.Width * 0.5f || Mathf.Abs(Vector3.Dot(fromPane, pane.Up)) > pane.Height * 0.5f) continue;
                        hitDistance = distanceAlongRay;
                        roomWindow = window;
                        room = outsideInBuilding;
                        aperture = apertureIndex;
                        breakPart = IsRoomWindowBroken(outsideInBuilding.InstanceId, window) ? 0 : BROKEN_PART_BOTH;
                        inRoom = Vector3.zero;
                        continue;
                    }
                    // A double window's second half is struck on the room window behind its first half.
                    int glassAperture = GlassApertureOf(outsideInBuilding, apertureIndex);
                    if (glassAperture >= outsideInBuilding.ApertureOpenings.Count) continue;
                    var opening = outsideInBuilding.ApertureOpenings[glassAperture];
                    Vector3 roomPoint = from + direction * distanceAlongRay + outsideInBuilding.Apertures[glassAperture].Delta;
                    Vector3 fromGlass = roomPoint - opening.GlassCenter;
                    int struck = GlassPartAt(outsideInBuilding.InstanceId, window, opening, fromGlass);
                    if (struck == 0) continue;
                    hitDistance = distanceAlongRay;
                    roomWindow = window;
                    room = outsideInBuilding;
                    aperture = apertureIndex;
                    breakPart = IsBrokenPart(outsideInBuilding.InstanceId, window, struck) ? 0 : struck;
                    inRoom = roomPoint - opening.Outward * (Vector3.Dot(fromGlass, opening.Outward) + ShootThroughWindow.THROWN_IN_PAST_ROOM_GLASS);
                }
            }
            return roomWindow >= 0;
        }

        // Breaks a part of a room window's glass where it was struck: its snow falls, it sounds, and in the player's room its collider goes at once.
        internal static void BreakGlassPart(string instanceId, int roomWindow, int buildingWindow, int part, Vector3 at)
        {
            int parts = BrokenPartsOf(instanceId, roomWindow) | part;
            SetRoomWindowBrokenParts(instanceId, roomWindow, parts);
            if (buildingWindow >= 0) WindowCover.ClearWindowSnow(instanceId, buildingWindow, false);
            else WindowCover.ClearWindowSnow(instanceId, roomWindow, true);
            if (instanceId == SeamlessInteriorsMod.s_WindowPortalInstanceId && SeamlessInteriorsMod.s_IsPlayerInsideClone) DropGlassCollidersNow(roomWindow);
            PlayGlassBreakSound(at);
            ModLogger.Info($"[BROKEN-GLASS] {instanceId}: window {roomWindow} struck and broken, parts now {parts}.");
        }

        internal static void BreakRoomGlass(int openingIndex, int part, Vector3 at)
        {
            int buildingWindow = openingIndex < SeamlessInteriorsMod.s_WindowPortalSpot.Count ? SeamlessInteriorsMod.s_WindowPortalSpot[openingIndex] : -1;
            BreakGlassPart(SeamlessInteriorsMod.s_WindowPortalInstanceId, openingIndex, buildingWindow, part, at);
        }

        // The glass's colliders off now, not at the next tick, so the thing that broke it flies on.
        private static void DropGlassCollidersNow(int openingIndex)
        {
            if (openingIndex < 0 || openingIndex >= SeamlessInteriorsMod.s_WindowPortalOpenings.Count) return;
            // The hall's glass is one collider for every window: it stays, and what broke the pane is carried through.
            if (HasSharedGlass(openingIndex)) return;
            var colliders = new List<Collider>();
            ShootThroughWindow.AddGlassColliders(SeamlessInteriorsMod.s_WindowPortalOpenings[openingIndex].Glass, colliders);
            foreach (var collider in colliders)
            {
                collider.enabled = false;
                if (!ShootThroughWindow.s_ShotGlassOff.Contains(collider)) ShootThroughWindow.s_ShotGlassOff.Add(collider);
            }
            foreach (var sash in WindowSashes.s_WindowSashes)
            {
                if (sash.Opening != openingIndex || !IsSashPaneBroken(sash) || !LiveObjectCheck.IsAlive(sash.GameObject)) continue;
                var block = sash.GameObject.transform.Find("SI_SashBlock");
                if (LiveObjectCheck.IsAlive(block)) block.gameObject.SetActive(false);
            }
        }

        // Whether a sash's own pane is broken: a sliding sash's part, or any part of a window whose sash is hinged.
        internal static bool IsSashPaneBroken(WindowSash sash)
        {
            if (sash.SharedGlass) return false;
            int parts = BrokenPartsOf(SeamlessInteriorsMod.s_WindowPortalInstanceId, sash.Opening);
            return (parts & (IsSlidingSash(sash) ? BROKEN_PART_SASH : BROKEN_PART_BOTH)) != 0;
        }

        internal static void PlayGlassBreakSound(Vector3 at)
        {
            try
            {
                if (!LiveObjectCheck.IsAlive(s_GlassBreakSoundSource))
                {
                    s_GlassBreakSoundSource = new GameObject("SI_GlassBreakSound");
                    Object.DontDestroyOnLoad(s_GlassBreakSoundSource);
                    AkSoundEngine.RegisterGameObj(s_GlassBreakSoundSource, s_GlassBreakSoundSource.name);
                }
                s_GlassBreakSoundSource.transform.position = at;
                StopGlassBreakSound(0);
                s_GlassBreakSoundId = GameAudioManager.PlaySound(GLASS_BREAK_SOUND, s_GlassBreakSoundSource);
                s_GlassBreakSoundStopAt = Time.realtimeSinceStartup + GLASS_BREAK_SOUND_SECONDS;
                s_GlassBreakSoundHardStopAt = -1f;
            }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[BROKEN-GLASS] The breaking sound could not play", exception);
            }
        }

        // Every frame from OnUpdate: ends the breaking sound once its smash is over.
        internal static void TickGlassBreakSound()
        {
            float now = Time.realtimeSinceStartup;
            if (s_GlassBreakSoundId != 0 && now >= s_GlassBreakSoundStopAt)
            {
                StopGlassBreakSound(GLASS_BREAK_SOUND_FADE_MILLISECONDS);
                s_GlassBreakSoundHardStopAt = now + GLASS_BREAK_SOUND_FADE_MILLISECONDS / 1000f;
            }
            if (s_GlassBreakSoundHardStopAt >= 0f && now >= s_GlassBreakSoundHardStopAt)
            {
                s_GlassBreakSoundHardStopAt = -1f;
                try { AkSoundEngine.ExecuteActionOnEvent(GLASS_BREAK_SOUND, AkActionOnEventType.AkActionOnEventType_Stop); } catch (System.Exception exception) { ModLogger.ErrorOnce("[BROKEN-GLASS] AkSoundEngine.ExecuteActionOnEvent failed", exception); }
            }
        }

        private static void StopGlassBreakSound(int fadeMilliseconds)
        {
            if (s_GlassBreakSoundId == 0) return;
            try { AkSoundEngine.StopPlayingID(s_GlassBreakSoundId, fadeMilliseconds, AkCurveInterpolation.AkCurveInterpolation_Linear); } catch (System.Exception exception) { ModLogger.ErrorOnce("[BROKEN-GLASS] AkSoundEngine.StopPlayingID failed", exception); }
            s_GlassBreakSoundId = 0;
        }

        // A bullet breaks the first closed glass on its line: in the room the player is in, or a building's window seen from outside.
        internal static void BreakGlassOnShot(Vector3 eye, Vector3 direction, float range)
        {
            if (!SeamlessInteriorsMod.BreakableGlass) return;
            if (SeamlessInteriorsMod.s_IsPlayerInsideClone)
            {
                int struck = FindClosedGlassCrossing(eye, direction, range, out float glassDistance, out Vector3 glassHit, out int part);
                if (struck < 0) return;
                int open = ShootThroughWindow.FindOpenWindowCrossing(eye, direction, range, out float openDistance, out Vector3 openHit);
                if (open >= 0 && openDistance < glassDistance) return;
                if (ShootThroughWindow.ShotBlockedInRoom(eye, direction, glassDistance, SeamlessInteriorsMod.s_WindowPortalOpenings[struck].PaneRoot)) return;
                BreakRoomGlass(struck, part, glassHit);
                return;
            }
            if (!FindOutsideGlassCrossing(eye, direction, range, out Vector3 inRoom, out int roomWindow, out SeamlessInteriorsMod.OutsideInBuilding room, out int aperture, out int breakPart, out float distance)) return;
            if (breakPart == 0 || !ShotReachesGlassFromOutside(eye, direction, distance)) return;
            BreakGlassPart(room.InstanceId, roomWindow, aperture, breakPart, eye + direction * distance);
        }

        // A bullet's line from outside: nothing solid may stand between the eye and the glass.
        private static bool ShotReachesGlassFromOutside(Vector3 eye, Vector3 direction, float distance)
        {
            Transform player = GameManager.GetPlayerTransform();
            foreach (var hit in Physics.RaycastAll(eye, direction, Mathf.Max(distance - GLASS_BREAK_SHOT_CLEARANCE, 0f), ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == null) continue;
                if (player != null && hit.collider.transform.IsChildOf(player)) continue;
                return false;
            }
            return true;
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
        internal const float BROKEN_GLASS_WHITE_RED = 0.93f, BROKEN_GLASS_WHITE_GREEN = 0.96f, BROKEN_GLASS_WHITE_BLUE = 1f;
        internal const float BROKEN_GLASS_WHITE_ALPHA = 0.9f;

        private static readonly Dictionary<string, BrokenGlassMask> s_BrokenGlassMasks = new Dictionary<string, BrokenGlassMask>();

        // Brings a cover layer to its window's broken parts, filling its texture again when they change.
        internal static void FollowCoverBroken(CoverLayers.WindowCoverLayer layer, string instanceId, int roomWindow, InteriorWindowOpening opening, float frost)
        {
            if (layer == null || layer.Tables == null) return;
            int parts = StoredBrokenParts(instanceId, roomWindow);
            if (layer.BrokenParts == parts) return;
            layer.BrokenParts = parts;
            layer.BrokenMask = parts != 0 ? BrokenMaskFor(layer, instanceId, roomWindow, opening, parts) : null;
            layer.FillTarget = frost;
            layer.FillNext = 0;
        }

        private static BrokenGlassMask BrokenMaskFor(CoverLayers.WindowCoverLayer layer, string instanceId, int roomWindow, InteriorWindowOpening opening, int parts)
        {
            if ((parts & GLASS_REMOVED_FLAG) != 0) return EmptyFrameMask(layer.FrostSize);
            parts &= BROKEN_PART_BOTH;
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
            if (splitShare < 0f) PunchBrokenHole(mask, size, layer.Aspect, 0f, 1f, 0f, 1f, new System.Random(layer.Seed * BROKEN_GLASS_SEED_PRIME + parts));
            else
            {
                for (int part = BROKEN_PART_FIXED; part <= BROKEN_PART_SASH; part <<= 1)
                {
                    if ((parts & part) == 0) continue;
                    // Each part's hole from its own numbers, so breaking the other part leaves this one's shape as it was.
                    var random = new System.Random(layer.Seed * BROKEN_GLASS_SEED_PRIME + part);
                    bool low = (part == BROKEN_PART_SASH) == sashLow;
                    float start = low ? 0f : splitShare, end = low ? splitShare : 1f;
                    if (splitAcross) PunchBrokenHole(mask, size, layer.Aspect, start, end, 0f, 1f, random);
                    else PunchBrokenHole(mask, size, layer.Aspect, 0f, 1f, start, end, random);
                }
            }
            s_BrokenGlassMasks[key] = mask;
            return mask;
        }

        // A mask with no glass left anywhere in the frame.
        private static BrokenGlassMask EmptyFrameMask(int size)
        {
            string key = size + ":empty";
            BrokenGlassMask mask;
            if (s_BrokenGlassMasks.TryGetValue(key, out mask)) return mask;
            if (s_BrokenGlassMasks.Count >= BROKEN_GLASS_MASKS_KEPT) s_BrokenGlassMasks.Clear();
            mask = new BrokenGlassMask { Opacity = new float[size * size], White = new float[size * size] };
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
