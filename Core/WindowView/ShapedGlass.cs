using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // The outline and frost mask of a pane that is not a rectangle.
    internal static class ShapedGlass
    {
        // The window's glass as triangles (across, up from its centre) when it is not a rectangle: less than this
        // share of its bounding box. Null for an ordinary pane.
        private const float SHAPED_GLASS_SHARE = 0.92f;

        internal static List<Vector2> ShapedGlassOutline(InteriorWindowOpening opening)
        {
            var meshFilter = opening.PaneRoot != null ? opening.PaneRoot.GetComponent<MeshFilter>() : null;
            if (meshFilter == null || meshFilter.sharedMesh == null || !meshFilter.sharedMesh.isReadable || opening.GlassWidth < 0.05f || opening.GlassHeight < 0.05f) return null;
            var world = WindowSashes.WorldVerts(meshFilter);
            int[] triangles = meshFilter.sharedMesh.triangles;
            Vector3 glassCenter = opening.GlassCenter, rightDirection = opening.Right, upDirection = opening.Up, outwardDirection = opening.Outward;
            float halfWidth = opening.GlassWidth * 0.5f + 0.02f, halfHeight = opening.GlassHeight * 0.5f + 0.02f;
            var points = new List<Vector2>();
            for (int triangleStart = 0; triangleStart + 2 < triangles.Length; triangleStart += 3)
            {
                var trianglePoints = new Vector2[3];
                bool own = true;
                for (int deepIndex = 0; deepIndex < 3 && own; deepIndex++)
                {
                    Vector3 cornerOffset = world[triangles[triangleStart + deepIndex]] - glassCenter;
                    trianglePoints[deepIndex] = new Vector2(Vector3.Dot(cornerOffset, rightDirection), Vector3.Dot(cornerOffset, upDirection));
                    own = Mathf.Abs(Vector3.Dot(cornerOffset, outwardDirection)) < 0.03f && Mathf.Abs(trianglePoints[deepIndex].x) < halfWidth && Mathf.Abs(trianglePoints[deepIndex].y) < halfHeight;
                }
                if (own) points.AddRange(trianglePoints);
            }
            if (points.Count == 0) return null;
            // Judged by the glass's outline, so panes split by bars still count as one rectangle.
            float minimumX = float.MaxValue, maximumX = float.MinValue, minimumY = float.MaxValue, maximumY = float.MinValue;
            foreach (var point in points) { minimumX = Mathf.Min(minimumX, point.x); maximumX = Mathf.Max(maximumX, point.x); minimumY = Mathf.Min(minimumY, point.y); maximumY = Mathf.Max(maximumY, point.y); }
            float box = (maximumX - minimumX) * (maximumY - minimumY);
            if (box <= 0f) return null;
            return HullArea(points) / box < SHAPED_GLASS_SHARE ? points : null;
        }

        // The convex outline's area (monotone chain).
        private static float HullArea(List<Vector2> points)
        {
            var sorted = new List<Vector2>(points);
            sorted.Sort((first, second) => first.x != second.x ? first.x.CompareTo(second.x) : first.y.CompareTo(second.y));
            var hull = new List<Vector2>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int innerIndex = 0; innerIndex < sorted.Count; innerIndex++)
                {
                    var point = sorted[pass == 0 ? innerIndex : sorted.Count - 1 - innerIndex];
                    while (hull.Count >= start + 2)
                    {
                        Vector2 hullPrevious = hull[hull.Count - 2], hullLast = hull[hull.Count - 1];
                        if ((hullLast.x - hullPrevious.x) * (point.y - hullPrevious.y) - (hullLast.y - hullPrevious.y) * (point.x - hullPrevious.x) > 0f) break;
                        hull.RemoveAt(hull.Count - 1);
                    }
                    hull.Add(point);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            float area = 0f;
            for (int index = 0; index < hull.Count; index++)
            {
                Vector2 currentPoint = hull[index], nextPoint = hull[(index + 1) % hull.Count];
                area += currentPoint.x * nextPoint.y - nextPoint.x * currentPoint.y;
            }
            return Mathf.Abs(area) * 0.5f;
        }

        // Frost mask for a shaped pane (null for an ordinary one): (x, y) over the cover, centred on `centre` from the glass centre.
        // Plain floats, each triangle trying only the pixels in its own box, because this runs while a window is built.
        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]
        internal static float[] ShapedGlassFrostMask(InteriorWindowOpening opening, int size, float centreAcross, float centreUp, float width, float height, bool mirrored)
        {
            var outline = ShapedGlassOutline(opening);
            if (outline == null) return null;
            var mask = new float[size * size];
            // A mirrored mask's columns run the other way across.
            float acrossStep = mirrored ? -width : width;
            for (int cornerIndex = 0; cornerIndex + 2 < outline.Count; cornerIndex += 3)
            {
                Vector2 firstCorner = outline[cornerIndex], secondCorner = outline[cornerIndex + 1], thirdCorner = outline[cornerIndex + 2];
                int firstColumn, lastColumn, firstRow, lastRow;
                MaskPixelRange(System.Math.Min(firstCorner.x, System.Math.Min(secondCorner.x, thirdCorner.x)), System.Math.Max(firstCorner.x, System.Math.Max(secondCorner.x, thirdCorner.x)),
                               centreAcross, acrossStep, size, out firstColumn, out lastColumn);
                MaskPixelRange(System.Math.Min(firstCorner.y, System.Math.Min(secondCorner.y, thirdCorner.y)), System.Math.Max(firstCorner.y, System.Math.Max(secondCorner.y, thirdCorner.y)),
                               centreUp, height, size, out firstRow, out lastRow);
                for (int rowIndex = firstRow; rowIndex <= lastRow; rowIndex++)
                {
                    float upCoordinate = centreUp + ((rowIndex + 0.5f) / size - 0.5f) * height;
                    for (int columnIndex = firstColumn; columnIndex <= lastColumn; columnIndex++)
                    {
                        float acrossCoordinate = centreAcross + ((columnIndex + 0.5f) / size - 0.5f) * acrossStep;
                        int pixel = rowIndex * size + columnIndex;
                        if (mask[pixel] == 0f && InTriangle(acrossCoordinate, upCoordinate, firstCorner, secondCorner, thirdCorner)) mask[pixel] = 1f;
                    }
                }
            }
            return mask;
        }

        // The pixels whose centres can lie between two coordinates, with one spare on each side against rounding.
        private static void MaskPixelRange(float lowest, float highest, float centre, float step, int size, out int firstPixel, out int lastPixel)
        {
            double atLowest = ((lowest - centre) / (double)step + 0.5) * size - 0.5;
            double atHighest = ((highest - centre) / (double)step + 0.5) * size - 0.5;
            firstPixel = (int)System.Math.Max(0.0, System.Math.Floor(System.Math.Min(atLowest, atHighest)) - 1.0);
            lastPixel = (int)System.Math.Min(size - 1.0, System.Math.Ceiling(System.Math.Max(atLowest, atHighest)) + 1.0);
        }

        // The outline's top at this across, or `none` where it does not reach.
        internal static float OutlineTop(List<Vector2> outline, float acrossCoordinate, float none)
        {
            float top = float.MinValue;
            for (int deepIndex = 0; deepIndex + 2 < outline.Count; deepIndex += 3)
                for (int edgeIndex = 0; edgeIndex < 3; edgeIndex++)
                {
                    Vector2 edgeStart = outline[deepIndex + edgeIndex], edgeEnd = outline[deepIndex + (edgeIndex + 1) % 3];
                    if ((acrossCoordinate < edgeStart.x && acrossCoordinate < edgeEnd.x) || (acrossCoordinate > edgeStart.x && acrossCoordinate > edgeEnd.x)) continue;
                    float edgeTop = Mathf.Abs(edgeEnd.x - edgeStart.x) < 1e-5f ? Mathf.Max(edgeStart.y, edgeEnd.y) : Mathf.Lerp(edgeStart.y, edgeEnd.y, (acrossCoordinate - edgeStart.x) / (edgeEnd.x - edgeStart.x));
                    top = Mathf.Max(top, edgeTop);
                }
            return top == float.MinValue ? none : top;
        }

        [System.Runtime.CompilerServices.MethodImpl(CoverLayers.CoverOptimised)]
        private static bool InTriangle(float pointAcross, float pointUp, Vector2 firstCorner, Vector2 secondCorner, Vector2 thirdCorner)
        {
            float firstSide = (pointAcross - secondCorner.x) * (firstCorner.y - secondCorner.y) - (firstCorner.x - secondCorner.x) * (pointUp - secondCorner.y);
            float secondSide = (pointAcross - thirdCorner.x) * (secondCorner.y - thirdCorner.y) - (secondCorner.x - thirdCorner.x) * (pointUp - thirdCorner.y);
            float thirdSide = (pointAcross - firstCorner.x) * (thirdCorner.y - firstCorner.y) - (thirdCorner.x - firstCorner.x) * (pointUp - firstCorner.y);
            bool negative = firstSide < 0f || secondSide < 0f || thirdSide < 0f, positive = firstSide > 0f || secondSide > 0f || thirdSide > 0f;
            return !(negative && positive);
        }
    }
}
