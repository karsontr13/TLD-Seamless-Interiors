#if SI_MULTIPLAYER
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SeamlessInteriors
{
    internal static class SharedWindows
    {
        // Frost, snow and open sashes are SI's own state, so a co-op mod only shares them if SI hands them over.

        internal const string SHARED_BUILDING_WINDOW_FROST = "frost";
        internal const string SHARED_ROOM_WINDOW_FROST = "roomFrost";
        internal const string SHARED_BUILDING_WINDOW_SNOW = "snow";
        internal const string SHARED_ROOM_WINDOW_SNOW = "roomSnow";
        internal const string SHARED_ROOM_WINDOW_OPEN = "open";
        private const char SHARED_WINDOW_KEY_SEPARATOR = '|';
        private const int SHARED_WINDOW_KEY_PARTS = 3;

        // Set while another player's change is applied, so it is not sent back.
        private static bool s_ApplyingSharedWindow;

        // "on" means cleaned, cleared or open, by the kind of change.
        internal static void ShareWindowChange(string change, string instanceId, int window, bool isOn, float hoursSinceChange = 0f)
        {
            if (s_ApplyingSharedWindow || !MultiplayerCompat.IsInstalled) return;
            string key = instanceId + SHARED_WINDOW_KEY_SEPARATOR + change + SHARED_WINDOW_KEY_SEPARATOR + window.ToString(CultureInfo.InvariantCulture);
            MultiplayerCompat.SendWindowState(key, isOn, hoursSinceChange);
        }

        // Sends everything this player's save holds about the windows of the shared region, with each wipe's age.
        internal static void ShareRegionWindowStates()
        {
            foreach (var instance in ModServices.InteriorRegistry.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.Config.ExteriorSceneName != SharedWorld.s_SharedRegionName) continue;
                string instanceId = instance.Config.ResolvedInstanceId;
                WindowFrostState.EnsureWindowStateLoaded(instanceId);

                ShareCleanedWindows(SHARED_BUILDING_WINDOW_FROST, instanceId, WindowFrostState.s_WindowCleaned, WindowFrostState.s_WindowCleanedHour);
                ShareCleanedWindows(SHARED_ROOM_WINDOW_FROST, instanceId, WindowFrostState.s_RoomWindowCleaned, WindowFrostState.s_RoomWindowCleanedHour);
                ShareClearedSnow(SHARED_BUILDING_WINDOW_SNOW, instanceId, WindowCover.s_WindowSnowFrom);
                ShareClearedSnow(SHARED_ROOM_WINDOW_SNOW, instanceId, WindowCover.s_RoomWindowSnowFrom);

                HashSet<int> openWindows;
                if (WindowSashes.s_RoomWindowOpen.TryGetValue(instanceId, out openWindows))
                    foreach (int window in openWindows) ShareWindowChange(SHARED_ROOM_WINDOW_OPEN, instanceId, window, true);
            }
        }

        private static void ShareCleanedWindows(string change, string instanceId, Dictionary<string, Dictionary<int, bool>> states,
            Dictionary<string, Dictionary<int, float>> cleanedHours)
        {
            Dictionary<int, bool> windows;
            if (!states.TryGetValue(instanceId, out windows)) return;
            Dictionary<int, float> hours;
            cleanedHours.TryGetValue(instanceId, out hours);
            foreach (var pair in windows)
            {
                float cleanedHour;
                if (!pair.Value || hours == null || !hours.TryGetValue(pair.Key, out cleanedHour)) continue;
                ShareWindowChange(change, instanceId, pair.Key, true, Mathf.Max(0f, WindowFrostState.WindowHoursNow() - cleanedHour));
            }
        }

        // Snow is counted by the weather each player saw; between players its age is taken as hours of light snow.
        private static void ShareClearedSnow(string change, string instanceId, Dictionary<string, Dictionary<int, float>> clearedAt)
        {
            Dictionary<int, float> windows;
            if (!clearedAt.TryGetValue(instanceId, out windows)) return;
            foreach (var pair in windows)
                ShareWindowChange(change, instanceId, pair.Key, true, Mathf.Max(0f, WindowCover.WindowSnowHoursNow() - pair.Value) / WindowCover.WindowSnowLightWeight);
        }

        // A live change has just happened. One read from the shared record is as old as the shared clock says;
        // without that age, only an open sash can be taken from the record.
        internal static void ApplySharedWindowChange(string key, bool isOn, bool live, float? hoursSinceChange)
        {
            string[] parts = key.Split(SHARED_WINDOW_KEY_SEPARATOR);
            int window;
            if (parts.Length != SHARED_WINDOW_KEY_PARTS || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out window)) return;

            string instanceId = parts[0];
            string change = parts[1];
            if (!live && !hoursSinceChange.HasValue && change != SHARED_ROOM_WINDOW_OPEN) return;
            float age = live ? 0f : hoursSinceChange ?? 0f;

            s_ApplyingSharedWindow = true;
            try
            {
                if (change == SHARED_BUILDING_WINDOW_FROST) ApplySharedFrost(instanceId, window, false, isOn, age);
                else if (change == SHARED_ROOM_WINDOW_FROST) ApplySharedFrost(instanceId, window, true, isOn, age);
                else if (change == SHARED_BUILDING_WINDOW_SNOW) ApplySharedSnow(instanceId, window, false, isOn, age);
                else if (change == SHARED_ROOM_WINDOW_SNOW) ApplySharedSnow(instanceId, window, true, isOn, age);
                else if (change == SHARED_ROOM_WINDOW_OPEN) WindowSashes.SetRoomWindowOpen(instanceId, window, isOn);
                else return;
                CoverLayers.MarkWindowCoverDirty();
            }
            finally { s_ApplyingSharedWindow = false; }

            ModLogger.Info($"[SHARED-WINDOW] {instanceId}: window {window} '{change}' {(isOn ? "on" : "off")} from the shared world, {age:F1} h old.");
        }

        // The newer of this player's own wipe and the shared one counts, so a fire that held the frost off here still does.
        private static void ApplySharedFrost(string instanceId, int window, bool roomWindow, bool cleaned, float age)
        {
            if (!roomWindow) window = WindowFrostState.SharedWindowRecord(instanceId, window);
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            var hours = roomWindow ? WindowFrostState.s_RoomWindowCleanedHour : WindowFrostState.s_WindowCleanedHour;
            float? ownHour = RecordedWindowValue(hours, instanceId, window);

            if (roomWindow) WindowFrostState.SetRoomWindowCleaned(instanceId, window, cleaned);
            else WindowFrostState.SetWindowCleaned(instanceId, window, cleaned);

            if (!cleaned) return;
            float sharedHour = WindowFrostState.WindowHoursNow() - age;
            hours[instanceId][window] = ownHour.HasValue ? Mathf.Max(ownHour.Value, sharedHour) : sharedHour;
        }

        private static void ApplySharedSnow(string instanceId, int window, bool roomWindow, bool cleared, float age)
        {
            if (!roomWindow) window = WindowFrostState.SharedWindowRecord(instanceId, window);
            WindowFrostState.EnsureWindowStateLoaded(instanceId);
            var clearedAt = roomWindow ? WindowCover.s_RoomWindowSnowFrom : WindowCover.s_WindowSnowFrom;
            float? ownStart = RecordedWindowValue(clearedAt, instanceId, window);

            WindowCover.SetWindowSnowCleared(instanceId, window, roomWindow, cleared);

            if (!cleared) return;
            float sharedStart = WindowCover.WindowSnowHoursNow() - age * WindowCover.WindowSnowLightWeight;
            clearedAt[instanceId][window] = ownStart.HasValue ? Mathf.Max(ownStart.Value, sharedStart) : sharedStart;
        }

        private static float? RecordedWindowValue(Dictionary<string, Dictionary<int, float>> values, string instanceId, int window)
        {
            Dictionary<int, float> windows;
            float value;
            if (values.TryGetValue(instanceId, out windows) && windows.TryGetValue(window, out value)) return value;
            return null;
        }
    }
}
#endif
