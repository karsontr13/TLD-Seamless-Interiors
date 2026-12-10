using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowFrostState
    {
        // How long a cleaned window stays clean, and how much faster frost returns in heavy weather.
        internal static void RegisterPreferences(MelonPreferences_Category category)
        {
            WindowFrostReturnHoursEntry = category.CreateEntry<float>(
                "WindowFrostReturnHours",
                48f,
                "Windows Frost Over Again After",
                "Game hours until a cleaned window frosts over again. A fire burning in the building holds the count at zero. Heavy snow and blizzards shorten it. 0: a cleaned window stays clean for ever."
            );
            s_PrefWindowFrostHeavySnowRate = category.CreateEntry<float>(
                "WindowFrostHeavySnowRate",
                2f,
                "Window Frost Rate In Heavy Snow",
                "How many times faster a cleaned window frosts over again while it is snowing heavily. 1: no faster."
            );
            s_PrefWindowFrostBlizzardRate = category.CreateEntry<float>(
                "WindowFrostBlizzardRate",
                4f,
                "Window Frost Rate In A Blizzard",
                "How many times faster a cleaned window frosts over again during a blizzard. 1: no faster."
            );
        }

        // One cleaned-or-frosted state per window shared by both directions, keyed by shell window index, saved with the game's save and forgotten at the main menu.
        internal static readonly Dictionary<string, Dictionary<int, bool>> s_WindowCleaned
            = new Dictionary<string, Dictionary<int, bool>>();

        // Room windows with no window outside are recorded by their own room window number in the same file.
        internal static readonly Dictionary<string, Dictionary<int, bool>> s_RoomWindowCleaned
            = new Dictionary<string, Dictionary<int, bool>>();

        // A cleaned window frosts over again after the configured game hours, decided when it is asked about and deferred while it is being drawn.
        internal static readonly Dictionary<string, Dictionary<int, float>> s_WindowCleanedHour
            = new Dictionary<string, Dictionary<int, float>>();
        internal static readonly Dictionary<string, Dictionary<int, float>> s_RoomWindowCleanedHour
            = new Dictionary<string, Dictionary<int, float>>();

        internal static MelonPreferences_Entry<float> WindowFrostReturnHoursEntry { get; private set; }
        public static float WindowFrostReturnHours
        {
            get { return WindowFrostReturnHoursEntry != null ? WindowFrostReturnHoursEntry.Value : 48f; }
            set { if (WindowFrostReturnHoursEntry != null) WindowFrostReturnHoursEntry.Value = value; }
        }

        // Asked for every window every frame from outside, so read from the game once a frame.
        private static int s_WindowHoursFrame = -1;
        private static float s_WindowGameHoursNow;
        internal static float WindowGameHoursNow()
        {
            int frame = UnityEngine.Time.frameCount;
            if (frame != s_WindowHoursFrame)
            {
                s_WindowHoursFrame = frame;
                s_WindowGameHoursNow = SaveIdentity.GetHoursPlayedSafe();
            }
            return s_WindowGameHoursNow;
        }

        // The hour every window is timed against: game hours played, plus the hours heavy weather
        // has added (see HEAVY WEATHER below).
        internal static float WindowHoursNow()
        {
            EnsureWindowFrostBonusLoaded();
            return WindowGameHoursNow() + s_WindowFrostBonusHours;
        }

        // Heavy weather brings the frost back sooner: one saved "bonus hours" number grows by (rate - 1) per game hour of heavy weather, and each window is timed against game hours plus the bonus.
        private static MelonPreferences_Entry<float> s_PrefWindowFrostHeavySnowRate;
        private static MelonPreferences_Entry<float> s_PrefWindowFrostBlizzardRate;
        private static float WindowFrostHeavySnowRate
        {
            get { return s_PrefWindowFrostHeavySnowRate != null ? s_PrefWindowFrostHeavySnowRate.Value : 2f; }
            set { if (s_PrefWindowFrostHeavySnowRate != null) s_PrefWindowFrostHeavySnowRate.Value = value; }
        }
        private static float WindowFrostBlizzardRate
        {
            get { return s_PrefWindowFrostBlizzardRate != null ? s_PrefWindowFrostBlizzardRate.Value : 4f; }
            set { if (s_PrefWindowFrostBlizzardRate != null) s_PrefWindowFrostBlizzardRate.Value = value; }
        }

        private static float s_WindowFrostBonusHours;
        private static string s_WindowFrostBonusSaveName;
        private static bool s_WindowFrostBonusOnDisk;
        private static float s_WindowFrostWeatherTickAt;
        private static float s_WindowFrostWeatherLastHour = -1f;
        private static float s_WindowFrostWeatherRate = 1f;
        private static bool s_WindowFrostWeatherFailed;

        // Longer than this between two looks is a load or another save, not time that passed in
        // this weather. Sleeping and passing time are seen an hour or so at a time.
        private const float WINDOW_FROST_WEATHER_MAXIMUM_STEP_HOURS = 6f;

        private static string GetWindowFrostBonusEntryName()
        {
            return "windowfrost.json";
        }

        internal static void EnsureWindowFrostBonusLoaded()
        {
            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (saveName == s_WindowFrostBonusSaveName) return;
            s_WindowFrostBonusSaveName = saveName;
            s_WindowFrostBonusHours = 0f;
            s_WindowFrostBonusOnDisk = false;
            s_WindowFrostWeatherLastHour = -1f;
            s_WindowFrostWeatherRate = 1f;
            WindowCover.s_WindowSnowHours = 0f;
            WindowCover.s_WindowSnowWeight = 0f;
            WindowSnowIngress.ResetWindowDriftWeather();

            try
            {
                string path = GetWindowFrostBonusEntryName();
                if (path == null || !ModServices.Saves.Exists(path)) return;
                s_WindowFrostBonusOnDisk = true;

                string json = ModServices.Saves.Read(path);
                int foundIndex = json.IndexOf("\"bonusHours\"", System.StringComparison.Ordinal);
                int colon = foundIndex < 0 ? -1 : json.IndexOf(':', foundIndex);
                int end = colon < 0 ? -1 : json.IndexOfAny(new[] { ',', '}' }, colon);
                float hours;
                if (end > colon && float.TryParse(json.Substring(colon + 1, end - colon - 1).Trim(), System.Globalization.NumberStyles.Float,
                                                  System.Globalization.CultureInfo.InvariantCulture, out hours) && hours > 0f)
                    s_WindowFrostBonusHours = hours;
                WindowCover.s_WindowSnowHours = Mathf.Max(0f, WindowCover.ReadJsonFloat(json, "\"snowHours\"", 0f));
                WindowSnowIngress.ReadWindowDriftWeather(json);
            }
            catch (System.Exception exception)
            {
                // Unreadable is treated as absent: no bonus, as before this existed.
                ModLogger.ErrorOnce("[WINDOW-FROST] The heavy weather file could not be read", exception);
            }
        }

        private static void SaveWindowFrostBonus()
        {
            if (SaveGameSystem.m_CurrentSaveName != s_WindowFrostBonusSaveName) return;
            // No heavy weather yet and nothing on disk: leave it that way.
            if (s_WindowFrostBonusHours <= 0f && WindowCover.s_WindowSnowHours <= 0f && !WindowSnowIngress.HasWindowDriftWeather() && !s_WindowFrostBonusOnDisk) return;
            string path = GetWindowFrostBonusEntryName();
            if (path == null) return;
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            ModServices.Saves.Write(path, "{\"v\":1,\"bonusHours\":" + s_WindowFrostBonusHours.ToString("0.###", invariant)
                                     + ",\"snowHours\":" + WindowCover.s_WindowSnowHours.ToString("0.###", invariant)
                                     + ",\"driftHours\":[" + WindowSnowIngress.WriteWindowDriftWeather() + "]}");
            s_WindowFrostBonusOnDisk = true;
        }

        internal static void TickWindowFrostWeather()
        {
            if (s_WindowFrostWeatherFailed) return;
            float real = UnityEngine.Time.realtimeSinceStartup;
            if (real < s_WindowFrostWeatherTickAt) return;
            s_WindowFrostWeatherTickAt = real + 1f;

            try
            {
                EnsureWindowFrostBonusLoaded();

                // A load: whatever the clock does across it is not time spent in this weather.
                float now = WindowGameHoursNow();
                if (SeamlessInteriorsMod.s_ScreenHeldBlack || now < 0.05f) { s_WindowFrostWeatherLastHour = -1f; return; }

                float last = s_WindowFrostWeatherLastHour;
                s_WindowFrostWeatherLastHour = now;

                Weather weather = GameManager.GetWeatherComponent();
                if (weather == null) return;
                WeatherStage stage = weather.GetWeatherStage();
                float rate = stage == WeatherStage.Blizzard ? WindowFrostBlizzardRate
                           : stage == WeatherStage.HeavySnow ? WindowFrostHeavySnowRate : 1f;
                if (rate < 1f) rate = 1f;

                // The hours since the last look are counted at the rate that held over them.
                float passed = now - last;
                if (last >= 0f && passed > 0f && passed <= WINDOW_FROST_WEATHER_MAXIMUM_STEP_HOURS && s_WindowFrostWeatherRate > 1f)
                    s_WindowFrostBonusHours += passed * (s_WindowFrostWeatherRate - 1f);
                // Snow on the windows, counted the same way at the weight that held over those hours.
                if (last >= 0f && passed > 0f && passed <= WINDOW_FROST_WEATHER_MAXIMUM_STEP_HOURS && WindowCover.s_WindowSnowWeight > 0f)
                    WindowCover.s_WindowSnowHours += passed * WindowCover.s_WindowSnowWeight;
                WindowCover.s_WindowSnowWeight = WindowCover.WindowSnowWeightOf(stage);
                // Snow blown in through open windows, counted per wind direction the same way.
                bool counted = last >= 0f && passed > 0f && passed <= WINDOW_FROST_WEATHER_MAXIMUM_STEP_HOURS;
                WindowSnowIngress.TickWindowDriftWeather(counted ? passed : 0f, WindowCover.s_WindowSnowWeight);

                if (rate != s_WindowFrostWeatherRate)
                {
                    s_WindowFrostWeatherRate = rate;
                    ModLogger.Info($"[WINDOW-FROST] Weather: {stage}. Frost returns at {rate:0.#}x ({s_WindowFrostBonusHours:F1} hours added by heavy weather so far).");
                }
            }
            catch (System.Exception exception)
            {
                // Retire on the first failure rather than throw every second; the windows keep working.
                s_WindowFrostWeatherFailed = true;
                ModLogger.ErrorOnce("[WINDOW-FROST] The weather check turned off after an error", exception);
            }
        }

        private static void StampWindowCleanedHour(Dictionary<string, Dictionary<int, float>> hours, string instanceId, int window, bool cleaned)
        {
            Dictionary<int, float> hoursByWindow;
            if (!hours.TryGetValue(instanceId, out hoursByWindow))
            {
                if (!cleaned) return;
                hoursByWindow = new Dictionary<int, float>();
                hours[instanceId] = hoursByWindow;
            }
            if (cleaned) hoursByWindow[window] = WindowHoursNow();
            else hoursByWindow.Remove(window);
        }

        // True when a window on record as cleaned has been clean long enough, and the record now
        // says frosted. Changes the record only; whoever draws the window follows it.
        private static bool HasWindowFrostedOverAgain(Dictionary<string, Dictionary<int, float>> hours, Dictionary<int, bool> building,
                                                      string instanceId, int window, bool roomWindow)
        {
            // The game's clock reads 0 until a load has restored it.
            if (WindowGameHoursNow() < 0.05f) return false;
            float now = WindowHoursNow();

            Dictionary<int, float> hoursByWindow;
            if (!hours.TryGetValue(instanceId, out hoursByWindow))
            {
                hoursByWindow = new Dictionary<int, float>();
                hours[instanceId] = hoursByWindow;
            }
            float hour;
            if (!hoursByWindow.TryGetValue(window, out hour))
            {
                hoursByWindow[window] = now;
                return false;
            }

            float after = WindowFrostReturnHours;
            if (after <= 0f || now - hour < after) return false;
            // The cover layers grow the frost in sight, so the record can turn while seen; the old
            // all-at-once frost waits until the window is out of sight.
            if ((!CoverLayers.WindowCoverLayers || !CoverLayers.WindowCoverBuildUp) && IsWindowBeingDrawn(instanceId, window, roomWindow)) return false;

            building[window] = false;
            hoursByWindow.Remove(window);
            ModLogger.Info($"[WINDOW-FROST] {instanceId}: {(roomWindow ? "room" : "building")} window {window} frosted over again after {now - hour:F1} hours clean.");
            return true;
        }

        // From inside, a window with any part of its opening in the player's view; from outside, a window whose view into the room is showing or fading; others change unseen.
        private static bool IsWindowBeingDrawn(string instanceId, int window, bool roomWindow)
        {
            if (WindowPortals.s_WindowPortalInstanceId == instanceId)
            {
                for (int index = 0; index < WindowPortals.s_WindowPortalOpenings.Count; index++)
                {
                    if (roomWindow ? index != window : (index >= WindowPortals.s_WindowPortalSpot.Count || WindowPortals.s_WindowPortalSpot[index] != window)) continue;
                    var opening = WindowPortals.s_WindowPortalOpenings[index];
                    Vector3 corner = opening.PortalCenter - opening.Right * (opening.Width * 0.5f) - opening.Up * (opening.Height * 0.5f);
                    if (WindowPortals.IsWindowOpeningOnScreen(opening, corner)) return true;
                }
                return false;
            }
            if (roomWindow) return false;
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
            {
                var outsideInBuilding = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                if (outsideInBuilding.InstanceId != instanceId || outsideInBuilding.Level <= 0f) continue;
                if (ViewFade.OutsideInPaneLevel(outsideInBuilding, window) > 0f) return true;
                // The second pane of a double window is drawn by its leader's view.
                int leader = window < outsideInBuilding.Apertures.Count ? outsideInBuilding.Apertures[window].ViewFollows : -1;
                if (leader >= 0 && ViewFade.OutsideInPaneLevel(outsideInBuilding, leader) > 0f) return true;
            }
            return false;
        }

        private static readonly Dictionary<string, WindowFrostFires> s_WindowFrostFires = new Dictionary<string, WindowFrostFires>();
        private static readonly List<string> s_WindowFrostFireIds = new List<string>();
        private static readonly List<int> s_WindowFrostFireWindows = new List<int>();
        private static float s_WindowFrostFireTickAt;
        private static bool s_WindowFrostFireFailed;

        internal static void TickWindowFrostFires()
        {
            if (s_WindowFrostFireFailed) return;
            float real = UnityEngine.Time.realtimeSinceStartup;
            if (real < s_WindowFrostFireTickAt) return;
            s_WindowFrostFireTickAt = real + 1f;

            try
            {
                // A load is switching the rooms on and off behind a black screen; a room still being built is skipped below.
                if (SeamlessInteriorsMod.s_ScreenHeldBlack) return;
                if (WindowGameHoursNow() < 0.05f) return;
                float now = WindowHoursNow();

                s_WindowFrostFireIds.Clear();
                foreach (var pair in s_WindowCleanedHour) if (pair.Value.Count > 0) s_WindowFrostFireIds.Add(pair.Key);
                foreach (var pair in s_RoomWindowCleanedHour)
                    if (pair.Value.Count > 0 && !s_WindowFrostFireIds.Contains(pair.Key)) s_WindowFrostFireIds.Add(pair.Key);

                for (int index = 0; index < s_WindowFrostFireIds.Count; index++)
                {
                    string instanceId = s_WindowFrostFireIds[index];
                    if (!IsFireBurningIn(instanceId, real)) continue;
                    HoldWindowHoursAt(s_WindowCleanedHour, instanceId, now);
                    HoldWindowHoursAt(s_RoomWindowCleanedHour, instanceId, now);
                }
            }
            catch (System.Exception exception)
            {
                // Retire on the first failure rather than throw every second; the windows keep working.
                s_WindowFrostFireFailed = true;
                ModLogger.ErrorOnce("[WINDOW-FROST] The fire check turned off after an error", exception);
            }
        }

        private static void HoldWindowHoursAt(Dictionary<string, Dictionary<int, float>> hours, string instanceId, float now)
        {
            Dictionary<int, float> hoursByWindow;
            if (!hours.TryGetValue(instanceId, out hoursByWindow) || hoursByWindow.Count == 0) return;
            s_WindowFrostFireWindows.Clear();
            foreach (var pair in hoursByWindow) s_WindowFrostFireWindows.Add(pair.Key);
            for (int index = 0; index < s_WindowFrostFireWindows.Count; index++) hoursByWindow[s_WindowFrostFireWindows[index]] = now;
        }

        private static bool IsFireBurningIn(string instanceId, float real)
        {
            SeamlessInteriorInstance instance;
            if (!ModServices.InteriorRegistry.ActiveInteriors.TryGetValue(instanceId, out instance) || instance == null) return false;
            if (!instance.RunCompleted || instance.IsCloningRoutineActive || instance.InteriorPersisted || instance.MasterInterior == null) return false;

            WindowFrostFires fires;
            if (!s_WindowFrostFires.TryGetValue(instanceId, out fires))
            {
                fires = new WindowFrostFires();
                s_WindowFrostFires[instanceId] = fires;
            }
            if (!ReferenceEquals(fires.Room, instance.MasterInterior) || real >= fires.NextScan)
            {
                fires.Room = instance.MasterInterior;
                fires.NextScan = real + ExteriorFireEffects.EXTERIOR_EFFECTS_FIRE_RESCAN_INTERVAL;
                fires.Fires.Clear();
                foreach (var fire in instance.MasterInterior.GetComponentsInChildren<Il2Cpp.Fire>(true))
                    if (fire != null) fires.Fires.Add(fire);
            }

            bool burning = false;
            // Only a fire that has caught counts, not one being lit; a lit stove reads FullBurn.
            for (int index = 0; index < fires.Fires.Count && !burning; index++)
                burning = FrozenTime.IsFireStillAlive(fires.Fires[index]) && fires.Fires[index].m_FireState == FireState.FullBurn;

            if (burning != fires.Burning)
            {
                fires.Burning = burning;
                ModLogger.Info($"[WINDOW-FROST] {instanceId}: {((burning ? "a fire is burning, cleaned windows are held at zero hours." : "the fire is out, cleaned windows are counting again."))}");
            }
            return burning;
        }

        // A room the player is standing in holds each pane's state itself (s_WindowPaneCleared), so
        // a pane the record now calls frosted is brought in line here. Once a second.
        private static float s_WindowFrostReturnCheckAt;
        private static bool s_WindowFrostReturnFailed;

        internal static void TickWindowFrostReturn()
        {
            if (s_WindowFrostReturnFailed || WindowPortals.s_WindowPortalInstanceId == null || WindowFrostReturnHours <= 0f) return;
            float real = UnityEngine.Time.realtimeSinceStartup;
            if (real < s_WindowFrostReturnCheckAt) return;
            s_WindowFrostReturnCheckAt = real + 1f;
            try
            {
                for (int index = 0; index < WindowPortals.s_WindowPortalOpenings.Count; index++)
                    if (RoomWindowPanes.IsWindowPaneCleared(index) && !IsRoomPaneCleaned(WindowPortals.s_WindowPortalInstanceId, index)) RoomWindowPanes.ApplyWindowPane(index, false);
            }
            catch (System.Exception exception)
            {
                // Retire on the first failure rather than throw every second; the windows keep working.
                s_WindowFrostReturnFailed = true;
                ModLogger.ErrorOnce("[WINDOW-FROST] The check for the room the player is in turned off after an error", exception);
            }
        }

        internal static bool WindowCleanedDefault()
        {
            return SeamlessInteriorsMod.s_PrefClearWindowPanes != null && SeamlessInteriorsMod.s_PrefClearWindowPanes.Value;
        }

        // Buildings whose file has been read (or found absent) for the save named below.
        private static readonly HashSet<string> s_WindowStateLoaded = new HashSet<string>();
        private static string s_WindowStateSaveName;

        // A pretend half drawn by its neighbour's view shares that window's record, so inside and outside
        // agree: the room window behind both reads only the neighbour.
        internal static int SharedWindowRecord(string instanceId, int window)
        {
            for (int buildingIndex = 0; buildingIndex < OutsideInBuildings.s_OutsideInBuildings.Count; buildingIndex++)
            {
                var building = OutsideInBuildings.s_OutsideInBuildings[buildingIndex];
                if (building == null || building.InstanceId != instanceId) continue;
                if (window >= building.Apertures.Count) return window;
                var pane = building.Apertures[window];
                return pane.Pretend && pane.ViewFollows >= 0 ? pane.ViewFollows : window;
            }
            return window;
        }

        public static bool IsWindowCleaned(string instanceId, int window)
        {
            if (instanceId == null || window < 0) return WindowCleanedDefault();
            window = SharedWindowRecord(instanceId, window);

            EnsureWindowStateLoaded(instanceId);

            Dictionary<int, bool> building;
            bool cleaned;
            if (s_WindowCleaned.TryGetValue(instanceId, out building) && building.TryGetValue(window, out cleaned))
                return cleaned && !HasWindowFrostedOverAgain(s_WindowCleanedHour, building, instanceId, window, false);
            return WindowCleanedDefault();
        }

        // The call a clean-the-window interaction makes. Takes effect on whichever direction is
        // live: outside-in reads this every frame, and inside-out is told directly.
        public static void SetWindowCleaned(string instanceId, int window, bool cleaned)
        {
            if (instanceId == null || window < 0) return;
            window = SharedWindowRecord(instanceId, window);

            // Load first, or the write below would be the only thing on record for this building
            // and the next save would overwrite the file with it.
            EnsureWindowStateLoaded(instanceId);

            Dictionary<int, bool> building;
            if (!s_WindowCleaned.TryGetValue(instanceId, out building))
            {
                building = new Dictionary<int, bool>();
                s_WindowCleaned[instanceId] = building;
            }
            building[window] = cleaned;
            StampWindowCleanedHour(s_WindowCleanedHour, instanceId, window, cleaned);
#if SI_MULTIPLAYER
            SharedWindows.ShareWindowChange(SharedWindows.SHARED_BUILDING_WINDOW_FROST, instanceId, window, cleaned);
#endif

            if (WindowPortals.s_WindowPortalInstanceId == instanceId)
                for (int index = 0; index < WindowPortals.s_WindowPortalSpot.Count; index++)
                    if (WindowPortals.s_WindowPortalSpot[index] == window) RoomWindowPanes.ApplyWindowPane(index, cleaned);
        }

        // The same two calls for a room window that pairs with no window outside. Only the inside
        // ever shows it, so only the inside is told.
        public static bool IsRoomWindowCleaned(string instanceId, int roomWindow)
        {
            if (instanceId == null || roomWindow < 0) return WindowCleanedDefault();

            EnsureWindowStateLoaded(instanceId);

            Dictionary<int, bool> building;
            bool cleaned;
            if (s_RoomWindowCleaned.TryGetValue(instanceId, out building) && building.TryGetValue(roomWindow, out cleaned))
                return cleaned && !HasWindowFrostedOverAgain(s_RoomWindowCleanedHour, building, instanceId, roomWindow, true);
            return WindowCleanedDefault();
        }

        public static void SetRoomWindowCleaned(string instanceId, int roomWindow, bool cleaned)
        {
            if (instanceId == null || roomWindow < 0) return;

            EnsureWindowStateLoaded(instanceId);

            Dictionary<int, bool> building;
            if (!s_RoomWindowCleaned.TryGetValue(instanceId, out building))
            {
                building = new Dictionary<int, bool>();
                s_RoomWindowCleaned[instanceId] = building;
            }
            building[roomWindow] = cleaned;
            StampWindowCleanedHour(s_RoomWindowCleanedHour, instanceId, roomWindow, cleaned);
#if SI_MULTIPLAYER
            SharedWindows.ShareWindowChange(SharedWindows.SHARED_ROOM_WINDOW_FROST, instanceId, roomWindow, cleaned);
#endif

            if (WindowPortals.s_WindowPortalInstanceId == instanceId) RoomWindowPanes.ApplyWindowPane(roomWindow, cleaned);
        }

        // Which record a room window follows: its window outside when it has one, its own otherwise.
        internal static bool IsRoomPaneCleaned(string instanceId, int roomWindow)
        {
            int window = roomWindow >= 0 && roomWindow < WindowPortals.s_WindowPortalSpot.Count ? WindowPortals.s_WindowPortalSpot[roomWindow] : -1;
            return window >= 0 ? IsWindowCleaned(instanceId, window) : IsRoomWindowCleaned(instanceId, roomWindow);
        }

        // Every window of the building the player is at, from either side of its door.
        public static void SetAllWindowsCleaned(bool cleaned)
        {
            string instanceId = WindowPortals.s_WindowPortalInstanceId ?? OutsideInPortals.s_OutsideInInstanceId;
            if (instanceId == null) return;

            int windows = System.Math.Max(OutsideInPortals.s_OutsideInApertures.Count, 0);
            for (int index = 0; index < WindowPortals.s_WindowPortalSpot.Count; index++)
                if (WindowPortals.s_WindowPortalSpot[index] + 1 > windows) windows = WindowPortals.s_WindowPortalSpot[index] + 1;

            for (int window = 0; window < windows; window++)
            {
                SetWindowCleaned(instanceId, window, cleaned);
                WindowCover.SetWindowSnowCleared(instanceId, window, false, cleaned);
            }

            // Interior openings that paired with no shell window keep their own record.
            if (WindowPortals.s_WindowPortalInstanceId == instanceId)
                for (int index = 0; index < WindowPortals.s_WindowPortalSpot.Count; index++)
                    if (WindowPortals.s_WindowPortalSpot[index] < 0)
                    {
                        SetRoomWindowCleaned(instanceId, index, cleaned);
                        WindowCover.SetWindowSnowCleared(instanceId, index, true, cleaned);
                    }
        }

        private static bool AreAllWindowsCleaned()
        {
            string instanceId = WindowPortals.s_WindowPortalInstanceId ?? OutsideInPortals.s_OutsideInInstanceId;
            if (instanceId == null) return WindowCleanedDefault();

            int windows = OutsideInPortals.s_OutsideInApertures.Count;
            for (int index = 0; index < WindowPortals.s_WindowPortalSpot.Count; index++)
                if (WindowPortals.s_WindowPortalSpot[index] + 1 > windows) windows = WindowPortals.s_WindowPortalSpot[index] + 1;
            if (windows == 0) return WindowCleanedDefault();

            for (int window = 0; window < windows; window++)
                if (!IsWindowCleaned(instanceId, window)) return false;
            if (WindowPortals.s_WindowPortalInstanceId == instanceId)
                for (int index = 0; index < WindowPortals.s_WindowPortalSpot.Count; index++)
                    if (WindowPortals.s_WindowPortalSpot[index] < 0 && !IsRoomWindowCleaned(instanceId, index)) return false;
            return true;
        }

        // ─── Persistence ───

        private static string GetWindowStateEntryName(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            return instanceId + "_windows.json";
        }

        public static void ForgetAllWindowStates()
        {
            s_WindowCleaned.Clear();
            s_RoomWindowCleaned.Clear();
            s_WindowCleanedHour.Clear();
            s_RoomWindowCleanedHour.Clear();
            WindowCover.s_WindowSnowFrom.Clear();
            WindowCover.s_RoomWindowSnowFrom.Clear();
            WindowSashes.s_RoomWindowOpen.Clear();
            BrokenGlass.s_RoomWindowBrokenParts.Clear();
            WindowSnowIngress.s_RoomWindowDrift.Clear();
            WindowSnowIngress.s_RoomWindowDriftFrom.Clear();
            s_WindowFrostFires.Clear();
            s_WindowStateLoaded.Clear();
            s_WindowStateSaveName = null;
            // Read again from the file at the next use, like the windows.
            s_WindowFrostBonusSaveName = null;
            s_WindowFrostBonusHours = 0f;
            s_WindowFrostBonusOnDisk = false;
            s_WindowFrostWeatherLastHour = -1f;
            s_WindowFrostWeatherRate = 1f;
        }

        internal static void EnsureWindowStateLoaded(string instanceId)
        {
            // A different save name means everything held here belongs to another playthrough.
            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (saveName != s_WindowStateSaveName)
            {
                s_WindowStateSaveName = saveName;
                s_WindowCleaned.Clear();
                s_RoomWindowCleaned.Clear();
                s_WindowCleanedHour.Clear();
                s_RoomWindowCleanedHour.Clear();
                WindowCover.s_WindowSnowFrom.Clear();
                WindowCover.s_RoomWindowSnowFrom.Clear();
                WindowSashes.s_RoomWindowOpen.Clear();
                BrokenGlass.s_RoomWindowBrokenParts.Clear();
                WindowSnowIngress.s_RoomWindowDrift.Clear();
                WindowSnowIngress.s_RoomWindowDriftFrom.Clear();
                s_WindowFrostFires.Clear();
                s_WindowStateLoaded.Clear();
            }

            if (!s_WindowStateLoaded.Add(instanceId)) return;

            string path = GetWindowStateEntryName(instanceId);
            if (path == null || !ModServices.Saves.Exists(path)) return;

            try
            {
                string json = ModServices.Saves.Read(path);
                var building = new Dictionary<int, bool>();
                ReadWindowList(json, "\"cleaned\"", true, building);
                ReadWindowList(json, "\"frosted\"", false, building);
                if (building.Count > 0) s_WindowCleaned[instanceId] = building;

                // Absent from files written by older versions, which then load as they always did.
                var room = new Dictionary<int, bool>();
                ReadWindowList(json, "\"roomCleaned\"", true, room);
                ReadWindowList(json, "\"roomFrosted\"", false, room);
                if (room.Count > 0) s_RoomWindowCleaned[instanceId] = room;

                // Absent from files written by older versions: those windows' hours start counting
                // when they are first asked about (HasWindowFrostedOverAgain).
                var hours = new Dictionary<int, float>();
                ReadWindowHours(json, "\"cleanedAt\"", building, hours);
                if (hours.Count > 0) s_WindowCleanedHour[instanceId] = hours;
                var roomHours = new Dictionary<int, float>();
                ReadWindowHours(json, "\"roomCleanedAt\"", room, roomHours);
                if (roomHours.Count > 0) s_RoomWindowCleanedHour[instanceId] = roomHours;

                // Absent from files written by older versions: those windows count as fully snowed over.
                var snowFrom = new Dictionary<int, float>();
                WindowCover.ReadWindowValues(json, "\"snowFrom\"", snowFrom);
                if (snowFrom.Count > 0) WindowCover.s_WindowSnowFrom[instanceId] = snowFrom;
                var roomSnowFrom = new Dictionary<int, float>();
                WindowCover.ReadWindowValues(json, "\"roomSnowFrom\"", roomSnowFrom);
                if (roomSnowFrom.Count > 0) WindowCover.s_RoomWindowSnowFrom[instanceId] = roomSnowFrom;

                // Absent from files written by older versions: every window shut.
                var open = new Dictionary<int, bool>();
                ReadWindowList(json, "\"roomOpen\"", true, open);
                if (open.Count > 0) WindowSashes.s_RoomWindowOpen[instanceId] = new HashSet<int>(open.Keys);

                // Absent from files written by older versions: every pane whole. Read as window, broken parts.
                var broken = new Dictionary<int, float>();
                WindowCover.ReadWindowValues(json, "\"roomBroken\"", broken);
                if (broken.Count > 0)
                {
                    var parts = new Dictionary<int, int>();
                    foreach (var pair in broken) if (pair.Value > 0f) parts[pair.Key] = (int)pair.Value;
                    BrokenGlass.s_RoomWindowBrokenParts[instanceId] = parts;
                }

                // Absent from files written by older versions: no snow blown in.
                var drift = new Dictionary<int, float>();
                WindowCover.ReadWindowValues(json, "\"roomDrift\"", drift);
                if (drift.Count > 0) WindowSnowIngress.s_RoomWindowDrift[instanceId] = drift;
                var driftFrom = new Dictionary<int, float>();
                WindowCover.ReadWindowValues(json, "\"roomDriftFrom\"", driftFrom);
                if (driftFrom.Count > 0) WindowSnowIngress.s_RoomWindowDriftFrom[instanceId] = driftFrom;

                if (ModLogger.IsVerbose)
                    ModLogger.Info($"[WINDOW-LOAD] {instanceId}: state of {building.Count} windows and {room.Count} room-only windows read from the save.");
            }
            catch (System.Exception exception)
            {
                // Unreadable is treated as absent: every window falls back to the default, which is
                // how the building looked before this feature existed.
                ModLogger.ErrorOnce($"[WINDOW-LOAD] {instanceId}: window state file could not be read", exception);
            }
        }

        // Reads the integers of  "name":[1,2,3]  . Written by hand to match, so parsed by hand too,
        // the way Junk.cs reads its own flag.
        private static void ReadWindowList(string json, string name, bool cleaned, Dictionary<int, bool> into)
        {
            int foundIndex = json.IndexOf(name, System.StringComparison.Ordinal);
            if (foundIndex < 0) return;
            int open = json.IndexOf('[', foundIndex);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return;

            foreach (string part in json.Substring(open + 1, close - open - 1).Split(','))
            {
                int window;
                if (int.TryParse(part.Trim(), out window) && window >= 0) into[window] = cleaned;
            }
        }

        // Reads "name":[window,hour,...], the game hour each cleaned window was cleaned at; numbers use a point so the comma can separate entries.
        private static void ReadWindowHours(string json, string name, Dictionary<int, bool> cleaned, Dictionary<int, float> into)
        {
            int foundIndex = json.IndexOf(name, System.StringComparison.Ordinal);
            if (foundIndex < 0) return;
            int open = json.IndexOf('[', foundIndex);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return;

            string[] parts = json.Substring(open + 1, close - open - 1).Split(',');
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            for (int index = 0; index + 1 < parts.Length; index += 2)
            {
                int window;
                float hour;
                bool isCleaned;
                if (!int.TryParse(parts[index].Trim(), out window) || window < 0) continue;
                if (!float.TryParse(parts[index + 1].Trim(), System.Globalization.NumberStyles.Float, invariant, out hour)) continue;
                if (cleaned.TryGetValue(window, out isCleaned) && isCleaned) into[window] = hour;
            }
        }

        private static string WriteWindowHours(List<int> cleanedList, Dictionary<int, float> hours)
        {
            var parts = new List<string>();
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            if (hours != null)
                foreach (int window in cleanedList)
                {
                    float hour;
                    if (!hours.TryGetValue(window, out hour)) continue;
                    parts.Add(window.ToString(invariant));
                    parts.Add(hour.ToString("0.###", invariant));
                }
            return string.Join(",", parts);
        }

        public static void SaveAllWindowStates()
        {
            // Only buildings whose file has been read this session. One that was never loaded has
            // nothing in memory, and writing that would erase what is on disk.
            try { SaveWindowFrostBonus(); }
            catch (System.Exception exception)
            {
                ModLogger.ErrorOnce("[WINDOW-SAVE] The heavy weather file could not be written", exception);
            }

            foreach (string instanceId in s_WindowStateLoaded)
            {
                try { SaveWindowState(instanceId); }
                catch (System.Exception exception)
                {
                    ModLogger.ErrorOnce($"[WINDOW-SAVE] {instanceId}: window state could not be written", exception);
                }
            }
        }

        private static void SaveWindowState(string instanceId)
        {
            if (SaveGameSystem.m_CurrentSaveName != s_WindowStateSaveName) return;

            Dictionary<int, bool> building, room;
            bool any = s_WindowCleaned.TryGetValue(instanceId, out building) && building.Count > 0;
            bool anyRoom = s_RoomWindowCleaned.TryGetValue(instanceId, out room) && room.Count > 0;
            Dictionary<int, float> snowFrom, roomSnowFrom;
            bool anySnow = WindowCover.s_WindowSnowFrom.TryGetValue(instanceId, out snowFrom) && snowFrom.Count > 0;
            bool anyRoomSnow = WindowCover.s_RoomWindowSnowFrom.TryGetValue(instanceId, out roomSnowFrom) && roomSnowFrom.Count > 0;
            HashSet<int> openSet;
            var openList = new List<int>();
            if (WindowSashes.s_RoomWindowOpen.TryGetValue(instanceId, out openSet)) openList.AddRange(openSet);
            openList.Sort();
            Dictionary<int, int> brokenParts;
            var broken = new Dictionary<int, float>();
            if (BrokenGlass.s_RoomWindowBrokenParts.TryGetValue(instanceId, out brokenParts)) foreach (var pair in brokenParts) broken[pair.Key] = pair.Value;
            Dictionary<int, float> drift, driftFrom;
            bool anyDrift = WindowSnowIngress.s_RoomWindowDrift.TryGetValue(instanceId, out drift) && drift.Count > 0;
            WindowSnowIngress.s_RoomWindowDriftFrom.TryGetValue(instanceId, out driftFrom);

            string path = GetWindowStateEntryName(instanceId);
            if (path == null) return;

            // Nothing recorded and nothing on disk: leave it that way. An untouched building gets
            // no file.
            if (!any && !anyRoom && !anySnow && !anyRoomSnow && openList.Count == 0 && broken.Count == 0 && !anyDrift && !ModServices.Saves.Exists(path)) return;

            var cleanedList = new List<int>();
            var frostedList = new List<int>();
            if (any)
                foreach (var pair in building)
                    (pair.Value ? cleanedList : frostedList).Add(pair.Key);
            cleanedList.Sort();
            frostedList.Sort();

            var roomCleanedList = new List<int>();
            var roomFrostedList = new List<int>();
            if (anyRoom)
                foreach (var pair in room)
                    (pair.Value ? roomCleanedList : roomFrostedList).Add(pair.Key);
            roomCleanedList.Sort();
            roomFrostedList.Sort();

            Dictionary<int, float> hours, roomHours;
            s_WindowCleanedHour.TryGetValue(instanceId, out hours);
            s_RoomWindowCleanedHour.TryGetValue(instanceId, out roomHours);

            // Version stays 1: the room keys and the cleaned-at hours are additive, and a build
            // without them reads the building lists exactly as before and ignores the rest.
            string json = "{\"v\":1,\"cleaned\":[" + string.Join(",", cleanedList) + "],\"frosted\":[" + string.Join(",", frostedList) + "]"
                        + ",\"roomCleaned\":[" + string.Join(",", roomCleanedList) + "],\"roomFrosted\":[" + string.Join(",", roomFrostedList) + "]"
                        + ",\"cleanedAt\":[" + WriteWindowHours(cleanedList, hours) + "],\"roomCleanedAt\":[" + WriteWindowHours(roomCleanedList, roomHours) + "]"
                        + ",\"snowFrom\":[" + WindowCover.WriteWindowValues(snowFrom) + "],\"roomSnowFrom\":[" + WindowCover.WriteWindowValues(roomSnowFrom) + "]"
                        + ",\"roomOpen\":[" + string.Join(",", openList) + "],\"roomBroken\":[" + WindowCover.WriteWindowValues(broken) + "]"
                        + ",\"roomDrift\":[" + WindowCover.WriteWindowValues(drift) + "],\"roomDriftFrom\":[" + WindowCover.WriteWindowValues(driftFrom) + "]}";
            ModServices.Saves.Write(path, json);

            if (ModLogger.IsVerbose)
                ModLogger.Info($"[WINDOW-SAVE] {instanceId}: cleaned={cleanedList.Count} frosted={frostedList.Count} room-only cleaned={roomCleanedList.Count} frosted={roomFrostedList.Count}");
        }
    }
}
