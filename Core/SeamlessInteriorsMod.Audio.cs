using Il2Cpp;
using Il2CppTLD.Audio;
using MelonLoader;
using UnityEngine;
using System.Collections;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Global audio occlusion state - toggled on door transitions.
        private static bool s_IsGlobalAudioOccluded = false;

        // True while the player is inside a cloned scene; set only through MarkPlayerInside and MarkPlayerOutside.
        // For other mods that read it; SI itself uses PlayerLocation.IsPlayerInside.
        public static bool s_IsPlayerInsideClone => PlayerLocation.IsPlayerInside;

        // Called on every way in and out of a room. The name is historical: it also makes sure the
        // right wind loop is playing (see the note at the end).
        public static void SetAudioOcclusion(bool occlude)
        {
            if (GameAudioManager.Instance == null)
            {
                // GameAudioManager not up yet - retry after a delay.
                if (occlude)
                {
                    s_IsGlobalAudioOccluded = false; // keep false so the retry actually applies it
                    MelonCoroutines.Start(RetrySetAudioOcclusion(occlude));
                }
                return;
            }

            long stepStart = PerfProbe.Begin();
            // Runs outside the occlusion balance guard because the wind loop has no counter and must follow the player on every call.
            ApplyOutdoorWindForInsideState(occlude, occlude ? "enter" : "exit");
            try { RoomSound.MakeWindLoopFollowThePlayer(occlude); }
            catch (System.Exception exception) { ModLogger.Info($"[ROOM-SOUND] wind loop: {exception.Message}"); }
            // The room's own sounds and the outdoor pause follow on the next frame, not up to a
            // second later: on the way out the room must not be heard outdoors.
            RoomSound.s_NextRoomSoundCheckTime = 0f;
            stepStart = PerfProbe.Step("audio-wind-loop", stepStart);
            LogRoomSoundscape(occlude ? "enter" : "exit");
            stepStart = PerfProbe.Step("audio-verbose-room-report", stepStart);

            // Applies the game's occlusion filter at the configured level while the player is inside a room.
            ApplyInsideOcclusion(occlude);
            PerfProbe.Step("audio-muffling", stepStart);
        }

        // How far the outdoors is turned down inside a room: 0 none, 1 mild, 2 medium, 3 heavy (the game's own levels).
        private static int s_InsideOcclusionLevel = 1;
        // The level this mod has entered and not yet left, so Enter and Exit stay paired.
        private static int s_InsideOcclusionEntered = 0;

        private static Il2Cpp.AudioOcclusionLevel OcclusionLevelOf(int level)
        {
            if (level >= 3) return Il2Cpp.AudioOcclusionLevel.HeavyOcclusion;
            if (level == 2) return Il2Cpp.AudioOcclusionLevel.MediumOcclusion;
            return Il2Cpp.AudioOcclusionLevel.MildOcclusion;
        }

        private static void ApplyInsideOcclusion(bool inside)
        {
            var audioManager = GameAudioManager.Instance;
            if (audioManager == null) return;

            int want = inside ? Mathf.Clamp(s_InsideOcclusionLevel, 0, 3) : 0;
            if (want == s_InsideOcclusionEntered) return;

            if (s_InsideOcclusionEntered != 0) audioManager.ExitOcclusionTrigger(OcclusionLevelOf(s_InsideOcclusionEntered));
            if (want != 0) audioManager.EnterOcclusionTrigger(OcclusionLevelOf(want));
            s_InsideOcclusionEntered = want;
            s_IsGlobalAudioOccluded = want != 0;
            ModLogger.Info($"[ROOM-SOUND] The game's own muffling of the outdoors is now at level {want} (0 none, 1 mild, 2 medium, 3 heavy).");
        }

        // Logs the nearest reverb zone and whether the player is inside it, to show what the room itself sounds like.
        public static void LogRoomSoundscape(string tag)
        {
            if (!ModLogger.IsVerbose) return;

            try
            {
                var player = GameManager.GetMainCamera();
                if (player == null) return;
                Vector3 position = player.transform.position;

                var envs = UnityEngine.Object.FindObjectsOfType<Il2Cpp.AkEnvironment>();
                if (envs == null || envs.Length == 0)
                {
                    ModLogger.Info($"[ROOM-SOUND:{tag}] There is no AkEnvironment in the scene at all.");
                    return;
                }

                Il2Cpp.AkEnvironment nearest = null;
                float best = float.MaxValue;
                bool inside = false;
                foreach (var wwiseEnvironment in envs)
                {
                    if (wwiseEnvironment == null) continue;
                    float distanceToEnvironment = Vector3.Distance(wwiseEnvironment.transform.position, position);
                    if (distanceToEnvironment >= best) continue;
                    best = distanceToEnvironment;
                    nearest = wwiseEnvironment;
                    var collider = wwiseEnvironment.GetComponent<Collider>();
                    inside = collider != null && collider.bounds.Contains(position);
                }

                if (nearest == null) return;

                ModLogger.Info($"[ROOM-SOUND:{tag}] Nearest reverb zone '{nearest.gameObject.name}', {best:F1} m away, player inside it={inside}. Total in the scene: {envs.Length}.");
            }
            catch (System.Exception exception)
            {
                ModLogger.Info($"[ROOM-SOUND:{tag}] could not be read: {exception.Message}");
            }
        }

        // Makes sure a wind loop exists; the indoor loop is handled in RoomSound.MakeWindLoopFollowThePlayer.
        public static void ApplyOutdoorWindForInsideState(bool inside, string tag)
        {
            // The game's own wind: a scene search for it ran on every door and cost tens of milliseconds.
            var wind = GameManager.GetWindComponent();
            if (wind == null) return;

            wind.m_WindAudioForceStopped = false;
            if (wind.m_WindLoopAudioInstance != 0) return;

            wind.m_WindLoopAudioInstance = wind.PlayProceduralWindAudio();

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WIND-INDOOR:{tag}] There was no wind loop; it was started again (id {wind.m_WindLoopAudioInstance}).");
        }

        // Resets the game's occlusion enter/exit counters while a scene unloads, so a saved-inside state cannot leave the audio muffled.
        public static void ResetAudioOcclusionCounters(string tag)
        {
            s_IsGlobalAudioOccluded = false;
            s_InsideOcclusionEntered = 0;

            var audioManager = GameAudioManager.Instance;
            if (audioManager == null)
            {
                if (ModLogger.IsVerbose) ModLogger.Info($"[AUDIO-RESET:{tag}] GameAudioManager is null, counters could not be reset.");
                return;
            }

            int heavy = audioManager.m_InsideHeavyOcclusionTriggerCount;
            int medium = audioManager.m_InsideMediumOcclusionTriggerCount;
            int mild = audioManager.m_InsideMildOcclusionTriggerCount;

            if (heavy == 0 && medium == 0 && mild == 0)
            {
                if (ModLogger.IsVerbose) ModLogger.Info($"[AUDIO-RESET:{tag}] Counters are already 0, level={audioManager.m_CurrentAudioOcclusionLevel}");
                return;
            }

            audioManager.m_InsideHeavyOcclusionTriggerCount = 0;
            audioManager.m_InsideMediumOcclusionTriggerCount = 0;
            audioManager.m_InsideMildOcclusionTriggerCount = 0;
            audioManager.UpdateAudioOcclusion();

            ModLogger.Info($"[AUDIO-RESET:{tag}] Occlusion counters reset (heavy={heavy}, medium={medium}, mild={mild}) -> level={audioManager.m_CurrentAudioOcclusionLevel}");
        }

        // Diagnostics: describes the occlusion counters and the current level.
        public static string DescribeAudioOcclusion()
        {
            var audioManager = GameAudioManager.Instance;
            if (audioManager == null) return "GameAudioManager=null";
            return $"heavy={audioManager.m_InsideHeavyOcclusionTriggerCount} medium={audioManager.m_InsideMediumOcclusionTriggerCount} " +
                   $"mild={audioManager.m_InsideMildOcclusionTriggerCount} level={audioManager.m_CurrentAudioOcclusionLevel} modFlag={s_IsGlobalAudioOccluded}";
        }

        private static IEnumerator RetrySetAudioOcclusion(bool occlude)
        {
            // Wait for GameAudioManager to come up (10 second cap).
            float waited = 0f;
            while (GameAudioManager.Instance == null && waited < 10f)
            {
                yield return new WaitForSeconds(0.5f);
                waited += 0.5f;
            }

            if (GameAudioManager.Instance == null)
            {
                if (ModLogger.IsVerbose) ModLogger.Info("[AUDIO] GameAudioManager still null after 10s, occlusion could not be applied.");
                yield break;
            }

            SetAudioOcclusion(occlude);
        }

        // Plays the door open + close sound effects on a clone door transition,
        // reproducing the feel of the vanilla LoadScene transition.
        public static void PlayDoorTransitionSound()
        {
            GameObject playerGameObject = GameManager.GetPlayerObject();
            GameObject cameraGameObject = GameManager.GetMainCamera()?.gameObject;
            GameObject audioGameObject = GameAudioManager.Instance?.gameObject;

            // Wakes up the Wwise pipeline; without it the first sound is swallowed.
            GameAudioManager.PlayGUIButtonClick();

            // Fired on three targets at once - this is the combination that reliably plays.
            if (audioGameObject != null)
            {
                GameAudioManager.PlaySound("Play_SndMechDoorWoodOpen1", audioGameObject);
                GameAudioManager.PlaySound("Play_DoorMiscWhooshAOpen", audioGameObject);
            }
            if (cameraGameObject != null)
            {
                GameAudioManager.PlaySound("Play_SndMechDoorWoodOpen1", cameraGameObject);
            }
            if (playerGameObject != null)
            {
                GameAudioManager.PlaySound("Play_SndMechDoorWoodOpen1", playerGameObject);
            }

            // Closing sound follows after a short delay.
            MelonCoroutines.Start(PlayDoorCloseDelayed(playerGameObject, cameraGameObject, audioGameObject));

            if (ModLogger.IsVerbose)
                ModLogger.Info("[AUDIO] Door opening sound played, the closing sound will follow after a delay.");
        }

        private static IEnumerator PlayDoorCloseDelayed(GameObject playerGameObject, GameObject cameraGameObject, GameObject audioGameObject)
        {
            yield return new WaitForSeconds(0.6f);

            if (audioGameObject != null)
            {
                GameAudioManager.PlaySound("Play_SndMechDoorWoodClose1", audioGameObject);
                GameAudioManager.PlaySound("Play_DoorMiscWhooshAClose", audioGameObject);
            }
            if (cameraGameObject != null)
            {
                GameAudioManager.PlaySound("Play_SndMechDoorWoodClose1", cameraGameObject);
            }
            if (playerGameObject != null)
            {
                GameAudioManager.PlaySound("Play_SndMechDoorWoodClose1", playerGameObject);
            }

            if (ModLogger.IsVerbose)
                ModLogger.Info("[AUDIO] Door closing sound played.");
        }
    }
}
