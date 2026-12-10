using System.Collections.Generic;
using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowClimb
    {
        // An open window can be climbed through: a hold on the gap its open sash leaves moves the player to the other side behind the door's fade.
        private const float CLIMB_HOLD_SECONDS = 1.5f;
        private const float CLIMB_FULL_HOLD_SHARE = 0.98f;
        private const string CLIMB_HOVER_TEXT = "Climb through window";
        private const string CLIMB_OUT_HOLD_TEXT = "Climbing out";
        private const string CLIMB_IN_HOLD_TEXT = "Climbing in";
        // The target covers the gap only, short of its edges, so the sash and frame round it still shut the window.
        private const float CLIMB_TARGET_EDGE_MARGIN = 0.08f;
        // The smallest gap a person fits through; the hall's low row of panes is smaller.
        private const float CLIMB_MINIMUM_GAP_WIDTH = 0.45f;
        private const float CLIMB_MINIMUM_GAP_HEIGHT = 0.5f;
        private const float CLIMB_TARGET_DEPTH = 0.05f;
        // On the player's side of the glass, so it is hit before the window's own target.
        private const float CLIMB_TARGET_STANDOFF = 0.08f;
        // How far from the window the player lands, on either side.
        private const float CLIMB_LANDING_METRES = 0.7f;
        // The landing ray starts a little above the sill and reaches down past any upper floor to the ground.
        private const float CLIMB_LANDING_RAY_LIFT = 0.3f;
        private const float CLIMB_LANDING_RAY_METRES = 15f;
        // Landing this far below the sill (real world, not the parked room) sprains an ankle; the game's own fall damage starts at 5 m.
        private const float CLIMB_FALL_SPRAIN_MINIMUM_DROP_METRES = 2.5f;
        private const string CLIMB_FALL_SPRAIN_CAUSE = "GAMEPLAY_Fall";
        // A sash at least this far open leaves room to climb through.
        internal const float CLIMB_OPEN_SHOWN = 0.95f;
        private const float CLIMB_TICK_SECONDS = 0.25f;

        // A gap that moved or grew by more than this gets its target made again.
        private const float CLIMB_GAP_CHANGE_METRES = 0.01f;

        internal static readonly List<ClimbTarget> s_ClimbTargets = new List<ClimbTarget>();

        private static readonly List<ClimbGap> s_ClimbGaps = new List<ClimbGap>();
        private static float s_ClimbNextTick;
        private static bool s_ClimbFailed;

        // Every frame from OnUpdate; four times a second the targets follow which windows stand open near the player.
        internal static void TickWindowClimbs()
        {
            if (s_ClimbFailed) return;
            try
            {
                CancelReleasedHolds();
                float real = Time.realtimeSinceStartup;
                if (real < s_ClimbNextTick) return;
                s_ClimbNextTick = real + CLIMB_TICK_SECONDS;
                SashCloseTargets.KeepSashCloseTargets();
                foreach (var target in s_ClimbTargets) target.Seen = false;
                if (SeamlessInteriorsMod.s_IsPlayerInsideClone) KeepInsideClimbs();
                else KeepOutsideClimbs();
                for (int index = s_ClimbTargets.Count - 1; index >= 0; index--)
                    if (!s_ClimbTargets[index].Seen || !LiveObjectCheck.IsAlive(s_ClimbTargets[index].GameObject)) DropClimbTarget(index);
            }
            catch (System.Exception exception)
            {
                s_ClimbFailed = true;
                try { for (int index = s_ClimbTargets.Count - 1; index >= 0; index--) DropClimbTarget(index); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-CLIMB] DropClimbTarget failed", cleanupException); }
                try { for (int index = SashCloseTargets.s_SashCloseTargets.Count - 1; index >= 0; index--) SashCloseTargets.DropSashCloseTarget(index); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-CLIMB] DropSashCloseTarget failed", cleanupException); }
                ModLogger.ErrorOnce("[WINDOW-CLIMB] Turned off after an error", exception);
            }
        }

        // Across the window towards its right as seen from the room; the same rule outside keeps the two sides' gaps in step.
        internal static Vector3 ClimbAcross(Vector3 up, Vector3 outward) { return Vector3.Cross(up, outward).normalized; }

        private static void AddSashGap(WindowSash sash, InteriorWindowOpening opening)
        {
            if (sash == null || sash.Shown < CLIMB_OPEN_SHOWN) return;
            Vector3 across = ClimbAcross(opening.Up, opening.Outward);
            Vector3 middle;
            float width, height;
            if (sash.HingedPanes != null && sash.HingedPanes.Count > 0)
            {
                float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
                foreach (var pane in sash.HingedPanes)
                {
                    left = Mathf.Min(left, pane.x); right = Mathf.Max(right, pane.y);
                    bottom = Mathf.Min(bottom, pane.z); top = Mathf.Max(top, pane.w);
                }
                middle = opening.Right * ((left + right) * 0.5f) + opening.Up * ((bottom + top) * 0.5f);
                width = right - left;
                height = top - bottom;
            }
            else
            {
                // A sliding sash uncovers its width by how far it slides, from its bottom edge along its Up.
                middle = sash.Right * ((sash.EdgeLeft + sash.EdgeRight) * 0.5f) + sash.Up * (sash.EdgeBottom + sash.Slide * 0.5f);
                float along = sash.EdgeRight - sash.EdgeLeft;
                bool slidesUp = Mathf.Abs(Vector3.Dot(sash.Up, opening.Up)) >= Mathf.Abs(Vector3.Dot(sash.Right, opening.Up));
                width = slidesUp ? along : sash.Slide;
                height = slidesUp ? sash.Slide : along;
            }
            float acrossMiddle = Vector3.Dot(middle, across), upMiddle = Vector3.Dot(middle, opening.Up);
            int stateKey = sash.StateId >= 0 ? sash.StateId : sash.Opening;
            JoinClimbGap(stateKey, acrossMiddle - width * 0.5f, acrossMiddle + width * 0.5f, upMiddle - height * 0.5f, upMiddle + height * 0.5f);
        }

        // Gaps under one state key make one gap, their joined rectangle.
        internal static void JoinClimbGap(int stateKey, float left, float right, float bottom, float top)
        {
            for (int index = 0; index < s_ClimbGaps.Count; index++)
            {
                if (s_ClimbGaps[index].StateKey != stateKey) continue;
                var joined = s_ClimbGaps[index];
                joined.Left = Mathf.Min(joined.Left, left); joined.Right = Mathf.Max(joined.Right, right);
                joined.Bottom = Mathf.Min(joined.Bottom, bottom); joined.Top = Mathf.Max(joined.Top, top);
                s_ClimbGaps[index] = joined;
                return;
            }
            s_ClimbGaps.Add(new ClimbGap { StateKey = stateKey, Left = left, Right = right, Bottom = bottom, Top = top });
        }

        private static bool IsClimbable(ClimbGap gap)
        {
            return gap.Right - gap.Left >= CLIMB_MINIMUM_GAP_WIDTH && gap.Top - gap.Bottom >= CLIMB_MINIMUM_GAP_HEIGHT;
        }

        private static void KeepInsideClimbs()
        {
            string instanceId = SeamlessInteriorsMod.s_WindowPortalInstanceId;
            if (instanceId == null || PlayerLocation.PlayerInteriorId != instanceId) return;
            for (int index = 0; index < SeamlessInteriorsMod.s_WindowPortalOpenings.Count; index++)
            {
                // Only a window paired to the building's own has a place outside to land.
                if (index >= SeamlessInteriorsMod.s_WindowPortalSpot.Count || SeamlessInteriorsMod.s_WindowPortalSpot[index] < 0) continue;
                var opening = SeamlessInteriorsMod.s_WindowPortalOpenings[index];
                s_ClimbGaps.Clear();
                foreach (var sash in WindowSashes.s_WindowSashes)
                    if (sash.Opening == index && WindowWeather.IsSashOpenToAir(sash)) AddSashGap(sash, opening);
                SeamlessInteriorsMod.AddBrokenPartGaps(instanceId, index, opening, index);
                foreach (var gap in s_ClimbGaps)
                {
                    if (!IsClimbable(gap) || MarkClimbTarget(false, instanceId, index, -1, gap) || SeamlessInteriorsMod.RightCleanHoldsOwnTarget(index)) continue;
                    Vector3 across = ClimbAcross(opening.Up, opening.Outward);
                    Vector3 center = opening.GlassCenter + across * ((gap.Left + gap.Right) * 0.5f) + opening.Up * ((gap.Bottom + gap.Top) * 0.5f);
                    AddClimbTarget(false, instanceId, index, -1, gap, center, -opening.Outward, opening.Up, gap.Right - gap.Left, gap.Top - gap.Bottom);
                }
            }
        }

        // A building window's view this much wider than its own glass is the leader of a double window.
        private const float DOUBLE_WINDOW_VIEW_WIDER_METRES = 0.1f;

        private static void KeepOutsideClimbs()
        {
            foreach (var outsideInBuilding in SeamlessInteriorsMod.s_OutsideInBuildings)
            {
                if (outsideInBuilding == null || !outsideInBuilding.Borrowed) continue;
                if (outsideInBuilding.Instance == null || outsideInBuilding.Instance.Config == null || !outsideInBuilding.Instance.Config.IsParked) continue;
                string instanceId = outsideInBuilding.InstanceId;
                int count = System.Math.Min(outsideInBuilding.ApertureRoomWindow.Count, System.Math.Min(outsideInBuilding.Apertures.Count, outsideInBuilding.ApertureOpenings.Count));
                for (int apertureIndex = 0; apertureIndex < count; apertureIndex++)
                {
                    int roomWindow = outsideInBuilding.ApertureRoomWindow[apertureIndex];
                    if (roomWindow < 0) continue;
                    var aperture = outsideInBuilding.Apertures[apertureIndex];
                    if (!aperture.Paired || aperture.Pretend) continue;
                    var opening = outsideInBuilding.ApertureOpenings[apertureIndex];
                    s_ClimbGaps.Clear();
                    // The open sash held for the view from outside, and the broken glass.
                    foreach (var held in WindowSashes.s_OutsideSashes)
                        if (held.InstanceId == instanceId && held.RoomWindow == roomWindow)
                            foreach (var sash in ShootThroughWindow.SashesOf(held)) AddSashGap(sash, opening);
                    SeamlessInteriorsMod.AddBrokenPartGaps(instanceId, roomWindow, opening, roomWindow);
                    if (s_ClimbGaps.Count == 0) continue;
                    // The room's gap laid on the building's window, scaled to its size; a double window's room window spans both halves, as its view does.
                    bool spansHalves = aperture.ViewWidth > aperture.Width + DOUBLE_WINDOW_VIEW_WIDER_METRES;
                    Vector3 buildingCenter = spansHalves ? aperture.ViewCenter : aperture.Center;
                    float buildingWidth = spansHalves ? aperture.ViewWidth : aperture.Width;
                    float widthScale = opening.Width > 0f ? buildingWidth / opening.Width : 1f;
                    float heightScale = opening.Height > 0f ? aperture.Height / opening.Height : 1f;
                    Vector3 across = ClimbAcross(aperture.Up, aperture.Outward);
                    foreach (var gap in s_ClimbGaps)
                    {
                        if (!IsClimbable(gap) || MarkClimbTarget(true, instanceId, roomWindow, apertureIndex, gap)) continue;
                        Vector3 center = buildingCenter + across * ((gap.Left + gap.Right) * 0.5f * widthScale) + aperture.Up * ((gap.Bottom + gap.Top) * 0.5f * heightScale);
                        AddClimbTarget(true, instanceId, roomWindow, apertureIndex, gap, center, aperture.Outward, aperture.Up, (gap.Right - gap.Left) * widthScale, (gap.Top - gap.Bottom) * heightScale);
                    }
                }
            }
        }

        private static bool MarkClimbTarget(bool fromOutside, string instanceId, int roomWindow, int aperture, ClimbGap gap)
        {
            foreach (var target in s_ClimbTargets)
            {
                if (target.FromOutside != fromOutside || target.RoomWindow != roomWindow || target.Aperture != aperture || target.StateKey != gap.StateKey || target.InstanceId != instanceId) continue;
                // Left unseen, the old target is dropped at the end of the tick.
                if (!SameClimbGap(target.Gap, gap)) return false;
                target.Seen = true;
                return true;
            }
            return false;
        }

        private static bool SameClimbGap(ClimbGap first, ClimbGap second)
        {
            return Mathf.Abs(first.Left - second.Left) <= CLIMB_GAP_CHANGE_METRES && Mathf.Abs(first.Right - second.Right) <= CLIMB_GAP_CHANGE_METRES
                && Mathf.Abs(first.Bottom - second.Bottom) <= CLIMB_GAP_CHANGE_METRES && Mathf.Abs(first.Top - second.Top) <= CLIMB_GAP_CHANGE_METRES;
        }

        // A walk-through box over the gap, on the side the player stands (toward points at that side).
        private static void AddClimbTarget(bool fromOutside, string instanceId, int roomWindow, int aperture, ClimbGap gap, Vector3 center, Vector3 toward, Vector3 up, float width, float height)
        {
            var gameObject = new GameObject((fromOutside ? "SI_ClimbIn_" : "SI_ClimbOut_") + roomWindow);
            gameObject.layer = vp_Layer.InteractivePropNoCollidePlayer;
            gameObject.transform.position = center + toward * CLIMB_TARGET_STANDOFF;
            gameObject.transform.rotation = Quaternion.LookRotation(-toward, up);
            var box = gameObject.AddComponent<BoxCollider>();
            box.size = new Vector3(Mathf.Max(width - CLIMB_TARGET_EDGE_MARGIN * 2f, CLIMB_TARGET_EDGE_MARGIN), Mathf.Max(height - CLIMB_TARGET_EDGE_MARGIN * 2f, CLIMB_TARGET_EDGE_MARGIN), CLIMB_TARGET_DEPTH);

            var hold = gameObject.AddComponent<TimedHoldInteraction>();
            hold.m_DefaultHoverText = new LocalizedString { m_LocalizationID = CLIMB_HOVER_TEXT };
            hold.m_DefaultHoldText = new LocalizedString { m_LocalizationID = fromOutside ? CLIMB_IN_HOLD_TEXT : CLIMB_OUT_HOLD_TEXT };
            hold.m_DefaultHoldTime = CLIMB_HOLD_SECONDS;

            var target = new ClimbTarget { FromOutside = fromOutside, InstanceId = instanceId, RoomWindow = roomWindow, Aperture = aperture, StateKey = gap.StateKey, Gap = gap, GameObject = gameObject, Hold = hold, Seen = true };
            System.Action<BaseInteraction> begin = (baseInteraction) => { target.Cancelled = false; };
            System.Action<BaseInteraction> cancelled = (baseInteraction) => { target.Cancelled = true; };
            System.Action<BaseInteraction> done = (baseInteraction) => OnClimbHeld(target);
            hold.AddEventCallback(InteractionEventType.HoldBegin, begin);
            hold.AddEventCallback(InteractionEventType.HoldCancelled, cancelled);
            hold.AddEventCallback(InteractionEventType.HoldEnd, done);

            s_ClimbTargets.Add(target);
            SeamlessInteriorsMod.s_ExtraCrosshairTargets.Add(gameObject);
        }

        // The game's hold does not stop on release by itself: letting go of the interact button stops a climb or a closing.
        private static void CancelReleasedHolds()
        {
            foreach (var target in s_ClimbTargets)
                if (target.Hold != null && target.Hold.IsActive && SeamlessInteriorsMod.s_RightCleanBorrowedFrom != target && InputManager.GetInteractReleased(target.Hold)) target.Hold.CancelHold();
            foreach (var closeTarget in SashCloseTargets.s_SashCloseTargets)
                if (closeTarget.Hold != null && closeTarget.Hold.IsActive && SeamlessInteriorsMod.s_RightCleanBorrowedFrom != closeTarget && InputManager.GetInteractReleased(closeTarget.Hold)) closeTarget.Hold.CancelHold();
        }

        // A climb target's own hold text and time, after the right button borrowed it for cleaning.
        internal static void RestoreClimbHold(ClimbTarget target)
        {
            if (target.Hold == null) return;
            target.Hold.HoldText = target.FromOutside ? CLIMB_IN_HOLD_TEXT : CLIMB_OUT_HOLD_TEXT;
            target.Hold.HoldTime = CLIMB_HOLD_SECONDS;
        }

        private static void DropClimbTarget(int index)
        {
            var target = s_ClimbTargets[index];
            if (SeamlessInteriorsMod.s_RightCleanBorrowedFrom == target && SeamlessInteriorsMod.s_RightCleanTarget != null) SeamlessInteriorsMod.EndRightClean(SeamlessInteriorsMod.s_RightCleanTarget);
            s_ClimbTargets.RemoveAt(index);
            if (target.GameObject == null) return;
            SeamlessInteriorsMod.s_ExtraCrosshairTargets.Remove(target.GameObject);
            if (LiveObjectCheck.IsAlive(target.GameObject)) Object.Destroy(target.GameObject);
        }

        private static void OnClimbHeld(ClimbTarget target)
        {
            // HoldEnd also fires on a cancelled hold; only a full hold climbs.
            bool full = !target.Cancelled && (target.Hold == null || target.Hold.NormalizedProgress >= CLIMB_FULL_HOLD_SHARE);
            target.Cancelled = false;
            // Started with the right button, the hold cleans the window instead.
            if (SeamlessInteriorsMod.FinishBorrowedRightClean(target, full)) return;
            if (!full) return;
            string instanceId = target.InstanceId;
            int roomWindow = target.RoomWindow, aperture = target.Aperture;
            if (target.FromOutside) PortalMagicPatch.ThroughBlack(() => ClimbIn(instanceId, roomWindow, aperture));
            else PortalMagicPatch.ThroughBlack(() => ClimbOut(instanceId, roomWindow));
        }

        private static SeamlessInteriorInstance FindActiveInstance(string instanceId)
        {
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
                if (instance != null && instance.Config != null && instance.Config.ResolvedInstanceId == instanceId) return instance;
            return null;
        }

        // Out on to the ground below the building's own window, facing away from it.
        private static void ClimbOut(string instanceId, int roomWindow)
        {
            if (!SeamlessInteriorsMod.s_IsPlayerInsideClone || PlayerLocation.PlayerInteriorId != instanceId || SeamlessInteriorsMod.s_WindowPortalInstanceId != instanceId) return;
            var instance = FindActiveInstance(instanceId);
            if (instance == null || instance.ExteriorShell == null || roomWindow >= SeamlessInteriorsMod.s_WindowPortalSpot.Count || roomWindow >= SeamlessInteriorsMod.s_WindowPortalWorldOutward.Count) return;
            int spotIndex = SeamlessInteriorsMod.s_WindowPortalSpot[roomWindow];
            WindowSpot[] spots;
            if (spotIndex < 0 || !SeamlessInteriorsMod.TryGetShellWindows(instance, out spots) || spotIndex >= spots.Length) return;

            var spot = spots[spotIndex];
            Vector3 windowCenter = instance.ExteriorShell.transform.TransformPoint(new Vector3(spot.X, spot.Y, spot.Z));
            Vector3 outward = SeamlessInteriorsMod.s_WindowPortalWorldOutward[roomWindow];
            Vector3 sillPoint = windowCenter - Vector3.up * (spot.Height * 0.5f) + outward * CLIMB_LANDING_METRES;
            Vector3 landing = FirstSurfaceBelow(sillPoint);
            float dropInMeters = sillPoint.y - landing.y;

            SeamlessInteriorsMod.NotifyPortalUsed();
            PortalMagicPatch.LeaveRoomTo(instance, landing, Quaternion.LookRotation(outward, Vector3.up), "climbed out of a window");
            if (dropInMeters >= CLIMB_FALL_SPRAIN_MINIMUM_DROP_METRES) SprainAnkleAfterWindowFall(dropInMeters);
        }

        // The player landed outside from a high window: an ankle sprain with the game's own effects.
        private static void SprainAnkleAfterWindowFall(float dropInMeters)
        {
            try
            {
                var sprainedAnkle = GameManager.GetSprainedAnkleComponent();
                if (sprainedAnkle == null) return;
                sprainedAnkle.SprainedAnkleStart(CLIMB_FALL_SPRAIN_CAUSE, AfflictionOptions.PlayFX | AfflictionOptions.DisplayIcon | AfflictionOptions.Stumble);
                ModLogger.Info($"[WINDOW-CLIMB] Climbed out {dropInMeters:0.0} m above the ground: sprained ankle.");
            }
            catch (System.Exception exception)
            {
                ModLogger.Error($"[WINDOW-CLIMB] The ankle sprain could not be applied: {exception}");
            }
        }

        // The first solid surface straight below a point at sill height: a porch roof under an upper window, else the ground.
        private static Vector3 FirstSurfaceBelow(Vector3 sillPoint)
        {
            Vector3 rayOrigin = sillPoint + Vector3.up * CLIMB_LANDING_RAY_LIFT;
            RaycastHit[] hits = Physics.RaycastAll(rayOrigin, Vector3.down, CLIMB_LANDING_RAY_METRES, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float nearestDistance = float.MaxValue;
            Vector3 landing = sillPoint;
            foreach (var hit in hits)
            {
                if (hit.collider == null || hit.collider.isTrigger) continue;
                if (hit.collider.transform.root.name.Contains("CHARACTER_FPSPlayer")) continue;
                if (hit.distance >= nearestDistance) continue;
                nearestDistance = hit.distance;
                landing = hit.point;
            }
            return landing;
        }

        // In on to the room's floor below its window, facing into the room.
        private static void ClimbIn(string instanceId, int roomWindow, int aperture)
        {
            if (SeamlessInteriorsMod.s_IsPlayerInsideClone) return;
            var instance = FindActiveInstance(instanceId);
            if (instance == null || !OnDemandBuild.IsBuiltAndReadyForPlay(instance)) return;
            InteriorWindowOpening opening = default(InteriorWindowOpening);
            bool found = false;
            foreach (var outsideInBuilding in SeamlessInteriorsMod.s_OutsideInBuildings)
            {
                if (outsideInBuilding == null || outsideInBuilding.InstanceId != instanceId || aperture < 0 || aperture >= outsideInBuilding.ApertureOpenings.Count) continue;
                opening = outsideInBuilding.ApertureOpenings[aperture];
                found = true;
                break;
            }
            if (!found) return;

            Vector3 inward = new Vector3(-opening.Outward.x, 0f, -opening.Outward.z).normalized;
            Vector3 sillPoint = opening.GlassCenter - opening.Up * (opening.Height * 0.5f) + inward * CLIMB_LANDING_METRES;
            Quaternion facing = Quaternion.LookRotation(inward, Vector3.up);

            SeamlessInteriorsMod.NotifyPortalUsed();
            PortalMagicPatch.EnterRoomAt(instance, () => FirstSurfaceBelow(sillPoint), spawnPosition => facing, "climbed in through a window");
        }
    }
}
