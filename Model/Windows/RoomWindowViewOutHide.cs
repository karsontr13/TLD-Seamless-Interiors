namespace SeamlessInteriors
{
    // World objects one or more room windows' views out leave undrawn, by name prefix, near the glass.
    internal sealed class RoomWindowViewOutHide
    {
        public int[] RoomWindows;
        public string[] NamePrefixes;
        public float WithinMeters = 8f;
    }
}
