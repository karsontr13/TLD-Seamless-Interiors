namespace SeamlessInteriors
{
    // One room window's view out moved from the agreed spot: right as seen from inside looking out,
    // up, and out through the glass, in centimeters. By the room's window numbers (the cyan tags).
    internal sealed class RoomWindowViewOut
    {
        public int RoomWindow;
        public float RightCentimeters, UpCentimeters, OutCentimeters;
    }
}
