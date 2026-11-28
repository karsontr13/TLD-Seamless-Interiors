using System.Globalization;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Frost, snow and open sashes are SI's own state, so a co-op mod only shares them if SI hands them over.

        private const string SHARED_BUILDING_WINDOW_FROST = "frost";
        private const string SHARED_ROOM_WINDOW_FROST = "roomFrost";
        private const string SHARED_BUILDING_WINDOW_SNOW = "snow";
        private const string SHARED_ROOM_WINDOW_SNOW = "roomSnow";
        private const string SHARED_ROOM_WINDOW_OPEN = "open";
        private const char SHARED_WINDOW_KEY_SEPARATOR = '|';
        private const int SHARED_WINDOW_KEY_PARTS = 3;

        // Set while another player's change is applied, so it is not sent back.
        private static bool s_ApplyingSharedWindow;

        // "on" means cleaned, cleared or open, by the kind of change.
        private static void ShareWindowChange(string change, string instanceId, int window, bool on)
        {
            if (s_ApplyingSharedWindow || !MultiplayerCompat.IsInstalled) return;
            string key = instanceId + SHARED_WINDOW_KEY_SEPARATOR + change + SHARED_WINDOW_KEY_SEPARATOR + window.ToString(CultureInfo.InvariantCulture);
            MultiplayerCompat.SendWindowState(key, on);
        }

        // Players' game hours differ, so a wipe replayed from the record would never frost over again: only live ones count.
        // A sash stays as it was left, so it is also taken from the record.
        internal static void ApplySharedWindowChange(string key, bool on, bool live)
        {
            string[] parts = key.Split(SHARED_WINDOW_KEY_SEPARATOR);
            int window;
            if (parts.Length != SHARED_WINDOW_KEY_PARTS || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out window)) return;

            string instanceId = parts[0];
            string change = parts[1];
            if (!live && change != SHARED_ROOM_WINDOW_OPEN) return;

            s_ApplyingSharedWindow = true;
            try
            {
                if (change == SHARED_BUILDING_WINDOW_FROST) SetWindowCleaned(instanceId, window, on);
                else if (change == SHARED_ROOM_WINDOW_FROST) SetRoomWindowCleaned(instanceId, window, on);
                else if (change == SHARED_BUILDING_WINDOW_SNOW) SetWindowSnowCleared(instanceId, window, false, on);
                else if (change == SHARED_ROOM_WINDOW_SNOW) SetWindowSnowCleared(instanceId, window, true, on);
                else if (change == SHARED_ROOM_WINDOW_OPEN) SetRoomWindowOpen(instanceId, window, on);
                else return;
                MarkWindowCoverDirty();
            }
            finally { s_ApplyingSharedWindow = false; }

            ModLogger.Info($"[SHARED-WINDOW] {instanceId}: window {window} '{change}' {(on ? "on" : "off")} from another player.");
        }
    }
}
