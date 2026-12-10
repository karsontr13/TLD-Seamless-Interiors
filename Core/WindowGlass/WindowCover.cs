using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowCover
    {
        // How much of a window is covered, 0 to 1, in two layers. Frost: the hours
        // since it was cleaned over WindowFrostState.WindowFrostReturnHours. Snow: weighted snow hours since cleaned from outside.

        // Weighted snow hours for the whole save; a window keeps the value it was cleaned at.
        internal static float s_WindowSnowHours;
        internal static float s_WindowSnowWeight;
        private static float WindowSnowFullHours = 12f;
        public static float WindowSnowLightWeight = 0.5f;
        private static float WindowSnowHeavyWeight = 1f;
        private static float WindowSnowBlizzardWeight = 2f;

        internal static readonly Dictionary<string, Dictionary<int, float>> s_WindowSnowFrom = new Dictionary<string, Dictionary<int, float>>();
        internal static readonly Dictionary<string, Dictionary<int, float>> s_RoomWindowSnowFrom = new Dictionary<string, Dictionary<int, float>>();

        internal static float WindowSnowWeightOf(Il2Cpp.WeatherStage stage)
        {
            if (stage == Il2Cpp.WeatherStage.Blizzard) return WindowSnowBlizzardWeight;
            if (stage == Il2Cpp.WeatherStage.HeavySnow) return WindowSnowHeavyWeight;
            if (stage == Il2Cpp.WeatherStage.LightSnow) return WindowSnowLightWeight;
            return 0f;
        }

        internal static float WindowSnowHoursNow()
        {
            WindowFrostState.EnsureWindowFrostBonusLoaded();
            return s_WindowSnowHours;
        }

        // Cleaning from outside wipes the snow too; from inside it does not.
        public static void ClearWindowSnow(string instanceId, int window, bool roomWindow)
        {
            if (instanceId == null || window < 0) return;
            if (!roomWindow) window = WindowFrostState.SharedWindowRecord(instanceId, window);
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            var all = roomWindow ? s_RoomWindowSnowFrom : s_WindowSnowFrom;
            Dictionary<int, float> from;
            if (!all.TryGetValue(instanceId, out from)) { from = new Dictionary<int, float>(); all[instanceId] = from; }
            from[window] = WindowSnowHoursNow();
#if SI_MULTIPLAYER
            SharedWindows.ShareWindowChange(roomWindow ? SharedWindows.SHARED_ROOM_WINDOW_SNOW : SharedWindows.SHARED_BUILDING_WINDOW_SNOW, instanceId, window, true);
#endif
        }

        // The setting's clean-all and frost-all: cleared snow, or the record dropped so it reads full again.
        internal static void SetWindowSnowCleared(string instanceId, int window, bool roomWindow, bool cleared)
        {
            if (cleared) { ClearWindowSnow(instanceId, window, roomWindow); return; }
            if (!roomWindow) window = WindowFrostState.SharedWindowRecord(instanceId, window);
            Dictionary<int, float> from;
            if ((roomWindow ? s_RoomWindowSnowFrom : s_WindowSnowFrom).TryGetValue(instanceId, out from)) from.Remove(window);
#if SI_MULTIPLAYER
            SharedWindows.ShareWindowChange(roomWindow ? SharedWindows.SHARED_ROOM_WINDOW_SNOW : SharedWindows.SHARED_BUILDING_WINDOW_SNOW, instanceId, window, false);
#endif
        }

        // Frost and snow cover of a building window (roomWindow false) or a room-only window.
        public static void GetWindowCover(string instanceId, int window, bool roomWindow, out float frost, out float snow)
        {
            frost = 1f;
            snow = WindowFrostState.WindowCleanedDefault() ? 0f : 1f;
            if (instanceId == null || window < 0) return;
            if (!roomWindow) window = WindowFrostState.SharedWindowRecord(instanceId, window);

            bool cleaned = roomWindow ? WindowFrostState.IsRoomWindowCleaned(instanceId, window) : WindowFrostState.IsWindowCleaned(instanceId, window);
            // Build-up off: clean or frosted, nothing in between, and no snow.
            if (!CoverLayers.WindowCoverBuildUp) { frost = cleaned ? 0f : 1f; snow = 0f; return; }
            if (cleaned)
            {
                Dictionary<int, float> hoursByWindow;
                float hour;
                var hours = roomWindow ? WindowFrostState.s_RoomWindowCleanedHour : WindowFrostState.s_WindowCleanedHour;
                float after = WindowFrostState.WindowFrostReturnHours;
                if (hours.TryGetValue(instanceId, out hoursByWindow) && hoursByWindow.TryGetValue(window, out hour) && after > 0f)
                    frost = Mathf.Clamp01((WindowFrostState.WindowHoursNow() - hour) / after);
                else
                    frost = 0f;
            }

            Dictionary<int, float> from;
            float start;
            var snows = roomWindow ? s_RoomWindowSnowFrom : s_WindowSnowFrom;
            if (snows.TryGetValue(instanceId, out from) && from.TryGetValue(window, out start))
                snow = Mathf.Clamp01((WindowSnowHoursNow() - start) / Mathf.Max(WindowSnowFullHours, 0.01f));
        }

        // The pane of the room the player is in: its window outside when it has one, its own record otherwise.
        public static void GetRoomPaneCover(int openingIndex, out float frost, out float snow)
        {
            int window = openingIndex >= 0 && openingIndex < WindowPortals.s_WindowPortalSpot.Count ? WindowPortals.s_WindowPortalSpot[openingIndex] : -1;
            if (window >= 0) GetWindowCover(WindowPortals.s_WindowPortalInstanceId, window, false, out frost, out snow);
            else GetWindowCover(WindowPortals.s_WindowPortalInstanceId, openingIndex, true, out frost, out snow);
            // The snow fell away with the glass; the frost stays on the shards.
            if (BrokenGlass.IsPaneBroken(openingIndex)) snow = 0f;
        }

        // "name":[window,value,...] for every window with a value.
        internal static string WriteWindowValues(Dictionary<int, float> values)
        {
            if (values == null || values.Count == 0) return "";
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            var keys = new List<int>(values.Keys);
            keys.Sort();
            var parts = new List<string>();
            foreach (int window in keys) { parts.Add(window.ToString(invariant)); parts.Add(values[window].ToString("0.###", invariant)); }
            return string.Join(",", parts);
        }

        internal static void ReadWindowValues(string json, string name, Dictionary<int, float> into)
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
                float value;
                if (!int.TryParse(parts[index].Trim(), out window) || window < 0) continue;
                if (float.TryParse(parts[index + 1].Trim(), System.Globalization.NumberStyles.Float, invariant, out value)) into[window] = value;
            }
        }

        internal static float ReadJsonFloat(string json, string name, float fallback)
        {
            int foundIndex = json.IndexOf(name, System.StringComparison.Ordinal);
            int colon = foundIndex < 0 ? -1 : json.IndexOf(':', foundIndex);
            int end = colon < 0 ? -1 : json.IndexOfAny(new[] { ',', '}' }, colon);
            float value;
            if (end > colon && float.TryParse(json.Substring(colon + 1, end - colon - 1).Trim(), System.Globalization.NumberStyles.Float,
                                              System.Globalization.CultureInfo.InvariantCulture, out value)) return value;
            return fallback;
        }
    }
}
