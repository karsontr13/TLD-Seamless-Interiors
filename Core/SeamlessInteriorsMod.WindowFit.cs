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

    public partial class SeamlessInteriorsMod
    {
        // Windows set by hand: the rows live in s_BuildingWindowOverrides (BuildingWindowOverrides.cs); this reads them, and a window left alone is not given a dark sheet.
        internal static bool IsLeftAloneAt(string shellName, int window)
        {
            if (HasNoView(shellName, window)) return true;
            return window >= 0 && window < s_OutsideInApertures.Count && !s_OutsideInApertures[window].Paired && IsShellWindowNotRectangular(shellName, window);
        }

        internal static bool HasNoView(string shellName, int window)
        {
            BuildingWindowOverride row;
            if (string.IsNullOrEmpty(shellName) || !TryGetBuildingWindowOverride(shellName, out row) || row.WindowsLeftAlone == null) return false;
            int[] rows = row.WindowsLeftAlone;
            for (int index = 0; index < rows.Length; index++) if (rows[index] == window) return true;
            return false;
        }

        internal static bool TryGetWindowFit(string shellName, int window, out WindowFit fit)
        {
            fit = default(WindowFit);
            BuildingWindowOverride row;
            if (string.IsNullOrEmpty(shellName) || !TryGetBuildingWindowOverride(shellName, out row) || row.Fits == null) return false;
            WindowFit[] rows = row.Fits;
            for (int index = 0; index < rows.Length; index++)
                if (rows[index].Window == window) { fit = rows[index]; return true; }
            return false;
        }

        // The picture of the room, slid and sized; Delta is left as measured, so sliding the picture slides the window along the wall.
        private static void ApplyWindowFitsToApertures(string shellName)
        {
            for (int apertureIndex = 0; apertureIndex < s_OutsideInApertures.Count; apertureIndex++)
            {
                var pane = s_OutsideInApertures[apertureIndex];
                pane.Center = pane.BaseCenter; pane.Width = pane.BaseWidth; pane.Height = pane.BaseHeight;
                pane.Toward = PicturePlaneFor(shellName, apertureIndex);

                WindowFit fit;
                if (TryGetWindowFit(shellName, apertureIndex, out fit))
                {
                    pane.Center = pane.BaseCenter + pane.Right * (fit.PortalRight * 0.01f) + pane.Up * (fit.PortalUp * 0.01f);
                    if (fit.PortalWidth > 0f) pane.Width = fit.PortalWidth * 0.01f;
                    if (fit.PortalHeight > 0f) pane.Height = fit.PortalHeight * 0.01f;
                }

                // The view start is taken again here every time the windows are fitted, so values set afterwards take effect.
                if (pane.Paired && !pane.Pretend && apertureIndex < s_OutsideInApertureOpenings.Count && s_OutsideInApertureOpenings[apertureIndex].PaneRoot != null)
                    pane.Delta = RoomPointBehindPane(s_OutsideInApertureOpenings[apertureIndex], shellName, apertureIndex) - pane.BaseCenter;
                s_OutsideInApertures[apertureIndex] = pane;
            }
        }

        // The frost laid over a hand-given rectangle: the layout's outline is carried onto it, returning the rectangle in meters (x, y = left, right; z, w = bottom, top).
        private static Vector4 FitOutsideInFrostLayout(string shellName, int apertureIndex, Vector3[] layout)
        {
            var pane = s_OutsideInApertures[apertureIndex];
            float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
            for (int index = 0; index < layout.Length; index++)
            {
                Vector3 fromCenter = layout[index] - pane.BaseCenter;
                float across = Vector3.Dot(fromCenter, pane.Right), upward = Vector3.Dot(fromCenter, pane.Up);
                left = Mathf.Min(left, across); right = Mathf.Max(right, across);
                bottom = Mathf.Min(bottom, upward); top = Mathf.Max(top, upward);
            }
            var built = new Vector4(left, right, bottom, top);

            if (right - left < 0.01f || top - bottom < 0.01f) return built;

            // The rectangle wanted: the window's own hand-set one where it has one, otherwise as built.
            var wanted = built;
            WindowFit fit;
            if (TryGetWindowFit(shellName, apertureIndex, out fit) && fit.FrostWidth > 0f && fit.FrostHeight > 0f)
                wanted = new Vector4((fit.FrostRight - fit.FrostWidth * 0.5f) * 0.01f, (fit.FrostRight + fit.FrostWidth * 0.5f) * 0.01f,
                                     (fit.FrostUp - fit.FrostHeight * 0.5f) * 0.01f, (fit.FrostUp + fit.FrostHeight * 0.5f) * 0.01f);
            if (wanted.y - wanted.x < 0.01f || wanted.w - wanted.z < 0.01f) return built;
            if (wanted == built) return built;

            for (int index = 0; index < layout.Length; index++)
            {
                Vector3 fromCenter = layout[index] - pane.BaseCenter;
                float across = (Vector3.Dot(fromCenter, pane.Right) - left) / (right - left);
                float upward = (Vector3.Dot(fromCenter, pane.Up) - bottom) / (top - bottom);
                layout[index] = pane.BaseCenter + pane.Right * Mathf.Lerp(wanted.x, wanted.y, across) + pane.Up * Mathf.Lerp(wanted.z, wanted.w, upward);
            }
            return wanted;
        }
    }
}
