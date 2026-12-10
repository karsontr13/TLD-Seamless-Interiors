using UnityEngine;

namespace SeamlessInteriors
{
    // One window's hand-set fit, in centimetres, with right and up as seen from outside facing the window.
    public struct WindowFit
    {
        public int Window;                                  // the mod's own window index for the shell
        public float PortalRight, PortalUp;                 // how far the picture of the room is slid
        public float PortalWidth, PortalHeight;             // its size; 0 = as measured
        public float FrostRight, FrostUp;                   // where the frost's middle stands
        public float FrostWidth, FrostHeight;               // its size; 0 = as built from the glass
        public int FrostSource;                             // window whose frost layout this one wears; -1 = the mod decides, -2 = always its own
        // Where this window's view from outside starts, from the room's own glass: + toward outdoors, - into the room.
        public float ViewStartCentimeters;
        public bool HasViewStart;
        // The same point slid sideways and up IN THE ROOM: where the camera stands indoors, not where
        // the picture hangs on the building (PortalRight and PortalUp are that). 0 = as measured.
        public float RoomRightCentimeters, RoomUpCentimeters;
        // The room seen through the hole made taller or wider, in percent, without resizing the hole; 0 means as computed.
        public float RoomTallerPercent, RoomWiderPercent;

        public WindowFit(int window, float portalRight, float portalUp, float portalWidth, float portalHeight,
                         float frostRight, float frostUp, float frostWidth, float frostHeight, int frostSource,
                         float viewStartCentimeters = float.NaN, float roomRightCentimeters = 0f, float roomUpCentimeters = 0f,
                         float roomTallerPercent = 0f, float roomWiderPercent = 0f)
        {
            RoomRightCentimeters = roomRightCentimeters; RoomUpCentimeters = roomUpCentimeters;
            RoomTallerPercent = roomTallerPercent; RoomWiderPercent = roomWiderPercent;
            HasViewStart = !float.IsNaN(viewStartCentimeters);
            ViewStartCentimeters = HasViewStart ? viewStartCentimeters : 0f;
            Window = window;
            PortalRight = portalRight; PortalUp = portalUp; PortalWidth = portalWidth; PortalHeight = portalHeight;
            FrostRight = frostRight; FrostUp = frostUp; FrostWidth = frostWidth; FrostHeight = frostHeight;
            FrostSource = frostSource;
        }
    }
}
