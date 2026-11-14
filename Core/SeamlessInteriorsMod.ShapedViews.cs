using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    public partial class SeamlessInteriorsMod
    {
        // ─── VIEWS CUT TO THE GLASS'S OWN OUTLINE ───
        //
        // Every view is drawn on a rectangle: a camera renders the rectangle of the window that is on
        // screen, and a four-cornered surface shows that picture with picture coordinates 0 to 1. A
        // window that is not a rectangle (the Radio Control Hut's triangular end-wall windows,
        // 2026-10-01) got that rectangle over its slanted edges. The owner: "I really wish there was a
        // quick win for triangular windows", and of the inside-out side, "we're likely going to do the
        // same thing".
        //
        // The camera and its rectangle stay exactly as they are. Only the surface changes: the glass's
        // outline, clipped to the on-screen rectangle, with each point's picture coordinates taken
        // from where it stands in that rectangle. The picture inside the outline is the same picture
        // the rectangle showed, trimmed (proven in the console that day on the hut's front window).
        // A rectangular window passes no outline and gets the four corners as before.
        //
        // The surfaces are shared between windows from frame to frame, so one that last showed an
        // outline is put back to four corners before a rectangle uses it.
        private static readonly HashSet<int> s_ShapedViewSurfaces = new HashSet<int>();
        private static readonly List<Vector2> s_ShapedPoly = new List<Vector2>();
        private static readonly List<Vector2> s_ShapedPolyB = new List<Vector2>();

        private static void WriteViewSurface(Mesh mesh, Vector3 firstPoint, Vector3 right, Vector3 up,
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

            // Clockwise across and up, as the four-cornered surface winds (bottom left, top left, top
            // right), so it faces the same way; a surface is drawn from its front only. The order is
            // read from the shape itself: the building's outlines are measured with "right" the other
            // way from the viewer's, the room's with the viewer's, so assuming one order hid the
            // building's triangles from outside while the room's showed (2026-10-01).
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
        private static void BuildOutlineSheet(Mesh mesh, Vector3[] outline, Vector3 center, Vector3 right, Vector3 up)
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
