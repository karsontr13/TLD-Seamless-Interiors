using UnityEngine;

namespace SeamlessInteriors
{
    internal static class WindowFitReader
    {
        // Windows set by hand: the rows live in s_BuildingWindowOverrides (BuildingWindowOverrides.cs); this reads them, and a window left alone is not given a dark sheet.
        internal static bool IsLeftAloneAt(string shellName, int window)
        {
            if (HasNoView(shellName, window)) return true;
            return window >= 0 && window < OutsideInPortals.s_OutsideInApertures.Count && !OutsideInPortals.s_OutsideInApertures[window].Paired && ShellWindows.IsShellWindowNotRectangular(shellName, window);
        }

        internal static bool HasNoView(string shellName, int window)
        {
            BuildingWindowOverride row;
            if (string.IsNullOrEmpty(shellName) || !BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row) || row.WindowsLeftAlone == null) return false;
            int[] rows = row.WindowsLeftAlone;
            for (int index = 0; index < rows.Length; index++) if (rows[index] == window) return true;
            return false;
        }

        internal static bool TryGetWindowFit(string shellName, int window, out WindowFit fit)
        {
            fit = default(WindowFit);
            BuildingWindowOverride row;
            if (string.IsNullOrEmpty(shellName) || !BuildingWindowOverrides.TryGetBuildingWindowOverride(shellName, out row) || row.Fits == null) return false;
            WindowFit[] rows = row.Fits;
            for (int index = 0; index < rows.Length; index++)
                if (rows[index].Window == window) { fit = rows[index]; return true; }
            return false;
        }

        // The picture of the room, slid and sized; Delta is left as measured, so sliding the picture slides the window along the wall.
        internal static void ApplyWindowFitsToApertures(string shellName)
        {
            for (int apertureIndex = 0; apertureIndex < OutsideInPortals.s_OutsideInApertures.Count; apertureIndex++)
            {
                var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
                pane.Center = pane.BaseCenter; pane.Width = pane.BaseWidth; pane.Height = pane.BaseHeight;
                pane.Toward = OutsideInViewFitting.PicturePlaneFor(shellName, apertureIndex);

                WindowFit fit;
                if (TryGetWindowFit(shellName, apertureIndex, out fit))
                {
                    pane.Center = pane.BaseCenter + pane.Right * (fit.PortalRight * 0.01f) + pane.Up * (fit.PortalUp * 0.01f);
                    if (fit.PortalWidth > 0f) pane.Width = fit.PortalWidth * 0.01f;
                    if (fit.PortalHeight > 0f) pane.Height = fit.PortalHeight * 0.01f;
                }

                // The view start is taken again here every time the windows are fitted, so values set afterwards take effect.
                if (pane.Paired && !pane.Pretend && apertureIndex < OutsideInPortals.s_OutsideInApertureOpenings.Count && OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex].PaneRoot != null)
                    pane.Delta = OutsideInViewFitting.RoomPointBehindPane(OutsideInPortals.s_OutsideInApertureOpenings[apertureIndex], shellName, apertureIndex) - pane.BaseCenter;
                OutsideInPortals.s_OutsideInApertures[apertureIndex] = pane;
            }
        }

        // The frost laid over a hand-given rectangle: the layout's outline is carried onto it, returning the rectangle in meters (x, y = left, right; z, w = bottom, top).
        internal static Vector4 FitOutsideInFrostLayout(string shellName, int apertureIndex, Vector3[] layout)
        {
            var pane = OutsideInPortals.s_OutsideInApertures[apertureIndex];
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
