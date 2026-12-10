using Il2Cpp;
using Il2CppTLD.Interactions;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Cleaning a window by hand: a thin collider with the game's TimedHoldInteraction sits in front of each frosted window and writes to the shared frost record.

        private const float CLEAN_WINDOW_HOLD_SECONDS = 2f;
        private const float CLEAN_TARGET_PROUD = 0.03f;   // in front of the glass, toward the player
        private const float CLEAN_TARGET_DEPTH = 0.04f;
        // Only the right button cleans; a window that does not open says just that.
        private const string CLEAN_WINDOW_HOVER = "Hold right mouse to clean";
        private const string CLEAN_WINDOW_HOLD = "Cleaning";
        private const string OPEN_WINDOW_HOVER = "Open window", CLOSE_WINDOW_HOVER = "Close window";
        // The second line under a window's open and close text.
        private const string OPEN_WINDOW_HOVER_WITH_CLEAN = OPEN_WINDOW_HOVER + RIGHT_CLEAN_HINT, CLOSE_WINDOW_HOVER_WITH_CLEAN = CLOSE_WINDOW_HOVER + RIGHT_CLEAN_HINT;
        private const string RIGHT_CLEAN_HINT = "\nHold right mouse to clean";

        // The cleaning sound follows the progress ring: a cloth loop at a quarter level that fades over the hold's last quarter second and stops at once on release.
        private const string CLEAN_WINDOW_SOUND = "Play_RepairingCloth";
        private const float CLEAN_WINDOW_SOUND_GAIN = 0.25f;
        private const float CLEAN_WINDOW_SOUND_FADE_SECONDS = 0.25f;

        public static bool IsCleanWindowsByHandEnabled => s_PrefCleanWindowsByHand?.Value ?? true;

        private class CleanTarget
        {
            public GameObject GameObject;
            public bool Inside;     // a room window (index into s_WindowPortalOpenings) or a building window
            public int Index;
            public bool CleanOnly;  // over a hall window's whole glass: its sashes have targets of their own
            public int StateId = -1;  // the open state its hold toggles, when not its window's (hall casement)
            public TimedHoldInteraction Hold;
            public bool Cancelled;  // this hold was let go of; its end must not clean
            public uint SoundId;    // the playing sound, 0 when silent
            public bool SoundFading;
            public bool Frosted = true;
            public string HoverShown;   // the hover text last given to its hold
            public bool RightHeld;  // this hold was started with the right button: it cleans, whatever the window
            public Vector3 Position;
            public readonly List<Collider> Doors = new List<Collider>();   // door colliders over this glass
        }

        private static readonly List<CleanTarget> s_CleanTargets = new List<CleanTarget>();
        private const float CLEAN_STATE_SECONDS = 0.25f;
        private static float s_CleanStateNextAt;
        // The target whose hold is running, if any.
        private static CleanTarget s_CleanHeldTarget;
        private static string s_CleanTargetsKey;
        // After an error the clean targets are rebuilt a few times before the feature stays off for the session.
        private const int CLEAN_TARGETS_MAXIMUM_FAILURES = 5;
        private const float CLEAN_TARGETS_RETRY_SECONDS = 3f;
        // Errors this far apart (seconds without one) count as separate; the count starts over.
        private const float CLEAN_TARGETS_HEALTHY_SECONDS = 60f;
        private static int s_CleanTargetsFailureCount;
        private static float s_CleanTargetsHealthyAt;
        private static float s_CleanTargetsRetryAt;

        // Every frame from OnUpdate. Rebuilds only when what is dressed changes; otherwise it is one
        // bool per window.
        private static void TickWindowClearing()
        {
            long perf = PerfProbe.Begin();
            try { TickWindowClearingTimed(); } finally { PerfProbe.End(PerfProbe.Section.CoverClean, perf); }
        }

        private static void TickWindowClearingTimed()
        {
            if (s_CleanTargetsFailureCount >= CLEAN_TARGETS_MAXIMUM_FAILURES || Time.realtimeSinceStartup < s_CleanTargetsRetryAt) return;
            try
            {
                string key = CleanTargetsKey();
                if (key != s_CleanTargetsKey)
                {
                    DestroyCleanTargets();
                    s_CleanTargetsKey = key;
                    if (key != null) BuildCleanTargets();
                }

                TickDoorWindowCleanKey();
                GuardCleanTargetFromDoor();
                TickRightClickClean();

                // Which windows can be wiped changes slowly: asked four times a second, not every frame
                // for every window (27 at the farmhouse; the walk was the feature's largest steady cost).
                float now = Time.realtimeSinceStartup;
                if (now >= s_CleanStateNextAt)
                {
                    s_CleanStateNextAt = now + CLEAN_STATE_SECONDS;
                    for (int index = 0; index < s_CleanTargets.Count; index++)
                    {
                        var cleanTarget = s_CleanTargets[index];
                        if (!IsAliveDirect(cleanTarget.GameObject)) { s_CleanTargetsKey = null; return; }   // gone with its scene: rebuild next frame
                        bool frosted = cleanTarget.Inside ? !IsWindowPaneCleared(cleanTarget.Index) : !IsWindowCleaned(s_OutsideInInstanceId, cleanTarget.Index);
                        // A window frosting over again can be wiped before it is full.
                        if (cleanTarget.Inside && WindowCoverLayers && !frosted) { float frostCover, snowCover; GetRoomPaneCover(cleanTarget.Index, out frostCover, out snowCover); frosted = frostCover >= 0.2f; }
                        // Outside, a window wiped from inside still has its snow to wipe.
                        if (!cleanTarget.Inside && WindowCoverLayers && !frosted) { float frostCover, snowCover; GetWindowCover(s_OutsideInInstanceId, cleanTarget.Index, false, out frostCover, out snowCover); frosted = frostCover >= 0.2f || (snowCover > 0.02f && !IsApertureBroken(cleanTarget.Index)); }
                        // An open window's snow outside can be wiped from inside.
                        bool sash = IsSashTarget(cleanTarget);
                        if (sash && !frosted && IsAnySashOpen(cleanTarget.Index)) { float frostCover, snowCover; GetRoomPaneCover(cleanTarget.Index, out frostCover, out snowCover); frosted = snowCover > 0.02f; }
                        // A window that opens keeps its target, frosted or not.
                        bool shown = frosted || sash;
                        if (cleanTarget.GameObject.activeSelf != shown) cleanTarget.GameObject.SetActive(shown);
                        cleanTarget.Frosted = frosted;
                        if (sash) SetSashHoldText(cleanTarget);
                        else SetCleanHoverText(cleanTarget);
                    }
                }

                // Every frame, only the window being wiped.
                var held = s_CleanHeldTarget;
                if (held != null && IsAliveDirect(held.GameObject))
                {
                    var cleanTarget = held;
                    bool frosted = cleanTarget.Frosted;

                    // The interact button does not clean: on a window that does not open its hold stops at once.
                    if (!cleanTarget.RightHeld && !IsSashTarget(cleanTarget) && cleanTarget.Hold != null && cleanTarget.Hold.IsActive)
                    {
                        cleanTarget.Cancelled = true;
                        cleanTarget.Hold.CancelHold();
                    }

                    // Letting go cancels the hold, using the game's own interact release, since its hold does not cancel on release by itself.
                    bool released = cleanTarget.RightHeld ? !Input.GetMouseButton(RIGHT_MOUSE_BUTTON) : InputManager.GetInteractReleased(cleanTarget.Hold);
                    if ((frosted || IsSashTarget(cleanTarget)) && cleanTarget.Hold != null && cleanTarget.Hold.IsActive && released)
                    {
                        cleanTarget.Cancelled = true;
                        cleanTarget.Hold.CancelHold();
                    }

                    // The sound's fade starts so that it ends with the ring.
                    if (cleanTarget.SoundId != 0 && !cleanTarget.SoundFading && cleanTarget.Hold != null && cleanTarget.Hold.IsActive
                        && cleanTarget.Hold.m_Timer >= cleanTarget.Hold.HoldTime - CLEAN_WINDOW_SOUND_FADE_SECONDS)
                    {
                        cleanTarget.SoundFading = true;
                        try { AkSoundEngine.StopPlayingID(cleanTarget.SoundId, (int)(CLEAN_WINDOW_SOUND_FADE_SECONDS * 1000f), AkCurveInterpolation.AkCurveInterpolation_Linear); } catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-CLEAN] AkSoundEngine.StopPlayingID failed", exception); }
                    }
                }
                if (s_CleanTargetsFailureCount > 0 && Time.realtimeSinceStartup >= s_CleanTargetsHealthyAt) s_CleanTargetsFailureCount = 0;
            }
            catch (System.Exception exception)
            {
                // Wait before the next try rather than throw every frame; the windows keep working.
                s_CleanTargetsFailureCount++;
                s_CleanTargetsRetryAt = Time.realtimeSinceStartup + CLEAN_TARGETS_RETRY_SECONDS;
                s_CleanTargetsHealthyAt = Time.realtimeSinceStartup + CLEAN_TARGETS_HEALTHY_SECONDS;
                try { DestroyCleanTargets(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[WINDOW-CLEAN] DestroyCleanTargets failed", cleanupException); }
                s_CleanTargetsKey = null;
                ModLogger.Error($"[WINDOW-CLEAN] Error {s_CleanTargetsFailureCount} of {CLEAN_TARGETS_MAXIMUM_FAILURES}{(s_CleanTargetsFailureCount >= CLEAN_TARGETS_MAXIMUM_FAILURES ? ", window cleaning is off until the game restarts" : ", trying again")}: {exception}");
            }
        }

        // A door trigger behind the wall would win the crosshair, so it is switched off while the crosshair rests on a clean target.
        private const float CLEAN_DOOR_GUARD_REACH = 4f;
        private static Collider s_CleanDoorSuppressed;

        private static void GuardCleanTargetFromDoor()
        {
            Collider door = null;
            bool onTarget = false;
            Camera main = GameManager.GetMainCamera();
            // No wipeable window within reach: no ray (plain float math, from where each target was put).
            bool near = false;
            bool mainAlive = IsAliveDirect(main);
            if (mainAlive)
            {
                Vector3 eye = main.transform.position;
                float reach = CLEAN_DOOR_GUARD_REACH * CLEAN_DOOR_GUARD_REACH;
                foreach (var cleanTarget in s_CleanTargets)
                {
                    // Distance first: the engine reads below leave garbage, so only near targets pay them.
                    float deltaX = cleanTarget.Position.x - eye.x, deltaY = cleanTarget.Position.y - eye.y, deltaZ = cleanTarget.Position.z - eye.z;
                    if (deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ >= reach) continue;
                    if (!IsAliveDirect(cleanTarget.GameObject) || !cleanTarget.GameObject.activeSelf) continue;
                    near = true; break;
                }
            }
            if (mainAlive && near)
            {
                Transform mainTransform = main.transform;
                var hits = Physics.RaycastAll(mainTransform.position, mainTransform.forward, CLEAN_DOOR_GUARD_REACH, ~0, QueryTriggerInteraction.Collide);
                float target = float.MaxValue, solid = float.MaxValue;
                foreach (var hit in hits)
                {
                    var collider = hit.collider;
                    if (!IsAliveDirect(collider)) continue;
                    float distance = hit.distance;   // read once: each engine read leaves garbage (NoGarbageMath.cs)
                    if (collider.name.StartsWith("SI_CleanWindow_")) { if (distance < target) target = distance; }
                    else if (!collider.isTrigger && collider.gameObject.layer != vp_Layer.Player && distance < solid) solid = distance;
                }
                onTarget = target < solid;
                if (onTarget && !IsAliveDirect(s_CleanDoorSuppressed))
                    foreach (var hit in hits)
                        if (hit.collider != null && hit.collider.isTrigger && hit.distance > target && hit.collider.GetComponent<LoadScene>() != null) { door = hit.collider; break; }
            }

            if (!onTarget && IsAliveDirect(s_CleanDoorSuppressed)) ReleaseCleanDoor();
            if (door != null) { door.enabled = false; s_CleanDoorSuppressed = door; }
        }

        private static void ReleaseCleanDoor()
        {
            if (s_CleanDoorSuppressed != null && !s_DoorWindowCleanDoors.Contains(s_CleanDoorSuppressed)) s_CleanDoorSuppressed.enabled = true;
            s_CleanDoorSuppressed = null;
        }

        // A door's window sits inside the door's own collider, so a key turns those doors over to cleaning and pressing it again gives them back.
        private static bool s_DoorWindowCleanMode;
        private static readonly List<Collider> s_DoorWindowCleanDoors = new List<Collider>();

        private static void TickDoorWindowCleanKey()
        {
            KeyCode key = s_PrefDoorWindowCleanKey?.Value ?? KeyCode.Z;
            if (key == KeyCode.None || !Input.GetKeyDown(key)) return;
            bool anyDoorGlass = false;
            foreach (var cleanTarget in s_CleanTargets) if (cleanTarget.Doors.Count > 0) { anyDoorGlass = true; break; }
            if (!anyDoorGlass && !s_DoorWindowCleanMode) return;

            SetDoorWindowCleanMode(!s_DoorWindowCleanMode);
            s_LightingModeMessage = s_DoorWindowCleanMode ? "Door windows: cleaning" : "Doors: enter and exit";
            s_LightingModeMessageTimer = 2.5f;
        }

        private static void SetDoorWindowCleanMode(bool on)
        {
            ReleaseCleanDoor();
            foreach (var door in s_DoorWindowCleanDoors) if (door != null) door.enabled = true;
            s_DoorWindowCleanDoors.Clear();
            s_DoorWindowCleanMode = on;
            if (!on) return;
            foreach (var cleanTarget in s_CleanTargets)
                foreach (var door in cleanTarget.Doors)
                    if (door != null && door.enabled && !s_DoorWindowCleanDoors.Contains(door)) { door.enabled = false; s_DoorWindowCleanDoors.Add(door); }
        }

        // The doors (LoadScene) whose collider covers this target's glass. Community Hall's is a 13 cm slab
        // 8 cm in front of the target, so the search reaches 30 cm either side of the glass.
        private const float DOOR_OVER_GLASS_REACH = 0.3f;

        private static void FindDoorsOverGlass(CleanTarget target, BoxCollider box)
        {
            var half = new Vector3(box.size.x * 0.5f, box.size.y * 0.5f, DOOR_OVER_GLASS_REACH);
            var hits = Physics.OverlapBox(target.Position, half, target.GameObject.transform.rotation, ~0, QueryTriggerInteraction.Collide);
            foreach (var collider in hits)
                if (collider != null && collider != box && collider.GetComponent<LoadScene>() != null && !target.Doors.Contains(collider)) target.Doors.Add(collider);
        }

        // What the targets are built for: null when there is nothing to clean or the setting is off.
        private static string CleanTargetsKey()
        {
            if (!IsCleanWindowsByHandEnabled) return null;
            if (s_WindowPortalInstanceId != null && s_WindowPortalOpenings.Count > 0)
            {
                Vector3 firstGlassCenter = s_WindowPortalOpenings[0].GlassCenter;
                return "in:" + s_WindowPortalInstanceId + ":" + s_WindowPortalOpenings.Count + ":" + firstGlassCenter.x.ToString("F2") + "," + firstGlassCenter.z.ToString("F2");
            }
            if (s_OutsideInInstanceId != null && s_OutsideInBorrowed && s_OutsideInApertures.Count > 0)
            {
                Vector3 firstApertureCenter = s_OutsideInApertures[0].Center;
                return "out:" + s_OutsideInInstanceId + ":" + s_OutsideInApertures.Count + ":" + firstApertureCenter.x.ToString("F2") + "," + firstApertureCenter.z.ToString("F2");
            }
            return null;
        }

        private static void BuildCleanTargets()
        {
            if (s_CleanTargetsKey.StartsWith("in:"))
            {
                for (int index = 0; index < s_WindowPortalOpenings.Count; index++)
                {
                    var opening = s_WindowPortalOpenings[index];
                    float glassWidth = opening.GlassWidth > 0f ? opening.GlassWidth : opening.Width;
                    float glassHeight = opening.GlassHeight > 0f ? opening.GlassHeight : opening.Height;
                    // On the window that gets cleaned: where its frost stands, not the
                    // glass behind it. The hangar's doors put it 14 cm behind a frame or 28 cm in the air.
                    Vector3 targetCenter = opening.GlassCenter + opening.Outward * opening.CoverOut;
                    int window = index < s_WindowPortalSpot.Count ? s_WindowPortalSpot[index] : -1;
                    if (CleansLowerThirdOnly(s_WindowPortalInstanceId, window)) LowerThird(ref targetCenter, ref glassHeight, opening.Up);
                    // The room side of the glass: against Outward.
                    var glassTarget = AddCleanTarget(true, index, targetCenter - opening.Outward * CLEAN_TARGET_PROUD, opening.Outward, opening.Up, glassWidth, glassHeight);
                    if (IsHallWindow(opening))
                    {
                        // The whole glass only cleans; the low row and the casement each open from their own target.
                        if (glassTarget != null) glassTarget.CleanOnly = true;
                        AddHallLowRowTarget(index);
                        AddHallCasementTarget(index);
                    }
                }
            }
            else
            {
                for (int index = 0; index < s_OutsideInApertures.Count; index++)
                {
                    var aperture = s_OutsideInApertures[index];
                    Vector3 apertureCenter = aperture.Center; float apertureHeight = aperture.Height;
                    if (CleansLowerThirdOnly(s_OutsideInInstanceId, index)) LowerThird(ref apertureCenter, ref apertureHeight, aperture.Up);
                    AddCleanTarget(false, index, apertureCenter + aperture.Outward * CleanTargetProud(apertureCenter, aperture.Outward), aperture.Outward, aperture.Up, aperture.Width, apertureHeight);
                }
            }

            if (s_DebugBounds)
                ModLogger.Info($"[WINDOW-CLEAN] {s_CleanTargetsKey}: {s_CleanTargets.Count} clean-window targets.");
        }

        // A solid face in front of the glass puts the clean target just in front of it, so the game's ray reaches it.
        private const float CLEAN_TARGET_PROBE = 0.5f, CLEAN_TARGET_WALL_REACH = 0.2f;

        private static float CleanTargetProud(Vector3 glass, Vector3 outward)
        {
            float proud = CLEAN_TARGET_PROUD;
            foreach (var hit in Physics.RaycastAll(glass + outward * CLEAN_TARGET_PROBE, -outward, CLEAN_TARGET_PROBE + 0.01f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == null || hit.collider.name.StartsWith("SI_CleanWindow_")) continue;
                if (hit.collider.gameObject.layer == vp_Layer.Player) continue;
                float front = CLEAN_TARGET_PROBE - hit.distance;
                // Further out it is a porch post or a rail, not the wall over the glass.
                if (front > CLEAN_TARGET_WALL_REACH) continue;
                if (front + CLEAN_TARGET_DEPTH * 0.5f + 0.005f > proud) proud = front + CLEAN_TARGET_DEPTH * 0.5f + 0.005f;
            }
            return proud;
        }

        private static float CleanTargetProudOutside(ShellAperture aperture) { return CleanTargetProud(aperture.Center, aperture.Outward); }

        // How far up a window listed in WindowsCleanedLowerThirdOnly can be cleaned.
        internal const float CLEAN_REACH_FRACTION = 1f / 3f;

        // By the building's window index, as the row lists them.
        internal static bool CleansLowerThirdOnly(string instanceId, int window)
        {
            if (instanceId == null || window < 0) return false;
            foreach (var config in SupportedInteriors)
            {
                if (config == null || config.ResolvedInstanceId != instanceId) continue;
                BuildingWindowOverride row;
                if (!TryGetBuildingWindowOverride(config.ExteriorShellPrefabName, out row) || row.WindowsCleanedLowerThirdOnly == null) return false;
                return System.Array.IndexOf(row.WindowsCleanedLowerThirdOnly, window) >= 0;
            }
            return false;
        }

        // A clean box over the glass's lowest third only.
        private static void LowerThird(ref Vector3 center, ref float height, Vector3 up)
        {
            float low = height * CLEAN_REACH_FRACTION;
            center -= up * ((height - low) * 0.5f);
            height = low;
        }

        private static CleanTarget AddCleanTarget(bool inside, int index, Vector3 center, Vector3 outward, Vector3 up, float width, float height)
        {
            if (width <= 0.05f || height <= 0.05f) return null;

            var gameObject = new GameObject((inside ? "SI_CleanWindow_Room_" : "SI_CleanWindow_Building_") + index);
            // Still found by the interaction ray, but the player walks through it: on InteractiveProp
            // the box stood out of a corridor window and blocked the way.
            gameObject.layer = vp_Layer.InteractivePropNoCollidePlayer;
            gameObject.transform.position = center;
            gameObject.transform.rotation = Quaternion.LookRotation(outward, up);

            // Registered here, so the quarter level can be set on it before its first sound.
            try { AkSoundEngine.RegisterGameObj(gameObject, gameObject.name); } catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-CLEAN] AkSoundEngine.RegisterGameObj failed", exception); }

            var box = gameObject.AddComponent<BoxCollider>();
            box.size = new Vector3(width, height, CLEAN_TARGET_DEPTH);

            // Set before Start runs, which copies the defaults into the live values.
            var hold = gameObject.AddComponent<TimedHoldInteraction>();
            hold.m_DefaultHoverText = new LocalizedString { m_LocalizationID = CLEAN_WINDOW_HOVER };
            hold.m_DefaultHoldText = new LocalizedString { m_LocalizationID = CLEAN_WINDOW_HOLD };
            hold.m_DefaultHoldTime = CLEAN_WINDOW_HOLD_SECONDS;

            var target = new CleanTarget { GameObject = gameObject, Inside = inside, Index = index, Hold = hold, Position = center };
            System.Action<BaseInteraction> begin = (baseInteraction) => { target.Cancelled = false; s_CleanHeldTarget = target; if (target.RightHeld) StartCleanSound(target); };
            System.Action<BaseInteraction> cancelled = (baseInteraction) => { target.Cancelled = true; StopCleanSound(target); if (s_CleanHeldTarget == target) s_CleanHeldTarget = null; EndRightClean(target); };
            System.Action<BaseInteraction> done = (baseInteraction) => { StopCleanSound(target); OnWindowCleanedByHand(target); if (s_CleanHeldTarget == target) s_CleanHeldTarget = null; EndRightClean(target); s_CleanStateNextAt = 0f; };
            hold.AddEventCallback(InteractionEventType.HoldBegin, begin);
            hold.AddEventCallback(InteractionEventType.HoldCancelled, cancelled);
            hold.AddEventCallback(InteractionEventType.HoldEnd, done);

            FindDoorsOverGlass(target, box);
            HideSoundSpheresFromRays(target, box);
            s_CleanTargets.Add(target);
            return target;
        }

        // A sound sphere with a Rigidbody in front of a target goes to Ignore Raycast while the targets stand, so the crosshair reaches the window.
        private const int IGNORE_RAYCAST_LAYER = 2;
        private const float SOUND_SPHERE_REACH = 0.6f;
        private static readonly List<Collider> s_CleanSoundSpheres = new List<Collider>();
        private static readonly List<int> s_CleanSoundSphereLayers = new List<int>();

        private static void HideSoundSpheresFromRays(CleanTarget target, BoxCollider box)
        {
            var half = new Vector3(box.size.x * 0.5f, box.size.y * 0.5f, SOUND_SPHERE_REACH);
            foreach (var collider in Physics.OverlapBox(target.Position, half, target.GameObject.transform.rotation, ~0, QueryTriggerInteraction.Ignore))
            {
                if (collider == null || collider.isTrigger || collider.gameObject.layer == IGNORE_RAYCAST_LAYER || s_CleanSoundSpheres.Contains(collider)) continue;
                if (collider.GetComponent<AkAmbient>() == null) continue;
                s_CleanSoundSpheres.Add(collider);
                s_CleanSoundSphereLayers.Add(collider.gameObject.layer);
                collider.gameObject.layer = IGNORE_RAYCAST_LAYER;
            }
        }

        private static void RestoreSoundSpheres()
        {
            for (int index = 0; index < s_CleanSoundSpheres.Count; index++)
                if (s_CleanSoundSpheres[index] != null) s_CleanSoundSpheres[index].gameObject.layer = s_CleanSoundSphereLayers[index];
            s_CleanSoundSpheres.Clear();
            s_CleanSoundSphereLayers.Clear();
        }

        private static void StartCleanSound(CleanTarget target)
        {
            try
            {
                StopCleanSound(target);
                if (target.GameObject == null) return;
                Camera main = GameManager.GetMainCamera();
                var listener = main != null ? main.GetComponent<AkAudioListener>() : null;
                if (listener != null) AkSoundEngine.SetGameObjectOutputBusVolume(target.GameObject, listener.gameObject, CLEAN_WINDOW_SOUND_GAIN);
                target.SoundFading = false;
                target.SoundId = GameAudioManager.PlaySound(CLEAN_WINDOW_SOUND, target.GameObject);
            }
            catch (System.Exception exception)
            {
                // The hold works without its sound.
                ModLogger.Warning($"[WINDOW-CLEAN] The cleaning sound could not play: {exception.Message}");
            }
        }

        private static void StopCleanSound(CleanTarget target)
        {
            if (target == null || target.SoundId == 0) return;
            // Already fading out with the ring: let the fade finish.
            if (!target.SoundFading)
            {
                try { AkSoundEngine.StopPlayingID(target.SoundId, 50, AkCurveInterpolation.AkCurveInterpolation_Linear); } catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-CLEAN] AkSoundEngine.StopPlayingID failed", exception); }
            }
            target.SoundId = 0;
            target.SoundFading = false;
        }

        private static void OnWindowCleanedByHand(CleanTarget target)
        {
            // HoldEnd also fires when a hold is cancelled (seen live: let go, and the window cleaned
            // anyway). Only a hold that ran its full time cleans.
            if (target.Cancelled || (target.Hold != null && target.Hold.NormalizedProgress < 0.98f))
            {
                target.Cancelled = false;
                return;
            }
            // On a window that opens, the interact hold opens or shuts it; the right button cleans.
            if (IsSashTarget(target) && !target.RightHeld)
            {
                ToggleWindowOpen(TargetState(target), target.GameObject);
                SetSashHoldText(target);
                return;
            }
            CleanTargetNow(target);
        }

        private static void CleanTargetNow(CleanTarget target)
        {
            try
            {
                string id;
                if (target.Inside)
                {
                    id = s_WindowPortalInstanceId;
                    SetWindowPaneCleared(target.Index, true);
                    // Through an open window the snow outside is in reach too.
                    if (IsAnySashOpen(target.Index))
                    {
                        int window = target.Index < s_WindowPortalSpot.Count ? s_WindowPortalSpot[target.Index] : -1;
                        if (window >= 0) ClearWindowSnow(id, window, false);
                        else ClearWindowSnow(id, target.Index, true);
                        MarkWindowCoverDirty();
                    }
                }
                else
                {
                    id = s_OutsideInInstanceId;
                    SetWindowCleaned(id, target.Index, true);
                    ClearWindowSnow(id, target.Index, false);
                }
                if (target.GameObject != null) target.GameObject.SetActive(false);
                // A cleaned door window gives its door straight back.
                if (s_DoorWindowCleanMode && target.Doors.Count > 0)
                {
                    SetDoorWindowCleanMode(false);
                    s_LightingModeMessage = "Doors: enter and exit";
                    s_LightingModeMessageTimer = 2.5f;
                }

                ModLogger.Info($"[WINDOW-CLEAN] {id}: {(target.Inside ? "room" : "building")} window {target.Index} cleaned by hand.");
            }
            catch (System.Exception exception)
            {
                ModLogger.Warning($"[WINDOW-CLEAN] The window could not be cleaned: {exception.Message}");
            }
        }

        private static bool IsSashTarget(CleanTarget target) { return target.Inside && !target.CleanOnly && SashOfState(TargetState(target)) != null; }

        private static int TargetState(CleanTarget target) { return target.StateId >= 0 ? target.StateId : target.Index; }

        // The ring's text and time follow what the hold will do to the window.
        private static void SetSashHoldText(CleanTarget target)
        {
            if (target.Hold == null || target.RightHeld) return;
            bool open = IsRoomWindowOpen(s_WindowPortalInstanceId, TargetState(target));
            string text = open ? "Closing" : "Opening";
            if (target.Hold.HoldText != text) target.Hold.HoldText = text;
            string hover = open ? CLOSE_WINDOW_HOVER_WITH_CLEAN : OPEN_WINDOW_HOVER_WITH_CLEAN;
            SetTargetHover(target, hover);
            if (target.Hold.HoldTime != SASH_OPEN_HOLD_SECONDS) target.Hold.HoldTime = SASH_OPEN_HOLD_SECONDS;
        }

        // The right button cleans: pressed on a frosted window with nothing in hand it starts the window's own hold, so the game's ring fills as for the interact button.
        private const float RIGHT_CLEAN_REACH = 2.5f;
        private const int RIGHT_MOUSE_BUTTON = 1;
        private static CleanTarget s_RightCleanTarget;
        private static int s_RightCleanStartFrame;
        // The hold the right button runs: the window's own, or one borrowed from a climb or sash-close target in front of it.
        private static TimedHoldInteraction s_RightCleanHold;
        private static object s_RightCleanBorrowedFrom;
        private static System.Action s_RightCleanRestore;

        private static void TickRightClickClean()
        {
            if (s_RightCleanTarget != null)
            {
                // Letting go of the right button stops a borrowed hold; the window's own hold stops in the clean tick.
                if (s_RightCleanBorrowedFrom != null && s_RightCleanHold != null && s_RightCleanHold.IsActive && !Input.GetMouseButton(RIGHT_MOUSE_BUTTON))
                    s_RightCleanHold.CancelHold();
                // The cancel's own events may have ended the clean already.
                if (s_RightCleanTarget == null) return;
                // A hold that never ran, or ended without its events, frees the right button again.
                if (Time.frameCount > s_RightCleanStartFrame && (s_RightCleanHold == null || !s_RightCleanHold.IsActive))
                {
                    ModLogger.Info("[WINDOW-CLEAN] Right-button hold ended without finishing.");
                    EndRightClean(s_RightCleanTarget);
                }
                return;
            }
            if (!Input.GetMouseButtonDown(RIGHT_MOUSE_BUTTON) || !HandsEmptyForCleaning()) return;
            var playerManager = GameManager.GetPlayerManagerComponent();
            if (playerManager == null) return;
            // The target the game's own crosshair shows, so the hover text and the right button always agree.
            GameObject underCrosshair = playerManager.GetInteractiveObjectUnderCrosshairs(RIGHT_CLEAN_REACH);
            if (underCrosshair == null) return;
            CleanTarget aimed = null;
            foreach (var cleanTarget in s_CleanTargets) if (cleanTarget.GameObject == underCrosshair) { aimed = cleanTarget; break; }
            // A climb or sash-close target stands in front of an open window: its own hold cleans the window, as the game only runs the hold under the crosshair.
            TimedHoldInteraction hold = null;
            object borrowedFrom = null;
            System.Action restore = null;
            if (aimed == null) aimed = CleanTargetInFrontOf(underCrosshair, out hold, out borrowedFrom, out restore);
            else hold = aimed.Hold;
            if (aimed == null || !aimed.Frosted || hold == null || hold.IsActive || aimed.Hold == null || aimed.Hold.IsActive) return;

            aimed.RightHeld = true;
            s_RightCleanTarget = aimed;
            s_RightCleanBorrowedFrom = borrowedFrom;
            s_RightCleanRestore = restore;
            s_RightCleanHold = hold;
            hold.HoldText = CLEAN_WINDOW_HOLD;
            hold.HoldTime = CLEAN_WINDOW_HOLD_SECONDS;
            s_RightCleanStartFrame = Time.frameCount;
            if (borrowedFrom != null) StartCleanSound(aimed);
            playerManager.SetCurrentInteraction(hold.Cast<IInteraction>());
            hold.BeginHold();
            ModLogger.Info($"[WINDOW-CLEAN] Right-button hold on room window {aimed.Index}{(borrowedFrom != null ? " through the target in front of it" : "")}.");
        }

        // A right-button clean running on a window's own target: the game runs only the hold under the crosshair,
        // so no target may come up in front of it until the clean ends.
        private static bool RightCleanHoldsOwnTarget(int roomWindow)
        {
            var target = s_RightCleanTarget;
            return target != null && target.Inside && target.Index == roomWindow && s_RightCleanBorrowedFrom == null;
        }

        private static CleanTarget SashCleanTargetOf(int roomWindow)
        {
            foreach (var cleanTarget in s_CleanTargets)
                if (cleanTarget.Inside && cleanTarget.Index == roomWindow && cleanTarget.Frosted && IsSashTarget(cleanTarget)) return cleanTarget;
            return null;
        }

        private static CleanTarget CleanTargetInFrontOf(GameObject underCrosshair, out TimedHoldInteraction hold, out object borrowedFrom, out System.Action restore)
        {
            hold = null; borrowedFrom = null; restore = null;
            foreach (var climbTarget in s_ClimbTargets)
            {
                if (climbTarget.GameObject != underCrosshair || climbTarget.FromOutside) continue;
                var cleanTarget = SashCleanTargetOf(climbTarget.RoomWindow);
                if (cleanTarget == null) return null;
                hold = climbTarget.Hold; borrowedFrom = climbTarget;
                restore = () => RestoreClimbHold(climbTarget);
                return cleanTarget;
            }
            foreach (var closeTarget in s_SashCloseTargets)
            {
                if (closeTarget.GameObject != underCrosshair) continue;
                var cleanTarget = SashCleanTargetOf(closeTarget.Sash.Opening);
                if (cleanTarget == null) return null;
                hold = closeTarget.Hold; borrowedFrom = closeTarget;
                restore = () => RestoreSashCloseHold(closeTarget);
                return cleanTarget;
            }
            return null;
        }

        // A borrowed right-button hold ran out: the window behind it is cleaned when the hold was full.
        private static bool FinishBorrowedRightClean(object borrowedFrom, bool full)
        {
            var target = s_RightCleanTarget;
            if (target == null || borrowedFrom == null || s_RightCleanBorrowedFrom != borrowedFrom) return false;
            StopCleanSound(target);
            if (full) { CleanTargetNow(target); s_CleanStateNextAt = 0f; }
            EndRightClean(target);
            return true;
        }

        // After a right-button hold the held target's own texts and time come back.
        private static void EndRightClean(CleanTarget target)
        {
            if (target == null || !target.RightHeld) return;
            target.RightHeld = false;
            if (s_RightCleanTarget == target) s_RightCleanTarget = null;
            var restore = s_RightCleanRestore;
            bool borrowed = s_RightCleanBorrowedFrom != null;
            s_RightCleanBorrowedFrom = null;
            s_RightCleanRestore = null;
            s_RightCleanHold = null;
            // The state is already free, so a hold that was destroyed meanwhile only costs its own text.
            try
            {
                if (borrowed)
                {
                    StopCleanSound(target);
                    if (restore != null) restore();
                    return;
                }
                if (target.Hold == null || !IsAliveDirect(target.GameObject)) return;
                target.Hold.HoldTime = CLEAN_WINDOW_HOLD_SECONDS;
                target.Hold.HoldText = CLEAN_WINDOW_HOLD;
                if (IsSashTarget(target)) SetSashHoldText(target);
            }
            catch (System.Exception exception)
            {
                ModLogger.Error($"[WINDOW-CLEAN] The hold's own text could not be put back ({(borrowed ? "borrowed" : "own")} hold): {exception}");
            }
        }

        // A window that only cleans says so.
        private static void SetCleanHoverText(CleanTarget target) { SetTargetHover(target, CLEAN_WINDOW_HOVER); }

        // The game puts a hold's default text back on it, so the default changes with the live text.
        private static void SetTargetHover(CleanTarget target, string hover)
        {
            if (target.Hold == null || target.HoverShown == hover) return;
            target.HoverShown = hover;
            target.Hold.m_DefaultHoverText = new LocalizedString { m_LocalizationID = hover };
            target.Hold.HoverText = hover;
        }

        private static bool HandsEmptyForCleaning()
        {
            var playerManager = GameManager.GetPlayerManagerComponent();
            return playerManager != null && playerManager.m_ItemInHands == null;
        }


        private static void DestroyCleanTargets()
        {
            if (s_RightCleanTarget != null) StopCleanSound(s_RightCleanTarget);
            s_RightCleanTarget = null;
            RestoreSoundSpheres();
            SetDoorWindowCleanMode(false);
            s_CleanHeldTarget = null;
            s_CleanStateNextAt = 0f;
            for (int index = 0; index < s_CleanTargets.Count; index++)
            {
                StopCleanSound(s_CleanTargets[index]);
                var gameObject = s_CleanTargets[index].GameObject;
                if (gameObject == null) continue;
                try { AkSoundEngine.UnregisterGameObj(gameObject); } catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-CLEAN] AkSoundEngine.UnregisterGameObj failed", exception); }
                Object.Destroy(gameObject);
            }
            s_CleanTargets.Clear();
        }

        // The game's crosshair ray skips the targets' layer and finds them only when it hits nothing; the mask is read from PlayerManager.GetInteractiveObjectUnderCrosshairs.
        private const int CROSSHAIR_RAY_MASK = 0x83F9040;

        // Other walk-through targets of this mod the crosshair must find the same way (window climbs, blown-in snow).
        private static readonly List<GameObject> s_ExtraCrosshairTargets = new List<GameObject>();

        internal static GameObject CleanTargetBeforeCrosshairHit(float range, GameObject found)
        {
            if (s_CleanTargets.Count == 0 && s_ExtraCrosshairTargets.Count == 0) return found;
            try
            {
                Camera main = GameManager.GetMainCamera();
                if (main == null) return found;
                Ray ray = new Ray(main.transform.position, main.transform.forward);
                RaycastHit hit;
                if (!Physics.Raycast(ray, out hit, range, 1 << vp_Layer.InteractivePropNoCollidePlayer, QueryTriggerInteraction.Ignore)) return found;
                GameObject target = null;
                GameObject hitObject = hit.collider.gameObject;
                foreach (var cleanTarget in s_CleanTargets) if (cleanTarget.GameObject == hitObject) { target = hitObject; break; }
                // Unity's equality: the same object can come back in another wrapper, which List.Contains does not match.
                if (target == null) foreach (var extraTarget in s_ExtraCrosshairTargets) if (extraTarget == hitObject) { target = hitObject; break; }
                if (target == null || target == found) return found;
                RaycastHit gameHit;
                if (Physics.Raycast(ray, out gameHit, range, CROSSHAIR_RAY_MASK) && gameHit.distance < hit.distance) return found;
                return target;
            }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[WINDOW-CLEAN] CleanTargetBeforeCrosshairHit failed", exception); return found; }
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(PlayerManager), nameof(PlayerManager.GetInteractiveObjectUnderCrosshairs))]
    public class CleanTargetCrosshairPatch
    {
        public static void Postfix(float __0, ref GameObject __result)
        {
            __result = SeamlessInteriorsMod.CleanTargetBeforeCrosshairHit(__0, __result);
        }
    }
}
