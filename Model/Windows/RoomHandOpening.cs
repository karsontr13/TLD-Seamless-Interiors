namespace SeamlessInteriors
{
    // A hole in the room's wall with no glass (boards only), on LikeRoomWindow's wall, width and facing;
    // its bottom and top in cm from that window's glass middle. Numbered after every found window.
    internal sealed class RoomHandOpening
    {
        public int LikeRoomWindow;
        public float BottomCentimeters, TopCentimeters;
        // Its middle slid along the wall (+ = the room window's Right), and its width; NaN = as LikeRoomWindow's.
        public float AcrossCentimeters, WidthCentimeters = float.NaN;
        // The picture's plane, cm out from the glass plane (past boards nailed outside it); NaN = as LikeRoomWindow's.
        public float PictureOutCentimeters = float.NaN;
    }
}
