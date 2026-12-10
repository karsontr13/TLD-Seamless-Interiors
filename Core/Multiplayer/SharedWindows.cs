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
        internal static void ShareWindowChange(string change, string instanceId, int window, bool on, float hoursSinceChange = 0f)
        {
            if (s_ApplyingSharedWindow || !MultiplayerCompat.IsInstalled) return;
            string key = instanceId + SHARED_WINDOW_KEY_SEPARATOR + change + SHARED_WINDOW_KEY_SEPARATOR + window.ToString(CultureInfo.InvariantCulture);
            MultiplayerCompat.SendWindowState(key, on, hoursSinceChange);
        }

        // Sends everything this player's save holds about the windows of the shared region, with each wipe's age.
        internal static void ShareRegionWindowStates()
        {
            foreach (var instance in SeamlessInteriorsMod.ActiveInteriors.Values)
            {
                if (instance == null || instance.Config == null || instance.Config.ExteriorSceneName != SharedWorld.s_SharedRegionName) continue;
                string instanceId = instance.Config.ResolvedInstanceId;
                SeamlessInteriorsMod.EnsureWindowStateLoaded(instanceId);

                ShareCleanedWindows(SHARED_BUILDING_WINDOW_FROST, instanceId, SeamlessInteriorsMod.s_WindowCleaned, SeamlessInteriorsMod.s_WindowCleanedHour);
                ShareCleanedWindows(SHARED_ROOM_WINDOW_FROST, instanceId, SeamlessInteriorsMod.s_RoomWindowCleaned, SeamlessInteriorsMod.s_RoomWindowCleanedHour);
                ShareClearedSnow(SHARED_BUILDING_WINDOW_SNOW, instanceId, SeamlessInteriorsMod.s_WindowSnowFrom);
                ShareClearedSnow(SHARED_ROOM_WINDOW_SNOW, instanceId, SeamlessInteriorsMod.s_RoomWindowSnowFrom);

                HashSet<int> openWindows;
                if (SeamlessInteriorsMod.s_RoomWindowOpen.TryGetValue(instanceId, out openWindows))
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
                ShareWindowChange(change, instanceId, pair.Key, true, Mathf.Max(0f, SeamlessInteriorsMod.WindowHoursNow() - cleanedHour));
            }
        }

        // Snow is counted by the weather each player saw; between players its age is taken as hours of light snow.
        private static void ShareClearedSnow(string change, string instanceId, Dictionary<string, Dictionary<int, float>> clearedAt)
        {
            Dictionary<int, float> windows;
            if (!clearedAt.TryGetValue(instanceId, out windows)) return;
            foreach (var pair in windows)
                ShareWindowChange(change, instanceId, pair.Key, true, Mathf.Max(0f, SeamlessInteriorsMod.WindowSnowHoursNow() - pair.Value) / SeamlessInteriorsMod.WindowSnowLightWeight);
        }

        // A live change has just happened. One read from the shared record is as old as the shared clock says;
        // without that age, only an open sash can be taken from the record.
        internal static void ApplySharedWindowChange(string key, bool on, bool live, float? hoursSinceChange)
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
                if (change == SHARED_BUILDING_WINDOW_FROST) ApplySharedFrost(instanceId, window, false, on, age);
                else if (change == SHARED_ROOM_WINDOW_FROST) ApplySharedFrost(instanceId, window, true, on, age);
                else if (change == SHARED_BUILDING_WINDOW_SNOW) ApplySharedSnow(instanceId, window, false, on, age);
                else if (change == SHARED_ROOM_WINDOW_SNOW) ApplySharedSnow(instanceId, window, true, on, age);
                else if (change == SHARED_ROOM_WINDOW_OPEN) SeamlessInteriorsMod.SetRoomWindowOpen(instanceId, window, on);
                else return;
                SeamlessInteriorsMod.MarkWindowCoverDirty();
            }
            finally { s_ApplyingSharedWindow = false; }

            ModLogger.Info($"[SHARED-WINDOW] {instanceId}: window {window} '{change}' {(on ? "on" : "off")} from the shared world, {age:F1} h old.");
        }

        // The newer of this player's own wipe and the shared one counts, so a fire that held the frost off here still does.
        private static void ApplySharedFrost(string instanceId, int window, bool roomWindow, bool cleaned, float age)
        {
            if (!roomWindow) window = SeamlessInteriorsMod.SharedWindowRecord(instanceId, window);
            SeamlessInteriorsMod.EnsureWindowStateLoaded(instanceId);
            var hours = roomWindow ? SeamlessInteriorsMod.s_RoomWindowCleanedHour : SeamlessInteriorsMod.s_WindowCleanedHour;
            float? ownHour = RecordedWindowValue(hours, instanceId, window);

            if (roomWindow) SeamlessInteriorsMod.SetRoomWindowCleaned(instanceId, window, cleaned);
            else SeamlessInteriorsMod.SetWindowCleaned(instanceId, window, cleaned);

            if (!cleaned) return;
            float sharedHour = SeamlessInteriorsMod.WindowHoursNow() - age;
            hours[instanceId][window] = ownHour.HasValue ? Mathf.Max(ownHour.Value, sharedHour) : sharedHour;
        }

        private static void ApplySharedSnow(string instanceId, int window, bool roomWindow, bool cleared, float age)
        {
            if (!roomWindow) window = SeamlessInteriorsMod.SharedWindowRecord(instanceId, window);
            SeamlessInteriorsMod.EnsureWindowStateLoaded(instanceId);
            var clearedAt = roomWindow ? SeamlessInteriorsMod.s_RoomWindowSnowFrom : SeamlessInteriorsMod.s_WindowSnowFrom;
            float? ownStart = RecordedWindowValue(clearedAt, instanceId, window);

            SeamlessInteriorsMod.SetWindowSnowCleared(instanceId, window, roomWindow, cleared);

            if (!cleared) return;
            float sharedStart = SeamlessInteriorsMod.WindowSnowHoursNow() - age * SeamlessInteriorsMod.WindowSnowLightWeight;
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
