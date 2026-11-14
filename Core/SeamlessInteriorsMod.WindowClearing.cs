using Il2Cpp;
using Il2CppTLD.Interactions;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── CLEANING A WINDOW BY HAND ───
        //
        // Owner, 2026-10-01: the player cleans one window at a time, and the mod remembers it. Every
        // frosted window the player can see the real view through gets an invisible target in front of
        // its glass: a thin box collider on the InteractiveProp layer carrying the game's own
        // TimedHoldInteraction, so the crosshair shows the game's hover prompt and the hold fills the
        // game's own progress ring. No injected class and no patch: the game finds the target by its
        // own raycast, and HoldEnd calls back into the mod.
        //
        // What the hold does goes through the shared frost record (WindowFrostState.cs), so a window
        // cleaned from inside is clean from outside and the other way round, and it is written with the
        // next game save. Inside, that is SetWindowPaneCleared, which also records room windows with no
        // window outside under their own number (1001-02). Outside, SetWindowCleaned on the building
        // window.
        //
        // A target exists only while its window is frosted, so a clean window offers nothing. The
        // targets follow whatever the mod has dressed: the room the player is in, or the one building
        // whose room is borrowed for its windows from outside. They are rebuilt when that changes and
        // removed when the "Clean windows by hand" setting is off.
        //
        // Run 2026-10-01: the prompt showed and a full hold cleaned the window (owner: "Cleaning also
        // works"). Changed the same day by his eye: no hover text, and letting go cancels.

        private const float CLEAN_WINDOW_HOLD_SECONDS = 2f;
        private const float CLEAN_TARGET_PROUD = 0.03f;   // in front of the glass, toward the player
        private const float CLEAN_TARGET_DEPTH = 0.04f;
        // No hover text (owner, 2026-10-01: "It's very annoying to be looking through even a frosted
        // window and have that pop up in the middle of your view"). The hold's own "Cleaning" says what
        // is happening once the player presses.
        private const string CLEAN_WINDOW_HOVER = "";
        private const string CLEAN_WINDOW_HOLD = "Cleaning";

        // THE SOUND FOLLOWS THE PROGRESS RING (owner, 2026-10-01: "I just want the sound to match the
        // progress bar"). Play_RepairingCloth, the game's sewing sound, picked by ear from four cloth
        // loops, at a quarter of its level from the window's own target (his pick, A/B against full).
        // It starts with the hold and fades out over the hold's last quarter second, so it ends when
        // the ring fills; letting go stops it at once.
        //
        // Tried first and REVERSED the same day: timing the hold to the sound. The event is a
        // shuffled container of 11 takes (1.37 to 2.96 s) that loops until stopped; Wwise reports
        // each take's length as it starts, and the first set the hold's time. The cleaning then ended
        // with the take, but the ring keeps the time the hold STARTED with, so it ended early or
        // late (traced: hold set to 1.72 s, ring still on 2 s; a long take made him let go at a full
        // ring and cancel). Knowing the take before the press meant starting the sound paused on aim,
        // which he judged too much machinery for the result. See HISTORY 2026-10-01.
        private const string CLEAN_WINDOW_SOUND = "Play_RepairingCloth";
        private const float CLEAN_WINDOW_SOUND_GAIN = 0.25f;
        private const float CLEAN_WINDOW_SOUND_FADE_SECONDS = 0.25f;

        public static bool IsCleanWindowsByHandEnabled => s_PrefCleanWindowsByHand?.Value ?? true;

        private class CleanTarget
        {
            public GameObject GameObject;
            public bool Inside;     // a room window (index into s_WindowPortalOpenings) or a building window
            public int Index;
            public int StateId = -1;  // the open state its hold toggles, when not its window's (hall casement)
            public TimedHoldInteraction Hold;
            public bool Cancelled;  // this hold was let go of; its end must not clean
            public uint SoundId;    // the playing sound, 0 when silent
            public bool SoundFading;
            public bool Frosted = true;
            public Vector3 Position;
            public readonly List<Collider> Doors = new List<Collider>();   // door colliders over this glass
        }

        private static readonly List<CleanTarget> s_CleanTargets = new List<CleanTarget>();
        private const float CLEAN_STATE_SECONDS = 0.25f;
        private static float s_CleanStateNextAt;
        // The target whose hold is running, if any.
        private static CleanTarget s_CleanHeldTarget;
        private static string s_CleanTargetsKey;
        private static bool s_CleanTargetsFailed;

        // Every frame from OnUpdate. Rebuilds only when what is dressed changes; otherwise it is one
        // bool per window.
        private static void TickWindowClearing()
        {
            long perf = PerfProbe.Begin();
            try { TickWindowClearingTimed(); } finally { PerfProbe.End(PerfProbe.Section.CoverClean, perf); }
        }

        private static void TickWindowClearingTimed()
        {
            if (s_CleanTargetsFailed) return;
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
                        if (!cleanTarget.Inside && WindowCoverLayers && !frosted) { float frostCover, snowCover; GetWindowCover(s_OutsideInInstanceId, cleanTarget.Index, false, out frostCover, out snowCover); frosted = frostCover >= 0.2f || snowCover > 0.02f; }
                        // An open window's snow outside can be wiped from inside.
                        bool sash = IsSashTarget(cleanTarget);
                        if (sash && !frosted && IsAnySashOpen(cleanTarget.Index)) { float frostCover, snowCover; GetRoomPaneCover(cleanTarget.Index, out frostCover, out snowCover); frosted = snowCover > 0.02f; }
                        // A window that opens keeps its target, frosted or not.
                        bool shown = frosted || sash;
                        if (cleanTarget.GameObject.activeSelf != shown) cleanTarget.GameObject.SetActive(shown);
                        cleanTarget.Frosted = frosted;
                        if (sash) SetSashHoldText(cleanTarget);
                    }
                }

                // Every frame, only the window being wiped.
                var held = s_CleanHeldTarget;
                if (held != null && IsAliveDirect(held.GameObject))
                {
                    var cleanTarget = held;
                    bool frosted = cleanTarget.Frosted;

                    // LETTING GO STOPS IT. The game's hold does not cancel on release by itself (its
                    // CanCancel answered true from a patch did nothing either); the lantern's does, so
                    // this one is made to. The game's own interact release, which follows the player's
                    // bindings; proven live with the fire release and the raw mouse button beside it,
                    // all three seeing the same release (2026-10-01).
                    if ((frosted || IsSashTarget(cleanTarget)) && cleanTarget.Hold != null && cleanTarget.Hold.IsActive && InputManager.GetInteractReleased(cleanTarget.Hold))
                    {
                        cleanTarget.Cancelled = true;
                        cleanTarget.Hold.CancelHold();
                    }

                    // The sound's fade starts so that it ends with the ring.
                    if (cleanTarget.SoundId != 0 && !cleanTarget.SoundFading && cleanTarget.Hold != null && cleanTarget.Hold.IsActive
                        && cleanTarget.Hold.m_Timer >= cleanTarget.Hold.HoldTime - CLEAN_WINDOW_SOUND_FADE_SECONDS)
                    {
                        cleanTarget.SoundFading = true;
                        try { AkSoundEngine.StopPlayingID(cleanTarget.SoundId, (int)(CLEAN_WINDOW_SOUND_FADE_SECONDS * 1000f), AkCurveInterpolation.AkCurveInterpolation_Linear); } catch { }
                    }
                }
            }
            catch (System.Exception exception)
            {
                // Retire on the first failure rather than throw every frame; the windows keep working.
                s_CleanTargetsFailed = true;
                try { DestroyCleanTargets(); } catch { }
                ModLogger.Warning($"[WINDOW-CLEAN] Turned off after an error: {exception.Message}");
            }
        }

        // A DOOR'S TRIGGER BEHIND THE WALL WINS THE CROSSHAIR. Trapper's door trigger is a 2 x 3 x 2 m box
        // that takes in the window beside the door, and the game chose it over the nearer target: a click
        // on the window went in (owner, 2026-10-13). While the crosshair rests on a target, a door trigger
        // further along the same line is switched off, and on again as soon as it does not.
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

        // A DOOR'S WINDOW SITS INSIDE THE DOOR'S OWN COLLIDER. Community Hall's front door: a solid
        // 1.6 x 3 x 2 m box around the glass, so the crosshair always found the door (owner, 2026-10-18).
        // His pick: a key turns those doors over to cleaning, and pressing it again gives them back.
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
                    // On the window that gets cleaned (owner, 2026-10-24): where its frost stands, not the
                    // glass behind it. The hangar's doors put it 14 cm behind a frame or 28 cm in the air.
                    Vector3 targetCenter = opening.GlassCenter + opening.Outward * opening.CoverOut;
                    int window = index < s_WindowPortalSpot.Count ? s_WindowPortalSpot[index] : -1;
                    if (CleansLowerThirdOnly(s_WindowPortalInstanceId, window)) LowerThird(ref targetCenter, ref glassHeight, opening.Up);
                    // The room side of the glass: against Outward.
                    AddCleanTarget(true, index, targetCenter - opening.Outward * CLEAN_TARGET_PROUD, opening.Outward, opening.Up, glassWidth, glassHeight);
                    if (IsHallWindow(opening)) AddHallCasementTarget(index);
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

        // The farmhouse's collider runs flat over its windows 10 cm out from the glass, and the target behind
        // it was never reached by the game's ray (owner, 2026-10-13). A solid face in front of the glass puts
        // the target just in front of it.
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
            // the box stood out of a corridor window and blocked the way (Milton F3, 2026-10-09).
            gameObject.layer = vp_Layer.InteractivePropNoCollidePlayer;
            gameObject.transform.position = center;
            gameObject.transform.rotation = Quaternion.LookRotation(outward, up);

            // Registered here, so the quarter level can be set on it before its first sound.
            try { AkSoundEngine.RegisterGameObj(gameObject, gameObject.name); } catch { }

            var box = gameObject.AddComponent<BoxCollider>();
            box.size = new Vector3(width, height, CLEAN_TARGET_DEPTH);

            // Set before Start runs, which copies the defaults into the live values.
            var hold = gameObject.AddComponent<TimedHoldInteraction>();
            hold.m_DefaultHoverText = new LocalizedString { m_LocalizationID = CLEAN_WINDOW_HOVER };
            hold.m_DefaultHoldText = new LocalizedString { m_LocalizationID = CLEAN_WINDOW_HOLD };
            hold.m_DefaultHoldTime = CLEAN_WINDOW_HOLD_SECONDS;

            var target = new CleanTarget { GameObject = gameObject, Inside = inside, Index = index, Hold = hold, Position = center };
            System.Action<BaseInteraction> begin = (baseInteraction) => { target.Cancelled = false; s_CleanHeldTarget = target; if (!IsSashTarget(target)) StartCleanSound(target); };
            System.Action<BaseInteraction> cancelled = (baseInteraction) => { target.Cancelled = true; StopCleanSound(target); if (s_CleanHeldTarget == target) s_CleanHeldTarget = null; };
            System.Action<BaseInteraction> done = (baseInteraction) => { StopCleanSound(target); OnWindowCleanedByHand(target); if (s_CleanHeldTarget == target) s_CleanHeldTarget = null; s_CleanStateNextAt = 0f; };
            hold.AddEventCallback(InteractionEventType.HoldBegin, begin);
            hold.AddEventCallback(InteractionEventType.HoldCancelled, cancelled);
            hold.AddEventCallback(InteractionEventType.HoldEnd, done);

            FindDoorsOverGlass(target, box);
            HideSoundSpheresFromRays(target, box);
            s_CleanTargets.Add(target);
            return target;
        }

        // THE GAME'S WINDOW SOUND STOPS THE CROSSHAIR. Camp Office window 2 (LakeCabinWindowC) carries its
        // ambient sound on a solid 0.5 m sphere with a Rigidbody, centred on the glass: the crosshair met it
        // 46 cm short of the target and the window could not be cleaned (owner, 2026-10-18). Such spheres in
        // front of a target go to Ignore Raycast while the targets stand; collisions are unchanged.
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
                try { AkSoundEngine.StopPlayingID(target.SoundId, 50, AkCurveInterpolation.AkCurveInterpolation_Linear); } catch { }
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
            // On a window that opens, the interact hold opens or shuts it; the right button cleans (owner, 2026-10-18).
            if (IsSashTarget(target))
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
                // A cleaned door window gives its door straight back (owner, 2026-10-18: he could not go out after).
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

        private static bool IsSashTarget(CleanTarget target) { return target.Inside && SashOfState(TargetState(target)) != null; }

        private static int TargetState(CleanTarget target) { return target.StateId >= 0 ? target.StateId : target.Index; }

        // The ring's text and time follow what the hold will do to the window.
        private static void SetSashHoldText(CleanTarget target)
        {
            if (target.Hold == null) return;
            string text = IsRoomWindowOpen(s_WindowPortalInstanceId, TargetState(target)) ? "Closing" : "Opening";
            if (target.Hold.HoldText != text) target.Hold.HoldText = text;
            if (target.Hold.HoldTime != SASH_OPEN_HOLD_SECONDS) target.Hold.HoldTime = SASH_OPEN_HOLD_SECONDS;
        }

        // ─── THE RIGHT BUTTON CLEANS ───
        // Owner, 2026-10-18: held on a frosted window with nothing in hand, the same time and sound as the
        // interact hold. On a window that opens it is the way to clean; elsewhere both work.
        private const float RIGHT_CLEAN_REACH = 2.5f;
        private static CleanTarget s_RightCleanTarget;
        private static float s_RightCleanStart;
        private static bool s_RightCleanNeedsRelease;

        private static void TickRightClickClean()
        {
            bool held = Input.GetMouseButton(1);
            if (!held) s_RightCleanNeedsRelease = false;
            CleanTarget aimed = held && !s_RightCleanNeedsRelease && HandsEmptyForCleaning() ? CleanTargetUnderCrosshair() : null;
            if (aimed != null && !aimed.Frosted) aimed = null;
            if (aimed != s_RightCleanTarget)
            {
                if (s_RightCleanTarget != null) StopCleanSound(s_RightCleanTarget);
                s_RightCleanTarget = aimed;
                if (aimed == null) return;
                s_RightCleanStart = Time.realtimeSinceStartup;
                StartCleanSound(aimed);
            }
            if (aimed == null) return;

            float holdFraction = (Time.realtimeSinceStartup - s_RightCleanStart) / CLEAN_WINDOW_HOLD_SECONDS;
            s_LightingModeMessage = CLEAN_WINDOW_HOLD + " " + Mathf.RoundToInt(Mathf.Clamp01(holdFraction) * 100f) + "%";
            s_LightingModeMessageTimer = 1f;
            if (aimed.SoundId != 0 && !aimed.SoundFading && holdFraction >= 1f - CLEAN_WINDOW_SOUND_FADE_SECONDS / CLEAN_WINDOW_HOLD_SECONDS)
            {
                aimed.SoundFading = true;
                try { AkSoundEngine.StopPlayingID(aimed.SoundId, (int)(CLEAN_WINDOW_SOUND_FADE_SECONDS * 1000f), AkCurveInterpolation.AkCurveInterpolation_Linear); } catch { }
            }
            if (holdFraction < 1f) return;

            StopCleanSound(aimed);
            s_RightCleanTarget = null;
            s_RightCleanNeedsRelease = true;
            s_LightingModeMessageTimer = 0f;
            CleanTargetNow(aimed);
            s_CleanStateNextAt = 0f;
        }

        private static bool HandsEmptyForCleaning()
        {
            var playerManager = GameManager.GetPlayerManagerComponent();
            return playerManager != null && playerManager.m_ItemInHands == null;
        }

        // The nearest target on the crosshair's line, unless something solid stands before it.
        private static CleanTarget CleanTargetUnderCrosshair()
        {
            Camera main = GameManager.GetMainCamera();
            if (main == null) return null;
            Collider best = null;
            float target = float.MaxValue, solid = float.MaxValue;
            foreach (var hit in Physics.RaycastAll(main.transform.position, main.transform.forward, RIGHT_CLEAN_REACH, ~0, QueryTriggerInteraction.Collide))
            {
                var collider = hit.collider;
                if (collider == null) continue;
                if (collider.name.StartsWith("SI_CleanWindow_")) { if (hit.distance < target) { target = hit.distance; best = collider; } }
                else if (!collider.isTrigger && collider.gameObject.layer != vp_Layer.Player && hit.distance < solid) solid = hit.distance;
            }
            if (best == null || target >= solid) return null;
            foreach (var cleanTarget in s_CleanTargets) if (cleanTarget.GameObject == best.gameObject) return cleanTarget;
            return null;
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
                try { AkSoundEngine.UnregisterGameObj(gameObject); } catch { }
                Object.Destroy(gameObject);
            }
            s_CleanTargets.Clear();
        }

        // The game's crosshair ray skips the targets' layer and finds them only when it hits nothing; close to
        // a Coastal Highway window it hit the room's perimeter blocker behind the glass (owner, 2026-10-18).
        // Mask read from PlayerManager.GetInteractiveObjectUnderCrosshairs.
        private const int CROSSHAIR_RAY_MASK = 0x83F9040;

        internal static GameObject CleanTargetBeforeCrosshairHit(float range, GameObject found)
        {
            if (s_CleanTargets.Count == 0) return found;
            try
            {
                Camera main = GameManager.GetMainCamera();
                if (main == null) return found;
                Ray ray = new Ray(main.transform.position, main.transform.forward);
                RaycastHit hit;
                if (!Physics.Raycast(ray, out hit, range, 1 << vp_Layer.InteractivePropNoCollidePlayer, QueryTriggerInteraction.Ignore)) return found;
                CleanTarget target = null;
                foreach (var cleanTarget in s_CleanTargets) if (cleanTarget.GameObject == hit.collider.gameObject) { target = cleanTarget; break; }
                if (target == null || target.GameObject == found) return found;
                RaycastHit gameHit;
                if (Physics.Raycast(ray, out gameHit, range, CROSSHAIR_RAY_MASK) && gameHit.distance < hit.distance) return found;
                return target.GameObject;
            }
            catch { return found; }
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
