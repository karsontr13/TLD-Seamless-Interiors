namespace SeamlessInteriors
{
    // A copy of one of the game's snow objects set over another window in that window's own frame; made once per scene and left on the building like the original.
    internal sealed class CopiedShellDrift
    {
        public string SourceObject;     // the game's snow object on the shell, by name ("TRN_SnowA_Prefab")
        public int FromWindow;          // the window it stands over; the nearest such object to that window's top is copied
        public int ToWindow;
        public float AcrossCentimeters, UpCentimeters, OutCentimeters;  // where it goes, from ToWindow's measured center along its right, up and outward
    }
}
