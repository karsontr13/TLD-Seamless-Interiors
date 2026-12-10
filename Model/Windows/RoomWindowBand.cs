namespace SeamlessInteriors
{
    // One room object that glazes a whole wall, read as several equal windows: its box is cut into Windows strips of WindowWidthCentimeters.
    internal sealed class RoomWindowBand
    {
        public string Object;           // the window root's name in the room starts with this
        public int Windows;
        public float WindowWidthCentimeters;
    }
}
