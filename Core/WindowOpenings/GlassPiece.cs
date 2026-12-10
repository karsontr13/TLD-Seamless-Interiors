using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class GlassPiece
    {
        public Vector3 Normal;          // level, as modeled
        public Vector3 Along;
        public float Bottom, Top;
        public List<Vector3> Corners = new List<Vector3>();
        public int Group;
        public Renderer Source;         // the glass object this piece is part of

        // Across and depth of this piece's corners in another piece's frame, from that piece's first corner, never as dot products of far-away world positions.
        public void MeasureIn(GlassPiece frame, out float lowerBound, out float upperBound, out float depth)
        {
            lowerBound = float.MaxValue; upperBound = float.MinValue; depth = 0f;
            for (int index = 0; index < Corners.Count; index++)
            {
                Vector3 offsetFromFrame = Corners[index] - frame.Corners[0];
                float alongCoordinate = Vector3.Dot(offsetFromFrame, frame.Along);
                if (alongCoordinate < lowerBound) lowerBound = alongCoordinate; if (alongCoordinate > upperBound) upperBound = alongCoordinate;
                depth += Vector3.Dot(offsetFromFrame, frame.Normal);
            }
            depth /= Corners.Count;
        }
    }
}
