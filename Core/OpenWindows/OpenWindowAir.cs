using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class OpenWindowAir
    {
        // An open window lets the outdoors in: the room's air moves toward the outdoor air through the indoor space's temperature delta, and the outdoor wind loop plays at the nearest open window.

        private const float OPEN_AIR_HALF_MINUTES = 10f;
        // Wide and eased: 0.8 to 4 m in a straight line and a 0.4 s stop were heard as abrupt.
        private const float OPEN_AIR_SOUND_FULL_WITHIN = 0.5f;   // metres from the glass
        private const float OPEN_AIR_SOUND_GONE_AT = 6f;
        private const float OPEN_AIR_SOUND_FADE_MILLISECONDS = 1500f;
        // The level follows its target with this time constant, so steps and the first start glide.
        private const float OPEN_AIR_SOUND_GLIDE_SECONDS = 0.35f;

        private static IndoorSpaceTrigger s_OpenAirSpace;
        private static float s_OpenAirDelta;
        private static bool s_OpenAirFailed;

        private static GameObject s_OpenAirEmitter;
        private static uint s_OpenAirWindId;
        private static float s_OpenAirGain = -1f;

        // Every frame from OnUpdate, after the sashes.
        internal static void TickOpenWindowAir()
        {
            if (s_OpenAirFailed) return;
            try
            {
                int open = 0;
                // On the fields: Unity's math, Vector3.zero and null tests leave garbage every frame (NoGarbageMath.cs).
                Vector3 nearest = new Vector3(0f, 0f, 0f);
                float nearestDistance = float.MaxValue;
                Camera main = GameManager.GetMainCamera();
                bool mainAlive = LiveObjectCheck.IsAlive(main);
                Vector3 eye = mainAlive ? main.transform.position : new Vector3(0f, 0f, 0f);
                for (int index = 0; index < SeamlessInteriorsMod.s_WindowPortalOpenings.Count; index++)
                {
                    if (!SeamlessInteriorsMod.IsPaneBroken(index)) continue;
                    open++;
                    float brokenDistance = NoGarbageMath.Distance(eye, SeamlessInteriorsMod.s_WindowPortalOpenings[index].GlassCenter);
                    if (brokenDistance < nearestDistance) { nearestDistance = brokenDistance; nearest = SeamlessInteriorsMod.s_WindowPortalOpenings[index].GlassCenter; }
                }
                foreach (var sash in WindowSashes.s_WindowSashes)
                {
                    // A broken pane is counted once above, whatever its sashes do.
                    if (!WindowWeather.IsSashOpenToAir(sash) || SeamlessInteriorsMod.IsPaneBroken(sash.Opening)) continue;
                    open++;
                    var opening = SeamlessInteriorsMod.s_WindowPortalOpenings[sash.Opening];
                    float distance = NoGarbageMath.Distance(eye, opening.GlassCenter);
                    if (distance < nearestDistance) { nearestDistance = distance; nearest = opening.GlassCenter; }
                }

                TickOpenWindowCooling(open);
                TickOpenWindowSound(open > 0 && mainAlive, nearest, nearestDistance);
                TickWindowEar(main);
            }
            catch (System.Exception exception)
            {
                s_OpenAirFailed = true;
                try { ResetOpenWindowAir(); } catch (System.Exception cleanupException) { ModLogger.ErrorOnce("[OPEN-WINDOW] ResetOpenWindowAir failed", cleanupException); }
                ModLogger.ErrorOnce("[OPEN-WINDOW] Turned off after an error", exception);
            }
        }

        private static void TickOpenWindowCooling(int open)
        {
            // Follows the space the player is in; another space starts again from no change.
            IndoorSpaceTrigger space = VanillaView.s_EnteredSpaceId != null && VanillaView.s_EnteredSpaceId == SeamlessInteriorsMod.s_WindowPortalInstanceId ? VanillaView.s_EnteredSpace : null;
            if (!NoGarbageMath.SameObject(space, s_OpenAirSpace))   // Unity's != and == leave garbage (NoGarbageMath.cs)
            {
                if (LiveObjectCheck.IsAlive(s_OpenAirSpace)) s_OpenAirSpace.m_TemperatureDeltaCelsius = 0f;
                s_OpenAirSpace = space;
                s_OpenAirDelta = 0f;
            }
            if (!LiveObjectCheck.IsAlive(space)) return;

            var weather = GameManager.GetWeatherComponent();
            var timeOfDay = GameManager.GetTimeOfDayComponent();
            if (!LiveObjectCheck.IsAlive(weather) || !LiveObjectCheck.IsAlive(timeOfDay)) return;

            // The room as it would be with every window shut, and the air outside it.
            float room = weather.m_CurrentTemperatureWithoutHeatSources - s_OpenAirDelta;
            float outdoor = weather.m_BaseTemperature - weather.m_CurrentBlizzardDegreesDrop;
            float target = open > 0 ? outdoor - room : 0f;

            // Game minutes, so passing time and sleeping count; each open window halves the half-life.
            float minutes = timeOfDay.GetTODMinutes(Time.deltaTime);
            if (minutes <= 0f) return;
            float half = OPEN_AIR_HALF_MINUTES / System.Math.Max(open, 1);
            s_OpenAirDelta = target + (s_OpenAirDelta - target) * (float)System.Math.Pow(0.5f, minutes / half);
            if (open == 0 && System.Math.Abs(s_OpenAirDelta) < 0.01f) s_OpenAirDelta = 0f;
            space.m_TemperatureDeltaCelsius = s_OpenAirDelta;
        }

        private static void TickOpenWindowSound(bool wanted, Vector3 window, float distance)
        {
            if (!wanted) { StopOpenWindowSound(); return; }

            if (!LiveObjectCheck.IsAlive(s_OpenAirEmitter))
            {
                s_OpenAirEmitter = new GameObject("SI_OpenWindowWind");
                Object.DontDestroyOnLoad(s_OpenAirEmitter);
                AkSoundEngine.RegisterGameObj(s_OpenAirEmitter, s_OpenAirEmitter.name);
                s_OpenAirGain = -1f;
            }
            s_OpenAirEmitter.transform.position = window;

            // Heard only by the listener, at a level set by the distance to the glass, eased at both ends.
            float far = NoGarbageMath.Clamp01((distance - OPEN_AIR_SOUND_FULL_WITHIN) / (OPEN_AIR_SOUND_GONE_AT - OPEN_AIR_SOUND_FULL_WITHIN));
            float target = 1f - far * far * (3f - 2f * far);

            bool starting = s_OpenAirWindId == 0 || AkSoundEngine.GetEventIDFromPlayingID(s_OpenAirWindId) != RoomSound.OutdoorWindEvent;
            if (starting) s_OpenAirGain = 0f;   // a new loop rises from silence
            float gain = s_OpenAirGain < 0f ? target : NoGarbageMath.Lerp(s_OpenAirGain, target, 1f - (float)System.Math.Exp(-Time.unscaledDeltaTime / OPEN_AIR_SOUND_GLIDE_SECONDS));
            Camera main = GameManager.GetMainCamera();
            var listener = LiveObjectCheck.IsAlive(main) ? main.GetComponent<AkAudioListener>() : null;
            if (LiveObjectCheck.IsAlive(listener) && (starting || System.Math.Abs(gain - s_OpenAirGain) > 0.002f))
                AkSoundEngine.SetGameObjectOutputBusVolume(s_OpenAirEmitter, listener.gameObject, gain);
            s_OpenAirGain = gain;

            if (starting) s_OpenAirWindId = AkSoundEngine.PostEvent(RoomSound.OutdoorWindEvent, s_OpenAirEmitter);
        }

        private static void StopOpenWindowSound()
        {
            if (s_OpenAirWindId != 0)
            {
                AkSoundEngine.StopPlayingID(s_OpenAirWindId, (int)OPEN_AIR_SOUND_FADE_MILLISECONDS, AkCurveInterpolation.AkCurveInterpolation_Linear);
                s_OpenAirWindId = 0;
            }
        }

        // Animals outside are heard at the window: a second listener stands where the nearest window's view out is taken from, loud beside an open window and quiet through shut glass.
        private const float WINDOW_EAR_SHUT_GAIN = 0.25f;
        private const float WINDOW_EAR_SCAN_SECONDS = 1f;
        private static GameObject s_WindowEar;
        private static readonly System.Collections.Generic.List<GameObject> s_WindowEarEmitters = new System.Collections.Generic.List<GameObject>();
        private static float s_WindowEarGain = -1f;
        private static float s_WindowEarNextScan;

        private static void TickWindowEar(Camera main)
        {
            if (!SeamlessInteriorsMod.s_IsPlayerInsideClone || !LiveObjectCheck.IsAlive(main) || SeamlessInteriorsMod.s_WindowPortalOpenings.Count == 0) { DropWindowEar(); return; }

            Vector3 eye = main.transform.position;
            int nearest = -1; float nearestDistance = float.MaxValue;
            for (int index = 0; index < SeamlessInteriorsMod.s_WindowPortalOpenings.Count && index < SeamlessInteriorsMod.s_WindowPortalDelta.Count; index++)
            {
                float distance = NoGarbageMath.Distance(eye, SeamlessInteriorsMod.s_WindowPortalOpenings[index].GlassCenter);   // on the fields (NoGarbageMath.cs)
                if (distance < nearestDistance) { nearestDistance = distance; nearest = index; }
            }
            if (nearest < 0) { DropWindowEar(); return; }

            if (!LiveObjectCheck.IsAlive(s_WindowEar))
            {
                s_WindowEar = new GameObject("SI_WindowEar");
                Object.DontDestroyOnLoad(s_WindowEar);
                AkSoundEngine.RegisterGameObj(s_WindowEar, s_WindowEar.name);
                s_WindowEarGain = -1f;
                s_WindowEarNextScan = 0f;
            }
            Transform mainTransform = main.transform;
            AkSoundEngine.SetObjectPosition(s_WindowEar, NoGarbageMath.Add(eye, SeamlessInteriorsMod.s_WindowPortalDelta[nearest]), mainTransform.forward, mainTransform.up);

            // How open that window is, eased with its sash, and how near the player stands to it.
            var sash = WindowSashes.SashOf(nearest);
            float open = sash != null ? NoGarbageMath.Clamp01(sash.Shown) : 0f;
            float far = NoGarbageMath.Clamp01((nearestDistance - OPEN_AIR_SOUND_FULL_WITHIN) / (OPEN_AIR_SOUND_GONE_AT - OPEN_AIR_SOUND_FULL_WITHIN));
            float target = (1f - far * far * (3f - 2f * far)) * NoGarbageMath.Lerp(WINDOW_EAR_SHUT_GAIN, 1f, open);
            float gain = s_WindowEarGain < 0f ? target : NoGarbageMath.Lerp(s_WindowEarGain, target, 1f - (float)System.Math.Exp(-Time.unscaledDeltaTime / OPEN_AIR_SOUND_GLIDE_SECONDS));

            bool added = false;
            float unscaledNow = Time.unscaledTime;
            if (unscaledNow >= s_WindowEarNextScan)
            {
                s_WindowEarNextScan = unscaledNow + WINDOW_EAR_SCAN_SECONDS;
                s_WindowEarEmitters.RemoveAll(gameObject => !LiveObjectCheck.IsAlive(gameObject));
                added = ListenToAnimalsAtWindow();
            }
            if (added || s_WindowEarGain < 0f || System.Math.Abs(gain - s_WindowEarGain) > 0.002f)
                foreach (var gameObject in s_WindowEarEmitters)
                    if (LiveObjectCheck.IsAlive(gameObject)) AkSoundEngine.SetGameObjectOutputBusVolume(gameObject, s_WindowEar, gain);
            s_WindowEarGain = gain;
        }

        // Adds every animal's sound objects not yet heard at the window, from the game's own animal list; true when one was added.
        private static bool ListenToAnimalsAtWindow()
        {
            bool added = false;
            var animals = BaseAiManager.m_BaseAis;
            for (int animalIndex = 0; animals != null && animalIndex < animals.Count; animalIndex++)
            {
                var baseAi = animals[animalIndex];
                if (!LiveObjectCheck.IsAlive(baseAi)) continue;
                // An animal's calls play on its sound child (Audio_WildlifeWolf), not on itself.
                foreach (var wwiseGameObject in baseAi.GetComponentsInChildren<AkGameObj>(true))
                {
                    var gameObject = wwiseGameObject.gameObject;
                    if (s_WindowEarEmitters.Contains(gameObject)) continue;
                    AkSoundEngine.AddListener(gameObject, s_WindowEar);
                    s_WindowEarEmitters.Add(gameObject);
                    added = true;
                }
            }
            return added;
        }

        private static void DropWindowEar()
        {
            if (s_WindowEar == null) return;
            foreach (var gameObject in s_WindowEarEmitters)
                if (gameObject != null) AkSoundEngine.RemoveListener(gameObject, s_WindowEar);
            s_WindowEarEmitters.Clear();
            AkSoundEngine.UnregisterGameObj(s_WindowEar);
            Object.Destroy(s_WindowEar);
            s_WindowEar = null;
            s_WindowEarGain = -1f;
        }

        private static void ResetOpenWindowAir()
        {
            DropWindowEar();
            StopOpenWindowSound();
            if (s_OpenAirSpace != null) s_OpenAirSpace.m_TemperatureDeltaCelsius = 0f;
            s_OpenAirSpace = null;
            s_OpenAirDelta = 0f;
        }
    }
}
