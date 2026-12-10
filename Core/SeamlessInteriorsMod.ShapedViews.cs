using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // Views cut to the glass's own outline: the camera and its rectangle stay as they are, only the surface changes to the outline clipped to the on-screen rectangle; a rectangle gets four corners.
        private static readonly HashSet<int> s_ShapedViewSurfaces = new HashSet<int>();
        private static readonly List<Vector2> s_ShapedPoly = new List<Vector2>();
        private static readonly List<Vector2> s_ShapedPolyB = new List<Vector2>();

        internal static void WriteViewSurface(Mesh mesh, Vector3 firstPoint, Vector3 right, Vector3 up,
                                             float minimumRight, float maximumRight, float minimumUp, float maximumUp, Vector3[] outline)
        {
            Vector3 otherFirstPoint = firstPoint + right * minimumRight + up * minimumUp, secondPoint = firstPoint + right * maximumRight + up * minimumUp;
            Vector3 thirdPoint = firstPoint + right * minimumRight + up * maximumUp, fourthPoint = firstPoint + right * maximumRight + up * maximumUp;
            int id = mesh.GetInstanceID();

            if (outline == null || outline.Length < 3)
            {
                if (s_ShapedViewSurfaces.Remove(id))
                {
                    mesh.Clear();
                    mesh.vertices = new Vector3[] { otherFirstPoint, thirdPoint, fourthPoint, secondPoint };
                    mesh.uv = new Vector2[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
                    mesh.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
                }
                else mesh.vertices = new Vector3[] { otherFirstPoint, thirdPoint, fourthPoint, secondPoint };
                mesh.RecalculateBounds();
                return;
            }

            // The outline in the window's plane, across and up from the rectangle's corner, clipped to
            // the part on screen.
            s_ShapedPoly.Clear();
            for (int index = 0; index < outline.Length; index++)
            {
                Vector3 offset = outline[index] - firstPoint;
                s_ShapedPoly.Add(new Vector2(Vector3.Dot(offset, right), Vector3.Dot(offset, up)));
            }
            ClipShaped(0, minimumRight, true); ClipShaped(0, maximumRight, false); ClipShaped(1, minimumUp, true); ClipShaped(1, maximumUp, false);

            s_ShapedViewSurfaces.Add(id);
            mesh.Clear();
            int pointCount = s_ShapedPoly.Count;
            if (pointCount < 3 || maximumRight - minimumRight < 1e-5f || maximumUp - minimumUp < 1e-5f) { mesh.RecalculateBounds(); return; }

            // Winds clockwise across and up as the four-cornered surface does, with the order read from the shape itself.
            float signedArea = 0f;
            for (int index = 0; index < pointCount; index++) { Vector2 currentPoint = s_ShapedPoly[index], nextPoint = s_ShapedPoly[(index + 1) % pointCount]; signedArea += currentPoint.x * nextPoint.y - nextPoint.x * currentPoint.y; }
            bool reverse = signedArea > 0f;      // counter-clockwise
            var vertices = new Vector3[pointCount];
            var uvs = new Vector2[pointCount];
            for (int index = 0; index < pointCount; index++)
            {
                Vector2 point = s_ShapedPoly[reverse ? pointCount - 1 - index : index];
                vertices[index] = firstPoint + right * point.x + up * point.y;
                uvs[index] = new Vector2((point.x - minimumRight) / (maximumRight - minimumRight), (point.y - minimumUp) / (maximumUp - minimumUp));
            }
            var triangles = new int[(pointCount - 2) * 3];
            for (int index = 0; index < pointCount - 2; index++) { triangles[index * 3] = 0; triangles[index * 3 + 1] = index + 1; triangles[index * 3 + 2] = index + 2; }
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
        }

        // One side of the rectangle: keep the part of s_ShapedPoly with coordinate axis at least (keepAbove)
        // or at most (!keepAbove) the given value.
        private static void ClipShaped(int axis, float value, bool keepAbove)
        {
            s_ShapedPolyB.Clear();
            int pointCount = s_ShapedPoly.Count;
            for (int index = 0; index < pointCount; index++)
            {
                Vector2 currentPoint = s_ShapedPoly[index], nextPoint = s_ShapedPoly[(index + 1) % pointCount];
                float currentSide = (keepAbove ? 1f : -1f) * ((axis == 0 ? currentPoint.x : currentPoint.y) - value);
                float nextSide = (keepAbove ? 1f : -1f) * ((axis == 0 ? nextPoint.x : nextPoint.y) - value);
                if (currentSide >= 0f) s_ShapedPolyB.Add(currentPoint);
                if ((currentSide >= 0f) != (nextSide >= 0f)) s_ShapedPolyB.Add(Vector2.Lerp(currentPoint, nextPoint, currentSide / (currentSide - nextSide)));
            }
            s_ShapedPoly.Clear();
            s_ShapedPoly.AddRange(s_ShapedPolyB);
        }

        // A sheet in the outline's shape, both windings, for the dark backing behind a view.
        internal static void BuildOutlineSheet(Mesh mesh, Vector3[] outline, Vector3 center, Vector3 right, Vector3 up)
        {
            int pointCount = outline.Length;
            var vertices = new Vector3[pointCount];
            var uvs = new Vector2[pointCount];
            for (int index = 0; index < pointCount; index++)
            {
                vertices[index] = outline[index];
                Vector3 offset = outline[index] - center;
                uvs[index] = new Vector2(Vector3.Dot(offset, right), Vector3.Dot(offset, up));
            }
            var triangles = new List<int>();
            for (int index = 0; index < pointCount - 2; index++)
            {
                triangles.Add(0); triangles.Add(index + 1); triangles.Add(index + 2);
                triangles.Add(0); triangles.Add(index + 2); triangles.Add(index + 1);
            }
            mesh.vertices = vertices;
            mesh.uv = uvs;
            mesh.triangles = triangles.ToArray();
        }
    }
}
