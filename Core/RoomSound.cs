using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The sounds of the room the player is in: the sound engine's states, the wind loop and the room's own emitters.
    internal static class RoomSound
    {
        // The sound engine's global Scene and InteriorStates must keep the region's own values, indoors and out; the occlusion filter says "indoors".

        // AkTriggerHandler's id for "fire when the component starts".
        private const int SoundTriggerOnStart = 1281810935;

        // Play_WindIndoors and Play_WindOutdoors.
        private const uint IndoorWindEvent = 3922582288;
        internal const uint OutdoorWindEvent = 2660556499;
        // Door fade times in milliseconds; fields rather than constants so they can be changed while the game runs.
        private static int s_OutdoorsFadeOutMilliseconds = 250;
        private static int s_OutdoorsFadeInMilliseconds = 1000;
        private static int s_IndoorWindFadeOutMilliseconds = 1000;
        // The old rule, kept only so the two can be compared in the running game.
        private static bool s_PauseOutdoorSoundsInside = false;

        private static float s_NextRoomSoundCheckTime = 0f;

        internal static void CheckRoomSoundsNextFrame() => s_NextRoomSoundCheckTime = 0f;
        private static bool s_SoundSideWasInside = false;
        private static float s_SoundSideSince = 0f;
        private static bool s_RoomsStillLoading = false;
        private const float LoadingSoundCheckSeconds = 20f;
        private static string s_SoundStateRegion = null;
        private static uint s_RegionSceneState = 0;
        private static int s_RegionSceneStateSearches = 0;
        private static int s_SoundStateCorrections = 0;
        private static uint s_PausedOutdoorWindId = 0;
        private static bool s_WindLoopSideInside = false;
        private static int s_WindLoopFailures = 0;

        public static void TickRoomSound()
        {
            BringSoundInSlowlyAfterTheBlackScreen();

            PutPausesBackAfterTheGameResumesAudio();

            if (PlayerLocation.IsPlayerInside != s_SoundSideWasInside)
            {
                s_SoundSideWasInside = PlayerLocation.IsPlayerInside;
                s_SoundSideSince = Time.unscaledTime;
            }

            if (Time.unscaledTime < s_NextRoomSoundCheckTime) return;
            s_NextRoomSoundCheckTime = Time.unscaledTime + 1f;

            try
            {
                if (GameAudioManager.Instance == null) return;
                // The region is the scene the game really has loaded, never a loading-screen interior
                // reached from it: only a region has rooms of this mod's listed under its name.
                string region = VanillaView.ReadReal(() => GameManager.m_ActiveScene);
                if (string.IsNullOrEmpty(region)) return;

                // Runs before the wait below: while rooms are built the outdoors is paused every frame so it is not heard behind the loading screen.
                s_RoomsStillLoading = PlayerLocation.IsPlayerInside && RegionRoomsStillLoading(region)
                                      && Time.unscaledTime < s_SoundSideSince + LoadingSoundCheckSeconds;
                if (s_RoomsStillLoading) s_NextRoomSoundCheckTime = 0f;
                // Sound-by-sound pausing is off; the game's occlusion filter turns the outdoors down at the door instead.
                if (s_PauseOutdoorSoundsInside) KeepOutdoorSoundsOut(); else LetOutdoorSoundsBackIn();

                // Wait only for this region's rooms; InteriorRegistry.ActiveInteriors still holds the previous region's rooms after travelling.
                bool anyRoomHere = false;
                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    if (instance == null || instance.Config == null) continue;
                    if (instance.Config.ExteriorSceneName != region) continue;
                    if (!instance.RunCompleted) return;
                    anyRoomHere = true;
                }
                if (!anyRoomHere) return;

                KeepRegionSoundStates(region);
                MakeWindLoopFollowThePlayer(PlayerLocation.IsPlayerInside);
                FollowRoomAmbience(region);
                QuietFarCarryingSourcesWhileInside();
                QuietAnimalsWhileInside();
            }
            catch (System.Exception exception)
            {
                // Sound must never take the game down with it; say so once a minute at most.
                s_NextRoomSoundCheckTime = Time.unscaledTime + 60f;
                ModLogger.Info($"[ROOM-SOUND] the check failed: {exception.Message}");
            }
        }

        // The outdoor turn-down scales follow the wind: 1 at calm wind, their set value at full wind, rechecked once a second.
        private static float s_WindCalmMph = 10f;
        private static float s_WindFullMph = 60f;

        private static float WindShareNow()
        {
            var wind = GameManager.GetWindComponent();
            if (wind == null) return 0f;
            return Mathf.Clamp01((wind.m_CurrentMPH - s_WindCalmMph) / Mathf.Max(s_WindFullMph - s_WindCalmMph, 1f));
        }

        // Far-carrying fixed outdoor sources (run out to 500 m) fade as if about three times as far away while the player is in a room.
        private static float s_FarSourceScaleInside = 0.3f;
        private static float s_FarSourceRadius = 500f;
        private static bool s_FarSourcesQuietened = false;
        private static float s_FarSourceShareApplied = 0f;
        private static int s_FarSourceTrackerCount = -1;
        private static readonly System.Collections.Generic.List<GameObject> s_FarSourceObjects = new System.Collections.Generic.List<GameObject>();

        private static void QuietFarCarryingSourcesWhileInside()
        {
            bool inside = PlayerLocation.IsPlayerInside;
            var trackers = Il2CppAudio.SimpleAudio.PlayAudioSimpleManager.m_Trackers;
            int count = trackers != null ? trackers.Count : 0;
            float share = inside ? WindShareNow() : 0f;
            float scaleNow = Mathf.Lerp(1f, s_FarSourceScaleInside, share);
            if (inside == s_FarSourcesQuietened && (!inside || count == s_FarSourceTrackerCount))
            {
                // Same side of the door and the same sources: only the wind can have moved.
                if (!inside || Mathf.Abs(share - s_FarSourceShareApplied) <= 0.03f) return;
                s_FarSourceShareApplied = share;
                for (int index = 0; index < s_FarSourceObjects.Count; index++)
                    if (s_FarSourceObjects[index] != null) AkSoundEngine.SetScalingFactor(s_FarSourceObjects[index], scaleNow);
                return;
            }

            // Back to normal first, always; that also covers a scale changed while inside.
            int putBack = 0;
            for (int index = 0; index < s_FarSourceObjects.Count; index++)
            {
                if (s_FarSourceObjects[index] == null) continue;
                AkSoundEngine.SetScalingFactor(s_FarSourceObjects[index], 1f);
                putBack++;
            }
            s_FarSourceObjects.Clear();
            s_FarSourcesQuietened = inside;
            s_FarSourceTrackerCount = count;
            s_FarSourceShareApplied = share;

            if (inside && trackers != null)
            {
                for (int index = 0; index < count; index++)
                {
                    var tracker = trackers[index];
                    if (tracker == null || tracker.m_Radius < s_FarSourceRadius) continue;
                    GameObject gameObject = tracker.m_GameObject;
                    if (gameObject == null) continue;

                    Transform root = gameObject.transform.root;
                    if (s_RoomSoundRoots.Contains(root.GetInstanceID())) continue;
                    if (root.name.StartsWith("SCRIPT_") || root.name.StartsWith("CHARACTER_") || root.name.StartsWith("WILDLIFE_")) continue;

                    // Only objects that already carry a sound object: asking the engine about any
                    // other would leave a new AkGameObj behind on it.
                    var emitters = gameObject.GetComponentsInChildren<AkGameObj>(true);
                    for (int emitterIndex = 0; emitterIndex < emitters.Length; emitterIndex++)
                    {
                        if (emitters[emitterIndex] == null) continue;
                        GameObject emitter = emitters[emitterIndex].gameObject;
                        AkSoundEngine.SetScalingFactor(emitter, scaleNow);
                        s_FarSourceObjects.Add(emitter);
                    }
                }
            }

            if (putBack > 0 || s_FarSourceObjects.Count > 0)
                ModLogger.Info($"[ROOM-SOUND] Far-carrying outdoor sources: {putBack} put back to normal, {s_FarSourceObjects.Count} given distance scale {scaleNow:F2} (wind share {share:F2} of the full {s_FarSourceScaleInside:F2}; 1.00 means untouched).");
        }

        // While the loading screen is held black the global volume stays at zero; when it lifts the volume ramps back to its earlier level.
        private static int s_SoundAfterBlackScreenMilliseconds = 2000;
        private static bool s_SoundHeldForBlackScreen = false;
        private static bool s_SoundHoldFailed = false;
        private static float s_SoundLevelAfterBlackScreen = 100f;
        private static float s_SoundLevelFoundBeforeBlackScreen = float.NaN;
        private static float s_SoundLetGoAt = -1000f;

        private static void BringSoundInSlowlyAfterTheBlackScreen()
        {
            if (s_SoundHoldFailed) return;
            try
            {
                if (SeamlessInteriorsMod.s_ScreenHeldBlack)
                {
                    if (!s_SoundHeldForBlackScreen)
                    {
                        // Goes back to the volume found before the screen was held, or to full when none was read; a second load keeps the first level.
                        bool stillComingBack = Time.unscaledTime < s_SoundLetGoAt + s_SoundAfterBlackScreenMilliseconds / 1000f + 0.5f;
                        if (!stillComingBack)
                        {
                            float found = float.NaN;
                            int kind = 1;
                            AkSoundEngine.GetRTPCValue(Il2CppAK.GAME_PARAMETERS.GLOBALVOLUME, ulong.MaxValue, 0u, out found, ref kind);
                            s_SoundLevelFoundBeforeBlackScreen = found;
                            s_SoundLevelAfterBlackScreen = float.IsNaN(found) || found < 1f ? 100f : found;
                        }
                        s_SoundHeldForBlackScreen = true;
                    }
                    AkSoundEngine.SetRTPCValue("GLOBALVOLUME", 0f);
                }
                else if (s_SoundHeldForBlackScreen)
                {
                    s_SoundHeldForBlackScreen = false;
                    s_SoundLetGoAt = Time.unscaledTime;
                    AkSoundEngine.SetRTPCValue("GLOBALVOLUME", s_SoundLevelAfterBlackScreen, null, Mathf.Max(0, s_SoundAfterBlackScreenMilliseconds));
                    ModLogger.Info($"[ROOM-SOUND] The black loading screen lifted; sound comes back to level {s_SoundLevelAfterBlackScreen:F0} over {s_SoundAfterBlackScreenMilliseconds} ms (read before the screen went black: {s_SoundLevelFoundBeforeBlackScreen:F0}).");
                }
            }
            catch (System.Exception exception)
            {
                // Runs every frame: one failure ends it for the session, with the volume put back.
                s_SoundHoldFailed = true;
                s_SoundHeldForBlackScreen = false;
                try { AkSoundEngine.SetRTPCValue("GLOBALVOLUME", s_SoundLevelAfterBlackScreen); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[ROOM-SOUND] AkSoundEngine.SetRTPCValue failed", cleanupException); }
                ModLogger.Info($"[ROOM-SOUND] the sound fade after the loading screen failed and will not be tried again this session: {exception.Message}");
            }
        }

        // Animal sound objects get a milder distance scale than fixed sources while the player is in a room; all are restored on exit.
        private static float s_AnimalScaleInside = 0.5f;
        private static bool s_AnimalsQuietened = false;
        private static float s_AnimalShareApplied = 0f;
        private static readonly System.Collections.Generic.List<GameObject> s_AnimalSoundObjects = new System.Collections.Generic.List<GameObject>();
        private static readonly System.Collections.Generic.HashSet<int> s_AnimalSoundObjectIds = new System.Collections.Generic.HashSet<int>();

        private static void PutAnimalSoundsBack()
        {
            for (int index = 0; index < s_AnimalSoundObjects.Count; index++)
                if (s_AnimalSoundObjects[index] != null) AkSoundEngine.SetScalingFactor(s_AnimalSoundObjects[index], 1f);
            s_AnimalSoundObjects.Clear();
            s_AnimalSoundObjectIds.Clear();
        }

        private static void QuietAnimalsWhileInside()
        {
            bool inside = PlayerLocation.IsPlayerInside && s_AnimalScaleInside < 0.999f;
            if (!inside)
            {
                if (!s_AnimalsQuietened) return;
                int back = s_AnimalSoundObjects.Count;
                PutAnimalSoundsBack();
                s_AnimalsQuietened = false;
                ModLogger.Info($"[ROOM-SOUND] Animal sounds: {back} sound objects put back to normal.");
                return;
            }

            var animals = BaseAiManager.m_BaseAis;
            if (animals == null) return;
            int before = s_AnimalSoundObjects.Count;

            float share = WindShareNow();
            float scaleNow = Mathf.Lerp(1f, s_AnimalScaleInside, share);
            if (!s_AnimalsQuietened || Mathf.Abs(share - s_AnimalShareApplied) > 0.03f)
            {
                s_AnimalShareApplied = share;
                for (int index = 0; index < s_AnimalSoundObjects.Count; index++)
                    if (s_AnimalSoundObjects[index] != null) AkSoundEngine.SetScalingFactor(s_AnimalSoundObjects[index], scaleNow);
            }
            else scaleNow = Mathf.Lerp(1f, s_AnimalScaleInside, s_AnimalShareApplied);
            for (int index = 0; index < animals.Count; index++)
            {
                var animal = animals[index];
                if (animal == null) continue;
                var emitters = animal.gameObject.GetComponentsInChildren<AkGameObj>(true);
                for (int emitterIndex = 0; emitterIndex < emitters.Length; emitterIndex++)
                {
                    if (emitters[emitterIndex] == null) continue;
                    GameObject emitter = emitters[emitterIndex].gameObject;
                    if (!s_AnimalSoundObjectIds.Add(emitter.GetInstanceID())) continue;
                    AkSoundEngine.SetScalingFactor(emitter, scaleNow);
                    s_AnimalSoundObjects.Add(emitter);
                }
            }

            if (!s_AnimalsQuietened)
            {
                s_AnimalsQuietened = true;
                ModLogger.Info($"[ROOM-SOUND] Animal sounds: {s_AnimalSoundObjects.Count - before} sound objects given distance scale {scaleNow:F2} (wind share {s_AnimalShareApplied:F2} of the full {s_AnimalScaleInside:F2}; 1.00 means untouched); newcomers follow while inside.");
            }
        }

        private static bool RegionRoomsStillLoading(string region)
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null) continue;
                if (instance.Config.ExteriorSceneName == region && (instance.BuildQueued || instance.IsCloningRoutineActive)) return true;
            }
            return false;
        }

        private static void KeepRegionSoundStates(string region)
        {
            if (s_SoundStateRegion != region)
            {
                s_SoundStateRegion = region;
                s_RegionSceneState = 0;
                s_RegionSceneStateSearches = 0;
                s_SoundStateCorrections = 0;
            }

            // The search walks every AkState in the scene, so it is tried a few times and then left.
            if (s_RegionSceneState == 0)
            {
                if (s_RegionSceneStateSearches >= 3) return;
                s_RegionSceneStateSearches++;
                s_RegionSceneState = FindRegionSceneState(region);
                if (s_RegionSceneState == 0) return;
            }

            uint scene = 0, interior = 0;
            AkSoundEngine.GetState(Il2CppAK.STATES.SCENE.GROUP, out scene);
            AkSoundEngine.GetState(Il2CppAK.STATES.INTERIORSTATES.GROUP, out interior);

            bool sceneWrong = scene != s_RegionSceneState;
            bool interiorWrong = interior == Il2CppAK.STATES.INTERIORSTATES.STATE.INTERIORSTATE_INT;
            if (!sceneWrong && !interiorWrong) return;

            if (sceneWrong) AkSoundEngine.SetState(Il2CppAK.STATES.SCENE.GROUP, s_RegionSceneState);
            if (interiorWrong) AkSoundEngine.SetState(Il2CppAK.STATES.INTERIORSTATES.GROUP, Il2CppAK.STATES.INTERIORSTATES.STATE.NONE);

            s_SoundStateCorrections++;
            if (s_SoundStateCorrections <= 5 || ModLogger.IsVerbose)
                ModLogger.Info($"[ROOM-SOUND] {region}: the sound engine was set for an interior (Scene {scene}, InteriorStates {interior}); the region's own values were put back (Scene {s_RegionSceneState}). Correction {s_SoundStateCorrections}.");
        }

        // The Scene value the region's own AkState sets at start: None when absent, zero when ambiguous or still searching.
        private static uint FindRegionSceneState(string region)
        {
            uint found = 0;
            int distinct = 0;

            var states = UnityEngine.Object.FindObjectsOfType<AkState>(true);
            for (int index = 0; index < states.Length; index++)
            {
                var state = states[index];
                if (state == null || state.data == null) continue;
                if (state.data.GroupId != Il2CppAK.STATES.SCENE.GROUP) continue;

                uint value = state.data.Id;
                if (value == 0 || value == Il2CppAK.STATES.SCENE.STATE.NONE) continue;

                bool onStart = false;
                var triggers = state.triggerList;
                if (triggers != null)
                    for (int triggerIndex = 0; triggerIndex < triggers.Count; triggerIndex++)
                        if (triggers[triggerIndex] == SoundTriggerOnStart) { onStart = true; break; }
                if (!onStart) continue;

                bool inRoom = false;
                foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
                {
                    if (instance == null || instance.MasterInterior == null) continue;
                    if (state.transform.IsChildOf(instance.MasterInterior.transform)) { inRoom = true; break; }
                }
                if (inRoom) continue;

                // The region's own scenes are the region and its add-ons (AirfieldRegion_SANDBOX, ...).
                string owner = VanillaView.RealSceneName(state.gameObject.scene);
                if (owner == null || !owner.StartsWith(region, System.StringComparison.Ordinal)) continue;

                if (value != found) { found = value; distinct++; }
            }

            if (distinct == 1)
            {
                ModLogger.Info($"[ROOM-SOUND] {region}: found the region's own Scene sound state ({found}).");
                return found;
            }

            // A region with no Scene component never sets the state, so its value is None.
            if (distinct == 0 && s_RegionSceneStateSearches >= 3)
            {
                ModLogger.Info($"[ROOM-SOUND] {region}: the region has no Scene sound state of its own; None is kept in force.");
                return Il2CppAK.STATES.SCENE.STATE.NONE;
            }

            if (distinct > 1 && s_RegionSceneStateSearches >= 3)
                ModLogger.Info($"[ROOM-SOUND] {region}: could not pick out the region's own Scene sound state ({distinct} candidates); the sound states are left alone.");
            return 0;
        }

        // Swaps the wind loop for the indoor or outdoor one as the player crosses the door; the outdoor loop is paused, not stopped.
        public static void MakeWindLoopFollowThePlayer(bool inside)
        {
            if (inside != s_WindLoopSideInside) { s_WindLoopSideInside = inside; s_WindLoopFailures = 0; }
            if (s_WindLoopFailures >= 3) return;

            var wind = GameManager.GetWindComponent();
            if (wind == null) return;

            uint playingId = wind.m_WindLoopAudioInstance;
            uint playing = playingId == 0 ? 0 : AkSoundEngine.GetEventIDFromPlayingID(playingId);

            if (inside)
            {
                if (playing == IndoorWindEvent) return;

                GameObject emitter = FindWindEmitter();
                uint indoor = emitter == null ? 0 : GameAudioManager.PlaySound("Play_WindIndoors", emitter);
                if (indoor == 0)
                {
                    s_WindLoopFailures++;
                    ModLogger.Info($"[ROOM-SOUND] The indoor wind loop could not be started ({(emitter == null ? "the sound object was not found" : "the event did not play")}). Try {s_WindLoopFailures}.");
                    return;
                }

                if (playing == OutdoorWindEvent)
                {
                    if (s_PausedOutdoorWindId != 0 && s_PausedOutdoorWindId != playingId)
                        AkSoundEngine.StopPlayingID(s_PausedOutdoorWindId, 0, AkCurveInterpolation.AkCurveInterpolation_Linear);
                    AkSoundEngine.ExecuteActionOnPlayingID(AkActionOnEventType.AkActionOnEventType_Pause, playingId, s_OutdoorsFadeOutMilliseconds, AkCurveInterpolation.AkCurveInterpolation_Linear);
                    s_PausedOutdoorWindId = playingId;
                    s_OutdoorWindPauses = 1;
                }
                else if (playing != 0)
                {
                    AkSoundEngine.StopPlayingID(playingId, s_OutdoorsFadeOutMilliseconds, AkCurveInterpolation.AkCurveInterpolation_Linear);
                }

                wind.m_WindLoopAudioInstance = indoor;
                wind.m_WindAudioForceStopped = false;
                ModLogger.Info($"[ROOM-SOUND] The player is inside: the indoor wind loop was started (id {indoor}); the outdoor loop {(s_PausedOutdoorWindId == playingId && playingId != 0 ? "was paused" : "was not there")} (id {playingId}).");
                return;
            }

            uint paused = s_PausedOutdoorWindId;
            bool pausedAlive = paused != 0 && AkSoundEngine.GetEventIDFromPlayingID(paused) == OutdoorWindEvent;

            if (playing == IndoorWindEvent)
            {
                s_PausedOutdoorWindId = 0;
                if (pausedAlive)
                {
                    AkSoundEngine.StopPlayingID(playingId, s_IndoorWindFadeOutMilliseconds, AkCurveInterpolation.AkCurveInterpolation_Linear);
                    ResumeSound(paused, s_OutdoorWindPauses);
                    wind.m_WindLoopAudioInstance = paused;
                    wind.m_WindAudioForceStopped = false;
                    ModLogger.Info($"[ROOM-SOUND] The player is outside: the indoor wind loop was stopped (id {playingId}) and the outdoor loop carries on from where it was paused (id {paused}).");
                }
                else
                {
                    // No paused outdoor loop to go back to, for example a save loaded inside a room.
                    // Starting one afresh is the only way left; it acts at most three times a side.
                    s_WindLoopFailures++;
                    InteriorWeather.ForceRestartWindAudio(wind, "outdoor-loop-after-leaving");
                }
                return;
            }

            if (paused == 0) return;

            // Outside with something other than the indoor loop in the slot, and a paused outdoor
            // loop still remembered: the game started a loop of its own meanwhile, or stopped ours.
            s_PausedOutdoorWindId = 0;
            if (!pausedAlive) return;
            if (playing == OutdoorWindEvent && playingId != paused)
            {
                AkSoundEngine.StopPlayingID(paused, 0, AkCurveInterpolation.AkCurveInterpolation_Linear);
            }
            else if (playingId != paused)
            {
                ResumeSound(paused, s_OutdoorWindPauses);
                wind.m_WindLoopAudioInstance = paused;
                wind.m_WindAudioForceStopped = false;
            }
        }

        // The object the game posts its own wind loop on: CHARACTER_FPSPlayer/WorldView/WorldView_SoundEmitter.
        private static GameObject FindWindEmitter()
        {
            GameObject player = GameManager.GetPlayerObject();
            if (player == null) return null;
            Transform transform = player.transform.Find("WorldView_SoundEmitter");
            if (transform == null) transform = player.transform.Find("WorldView/WorldView_SoundEmitter");
            return transform == null ? null : transform.gameObject;
        }

        // Corrects the position of the room's sound trackers so only the occupied room's emitters play; every other room's trackers stand nowhere.

        private static SeamlessInteriorInstance s_RoomSoundInstance = null;
        private static string s_RoomSoundRegion = null;
        private static int s_RoomSoundTrackerCount = -1;
        private static readonly System.Collections.Generic.HashSet<int> s_RoomSoundRoots = new System.Collections.Generic.HashSet<int>();
        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<uint> s_PlayingIdBuffer = null;

        // Far from anywhere a player can stand, in every region.
        private static readonly Vector3 s_NowhereForRoomSounds = new Vector3(0f, -100000f, 0f);

        private static void FollowRoomAmbience(string region)
        {
            var trackers = Il2CppAudio.SimpleAudio.PlayAudioSimpleManager.m_Trackers;
            if (trackers == null) return;

            SeamlessInteriorInstance wanted = PlayerLocation.IsPlayerInside ? IndoorState.ResolveOccupiedInstance() : null;
            int count = trackers.Count;
            if (ReferenceEquals(wanted, s_RoomSoundInstance) && count == s_RoomSoundTrackerCount && region == s_RoomSoundRegion) return;

            if (s_RoomSoundInstance != null && !ReferenceEquals(wanted, s_RoomSoundInstance))
                StopRoomMusicTriggers(s_RoomSoundInstance);
            s_RoomSoundInstance = wanted;
            s_RoomSoundTrackerCount = count;
            s_RoomSoundRegion = region;

            // A room is found by its root. One that hangs under something else is left as it was.
            s_RoomSoundRoots.Clear();
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.MasterInterior == null) continue;
                Transform root = instance.MasterInterior.transform;
                if (root.parent == null) s_RoomSoundRoots.Add(root.GetInstanceID());
            }

            int occupiedRoot = wanted != null && wanted.MasterInterior != null ? wanted.MasterInterior.transform.GetInstanceID() : 0;
            Transform player = GameManager.GetPlayerTransform();
            if (player == null) return;
            Vector3 listener = player.position;

            float began = Time.realtimeSinceStartup;
            int broughtIn = 0, sentAway = 0;

            for (int index = 0; index < count; index++)
            {
                var tracker = trackers[index];
                if (tracker == null) continue;
                GameObject gameObject = tracker.m_GameObject;
                if (gameObject == null) continue;

                int root = gameObject.transform.root.GetInstanceID();
                if (!s_RoomSoundRoots.Contains(root)) continue;

                bool occupied = root == occupiedRoot;
                Vector3 place = occupied ? gameObject.transform.position : s_NowhereForRoomSounds;
                if ((tracker.m_Pos - place).sqrMagnitude < 0.0001f) continue;

                tracker.m_Pos = place;
                // The manager would get to it within its round; at a door that is too late on the
                // way out, where the room's sounds would follow the player outdoors for two seconds.
                tracker.MaybeStartOrStop(listener);
                if (occupied) broughtIn++; else sentAway++;
            }

            if (broughtIn > 0 || sentAway > 0)
            {
                float milliseconds = (Time.realtimeSinceStartup - began) * 1000f;
                string room = wanted != null ? wanted.Config.ResolvedInstanceId : "-";
                ModLogger.Info($"[ROOM-SOUND] room sounds: occupied room {room}; {broughtIn} sound trackers put at their objects, {sentAway} sent away ({count} trackers looked at, {milliseconds:F1} ms).");
            }
        }

        // A room's music trigger (AUDIO_MusicHopeTrigger, Play_musicMood_Hope) plays on its own object, which a
        // real interior destroys at the door. A parked room is kept, so its music is stopped on the way out.
        private static int s_RoomMusicFadeOutMilliseconds = 1500;

        private static void StopRoomMusicTriggers(SeamlessInteriorInstance room)
        {
            if (room.MasterInterior == null) return;
            int stopped = 0;
            foreach (var trigger in room.MasterInterior.GetComponentsInChildren<PlayAudioTrigger>(true))
            {
                if (trigger == null || trigger.m_AudioID == 0) continue;
                bool music = (trigger.m_AudioFirstTime ?? "").IndexOf("music", System.StringComparison.OrdinalIgnoreCase) >= 0
                          || (trigger.m_AudioSubsequentTimes ?? "").IndexOf("music", System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (!music || AkSoundEngine.GetEventIDFromPlayingID(trigger.m_AudioID) == 0) continue;
                AkSoundEngine.StopPlayingID(trigger.m_AudioID, s_RoomMusicFadeOutMilliseconds, AkCurveInterpolation.AkCurveInterpolation_Linear);
                stopped++;
            }
            if (stopped > 0)
                ModLogger.Info($"[ROOM-SOUND] {room.Config.ResolvedInstanceId}: the player left the room; its music fades out over {s_RoomMusicFadeOutMilliseconds} ms ({stopped}).");
        }

        // While inside, pauses every sound on objects outside the occupied room and resumes them on exit; scanned once a second.
        private static readonly System.Collections.Generic.List<uint> s_PausedOutdoorSounds = new System.Collections.Generic.List<uint>();
        private static readonly System.Collections.Generic.HashSet<uint> s_PausedOutdoorSoundSet = new System.Collections.Generic.HashSet<uint>();

        private static void KeepOutdoorSoundsOut()
        {
            if (!PlayerLocation.IsPlayerInside) { LetOutdoorSoundsBackIn(); return; }

            // While the room is still being built there is no room root to spare yet. Nothing of the
            // room is playing then either: its sounds are started only once it stands.
            SeamlessInteriorInstance room = IndoorState.ResolveOccupiedInstance();
            Transform roomRoot = room != null && room.MasterInterior != null ? room.MasterInterior.transform : null;

            // With no answer while a room is open the player is between rooms; wait one check before pausing.
            if (roomRoot == null)
            {
                foreach (var other in ModServices.InteriorRegistry.ActiveInteriors.Values)
                    if (other != null && other.MasterInterior != null && other.MasterInterior.activeInHierarchy) return;
            }
            GameObject player = GameManager.GetPlayerObject();
            Transform playerRoot = player != null ? player.transform.root : null;

            var known = Resources.FindObjectsOfTypeAll<AkGameObj>();
            int pausedNow = 0;

            for (int index = 0; index < known.Length; index++)
            {
                var wwiseGameObject = known[index];
                if (wwiseGameObject == null) continue;

                GameObject gameObject = wwiseGameObject.gameObject;
                if (!gameObject.activeInHierarchy) continue;

                var scene = gameObject.scene;
                if (!scene.IsValid() || scene.name == "DontDestroyOnLoad") continue;

                Transform transform = gameObject.transform;
                Transform root = transform.root;
                if (root == playerRoot || root.name.StartsWith("SCRIPT_") || root.name.StartsWith("CHARACTER_")) continue;
                if (roomRoot != null && (transform.IsChildOf(roomRoot) || room.IsPositionInVolume(transform.position, 1f))) continue;

                int playing = PlayingOn(gameObject);
                for (int deepIndex = 0; deepIndex < playing; deepIndex++)
                {
                    uint playingId = s_PlayingIdBuffer[deepIndex];
                    if (!s_PausedOutdoorSoundSet.Add(playingId)) continue;

                    AkSoundEngine.ExecuteActionOnPlayingID(AkActionOnEventType.AkActionOnEventType_Pause, playingId, s_RoomsStillLoading ? 0 : s_OutdoorsFadeOutMilliseconds, AkCurveInterpolation.AkCurveInterpolation_Linear);
                    s_PausedOutdoorSounds.Add(playingId);
                    pausedNow++;
                    if (s_OutdoorSoundPauses == 0) s_OutdoorSoundPauses = 1;
                }
            }

            if (pausedNow > 0)
                ModLogger.Info($"[ROOM-SOUND] {(room != null ? room.Config.ResolvedInstanceId : "room not built yet")}: paused {pausedNow} outdoor sounds ({s_PausedOutdoorSounds.Count} in all).");
        }

        private static void LetOutdoorSoundsBackIn()
        {
            if (s_PausedOutdoorSounds.Count == 0) return;

            for (int index = 0; index < s_PausedOutdoorSounds.Count; index++)
                ResumeSound(s_PausedOutdoorSounds[index], s_OutdoorSoundPauses);

            ModLogger.Info($"[ROOM-SOUND] The player is outside: the {s_PausedOutdoorSounds.Count} paused outdoor sounds carry on.");

            s_PausedOutdoorSounds.Clear();
            s_PausedOutdoorSoundSet.Clear();
            s_OutdoorSoundPauses = 0;
        }

        // The game's master-bus resume also un-pauses what this file paused, so the pauses are issued again on the frame audio returns.
        private static bool s_GameAudioWasPaused = false;
        private static bool s_GameAudioWatchFailed = false;
        private static int s_OutdoorWindPauses = 0;
        private static int s_OutdoorSoundPauses = 0;
        private static float s_PauseAgainAt1 = 0f;
        private static float s_PauseAgainAt2 = 0f;

        private static void ResumeSound(uint playingId, int times)
        {
            for (int index = 0; index < System.Math.Max(times, 1); index++)
                AkSoundEngine.ExecuteActionOnPlayingID(AkActionOnEventType.AkActionOnEventType_Resume, playingId, s_OutdoorsFadeInMilliseconds, AkCurveInterpolation.AkCurveInterpolation_Linear);
        }

        // Set when GameAudioManager.UnPauseAudio really resumed. Focus comes back with no frame run in
        // between (runInBackground is off), so the flag watch below can miss the pause.
        private static bool s_GameAudioResumeCalled = false;

        internal static void OnGameAudioResumed()
        {
            s_GameAudioResumeCalled = true;
            PutPausesBackAfterTheGameResumesAudio();
        }

        private static void PutPausesBackAfterTheGameResumesAudio()
        {
            if (s_GameAudioWatchFailed) return;
            try
            {
                bool paused = GameAudioManager.m_AudioPaused;
                bool resumedNow = (s_GameAudioWasPaused && !paused) || s_GameAudioResumeCalled;
                s_GameAudioResumeCalled = false;
                s_GameAudioWasPaused = paused;

                // The pause on the resume frame may be swept away, so it is repeated a quarter and a full second later (real time, not scaled).
                float now = Time.realtimeSinceStartup;
                if (resumedNow)
                {
                    s_PauseAgainAt1 = now + 0.25f;
                    s_PauseAgainAt2 = now + 1f;
                }
                else if (paused)
                {
                    s_PauseAgainAt1 = 0f;
                    s_PauseAgainAt2 = 0f;
                    return;
                }
                else if (s_PauseAgainAt1 > 0f && now >= s_PauseAgainAt1) s_PauseAgainAt1 = 0f;
                else if (s_PauseAgainAt2 > 0f && now >= s_PauseAgainAt2) s_PauseAgainAt2 = 0f;
                else return;

                int again = 0;
                uint wind = s_PausedOutdoorWindId;
                if (wind != 0 && AkSoundEngine.GetEventIDFromPlayingID(wind) == OutdoorWindEvent)
                {
                    AkSoundEngine.ExecuteActionOnPlayingID(AkActionOnEventType.AkActionOnEventType_Pause, wind, 0, AkCurveInterpolation.AkCurveInterpolation_Linear);
                    s_OutdoorWindPauses++;
                    again++;
                }

                for (int index = 0; index < s_PausedOutdoorSounds.Count; index++)
                {
                    AkSoundEngine.ExecuteActionOnPlayingID(AkActionOnEventType.AkActionOnEventType_Pause, s_PausedOutdoorSounds[index], 0, AkCurveInterpolation.AkCurveInterpolation_Linear);
                    again++;
                }
                if (s_PausedOutdoorSounds.Count > 0) s_OutdoorSoundPauses++;

                if (again > 0 && resumedNow)
                    ModLogger.Info($"[ROOM-SOUND] The game resumed its audio; {again} sounds were paused again, and will be paused twice more, 0.25 and 1 second from now.");
            }
            catch (System.Exception exception)
            {
                // Runs every frame, so one failure ends it for the session rather than filling the log.
                s_GameAudioWatchFailed = true;
                ModLogger.Info($"[ROOM-SOUND] pausing again failed and will not be tried again this session: {exception.Message}");
            }
        }

        // How many sounds the engine has playing on the object; the ids are left in the buffer.
        private static int PlayingOn(GameObject gameObject)
        {
            if (s_PlayingIdBuffer == null)
                s_PlayingIdBuffer = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<uint>(32);

            // Do not ask the sound engine about an object without an AkGameObj: asking would add one.
            if (gameObject.GetComponent<AkGameObj>() == null) return 0;

            uint count = 32;
            AkSoundEngine.GetPlayingIDsFromGameObject(gameObject, ref count, s_PlayingIdBuffer);
            return (int)System.Math.Min(count, 32u);
        }
    }
}
