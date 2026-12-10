using System.Collections.Generic;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // The flat snow on the glass: marching squares over the glass's own rectangle.
    internal class GlassSnowFill
    {
        private readonly Vector3 m_Origin, m_AcrossAxis, m_UpAxis, m_Out;
        private readonly float m_Width, m_Height;
        private readonly List<GlassSnowSource> m_Sources;
        private readonly List<Vector3> m_FirstPoints = new List<Vector3>(), m_SecondPoints = new List<Vector3>(), m_ThirdPoints = new List<Vector3>();
        private readonly List<int>[,] m_Buckets = new List<int>[BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X, BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y];
        private readonly Terrain[] m_Terrains = Terrain.activeTerrains;
        private Material m_Material;
        private float m_TextureCoordinatesPerMetre = BuildingToRoomSnow.GLASS_SNOW_TEXTURE_COORDINATE_PER_METRE_FALLBACK;

        private readonly Vector3 m_G00; private readonly float m_GlassW, m_GlassH; private readonly bool m_SkipDrift;

        public GlassSnowFill(Vector3 glassCorner, Vector3 acrossAxis, Vector3 upAxis, Vector3 outward, float glassWidth, float glassHeight, List<GlassSnowSource> sources, bool skipDrift)
        {
            m_AcrossAxis = acrossAxis; m_UpAxis = upAxis; m_Out = outward; m_Sources = sources;
            m_G00 = glassCorner; m_GlassW = glassWidth; m_GlassH = glassHeight; m_SkipDrift = skipDrift;
            m_Origin = glassCorner - acrossAxis * BuildingToRoomSnow.GLASS_SNOW_MARGIN - upAxis * BuildingToRoomSnow.GLASS_SNOW_MARGIN;
            m_Width = glassWidth + 2f * BuildingToRoomSnow.GLASS_SNOW_MARGIN; m_Height = glassHeight + 2f * BuildingToRoomSnow.GLASS_SNOW_MARGIN;
        }

        public bool Build(out Mesh mesh, out Material material)
        {
            mesh = null; material = null;
            Gather();

            const int gridColumns = BuildingToRoomSnow.GLASS_SNOW_GRID_X, gridRows = BuildingToRoomSnow.GLASS_SNOW_GRID_Y;
            var inside = new bool[gridColumns + 1, gridRows + 1];
            int count = 0;
            for (int index = 0; index <= gridColumns; index++)
                for (int innerIndex = 0; innerIndex <= gridRows; innerIndex++)
                    if (inside[index, innerIndex] = Inside(PointAt(m_Width * index / gridColumns, m_Height * innerIndex / gridRows))) count++;
            if (count == 0) return false;
            if (m_Material == null) m_Material = FirstSnowMaterial();
            if (m_Material == null) return false;

            var vertices = new List<Vector3>(); var keys = new Dictionary<long, int>(); var triangles = new List<int>();
            Vector3 off = m_Out * BuildingToRoomSnow.GLASS_SNOW_GAP;
            int Corner(int index, int innerIndex)
            {
                long key = ((long)index * 100000 + innerIndex) * 3;
                if (!keys.TryGetValue(key, out int otherIndex)) { otherIndex = vertices.Count; vertices.Add(PointAt(m_Width * index / gridColumns, m_Height * innerIndex / gridRows) + off); keys[key] = otherIndex; }
                return otherIndex;
            }
            int Edge(int index, int innerIndex, int neighbourColumn, int neighbourRow)
            {
                long key = ((long)index * 100000 + innerIndex) * 3 + (neighbourColumn != index ? 1 : 2);
                if (keys.TryGetValue(key, out int otherIndex)) return otherIndex;
                float startX = m_Width * index / gridColumns, startY = m_Height * innerIndex / gridRows, endX = m_Width * neighbourColumn / gridColumns, endY = m_Height * neighbourRow / gridRows;
                bool startInside = inside[index, innerIndex]; float lowerBound = 0f, upperBound = 1f;
                for (int iteration = 0; iteration < 10; iteration++)
                {
                    float mid = (lowerBound + upperBound) * 0.5f;
                    if (Inside(PointAt(startX + (endX - startX) * mid, startY + (endY - startY) * mid)) == startInside) lowerBound = mid; else upperBound = mid;
                }
                float crossingFraction = (lowerBound + upperBound) * 0.5f;
                otherIndex = vertices.Count; vertices.Add(PointAt(startX + (endX - startX) * crossingFraction, startY + (endY - startY) * crossingFraction) + off); keys[key] = otherIndex;
                return otherIndex;
            }
            int[] cornerColumns = new int[4], cornerRows = new int[4];
            var poly = new List<int>(8);
            for (int index = 0; index < gridColumns; index++)
                for (int innerIndex = 0; innerIndex < gridRows; innerIndex++)
                {
                    cornerColumns[0] = index; cornerColumns[1] = index + 1; cornerColumns[2] = index + 1; cornerColumns[3] = index;
                    cornerRows[0] = innerIndex; cornerRows[1] = innerIndex; cornerRows[2] = innerIndex + 1; cornerRows[3] = innerIndex + 1;
                    poly.Clear();
                    for (int cornerIndex = 0; cornerIndex < 4; cornerIndex++)
                    {
                        int currentCorner = cornerIndex, nextCorner = (cornerIndex + 1) % 4;
                        if (inside[cornerColumns[currentCorner], cornerRows[currentCorner]]) poly.Add(Corner(cornerColumns[currentCorner], cornerRows[currentCorner]));
                        if (inside[cornerColumns[currentCorner], cornerRows[currentCorner]] != inside[cornerColumns[nextCorner], cornerRows[nextCorner]])
                        {
                            int edgeColumn = System.Math.Min(cornerColumns[currentCorner], cornerColumns[nextCorner]), edgeRow = System.Math.Min(cornerRows[currentCorner], cornerRows[nextCorner]);
                            poly.Add(Edge(edgeColumn, edgeRow, cornerColumns[currentCorner] == cornerColumns[nextCorner] ? edgeColumn : edgeColumn + 1, cornerRows[currentCorner] == cornerRows[nextCorner] ? edgeRow : edgeRow + 1));
                        }
                    }
                    for (int deepIndex = 1; deepIndex + 1 < poly.Count; deepIndex++) { triangles.Add(poly[0]); triangles.Add(poly[deepIndex]); triangles.Add(poly[deepIndex + 1]); }
                }
            if (triangles.Count < 3) return false;

            // Facing the room.
            Vector3 faceNormal = Vector3.Cross(vertices[triangles[1]] - vertices[triangles[0]], vertices[triangles[2]] - vertices[triangles[0]]);
            if (Vector3.Dot(faceNormal, -m_Out) < 0f)
                for (int deepIndex = 0; deepIndex < triangles.Count; deepIndex += 3) { int swappedValue = triangles[deepIndex + 1]; triangles[deepIndex + 1] = triangles[deepIndex + 2]; triangles[deepIndex + 2] = swappedValue; }

            var uvs = new List<Vector2>(vertices.Count); var normals = new List<Vector3>(vertices.Count);
            for (int deepIndex = 0; deepIndex < vertices.Count; deepIndex++)
            {
                Vector3 vertexOffset = vertices[deepIndex] - m_Origin;
                uvs.Add(new Vector2(Vector3.Dot(vertexOffset, m_AcrossAxis), Vector3.Dot(vertexOffset, m_UpAxis)) * m_TextureCoordinatesPerMetre);
                normals.Add(-m_Out);
            }
            mesh = new Mesh();
            mesh.vertices = vertices.ToArray(); mesh.normals = normals.ToArray(); mesh.uv = uvs.ToArray(); mesh.triangles = triangles.ToArray();
            mesh.RecalculateBounds();
            material = m_Material;
            return true;
        }

        private Vector3 PointAt(float acrossDistance, float upDistance) { return m_Origin + m_AcrossAxis * acrossDistance + m_UpAxis * upDistance; }

        // Triangles in front of the glass within reach, bucketed by where they fall on it.
        private void Gather()
        {
            for (int index = 0; index < BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X; index++)
                for (int innerIndex = 0; innerIndex < BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y; innerIndex++) m_Buckets[index, innerIndex] = new List<int>();
            foreach (var glassSnowSource in m_Sources)
                for (int deepIndex = 0; deepIndex < glassSnowSource.FirstPoints.Length; deepIndex++)
                {
                    Vector3 firstPoint = glassSnowSource.FirstPoints[deepIndex], secondPoint = glassSnowSource.SecondPoints[deepIndex], thirdPoint = glassSnowSource.ThirdPoints[deepIndex];
                    if (m_SkipDrift && BuildingToRoomSnow.IsGlassSnowDriftTriangle(firstPoint, secondPoint, thirdPoint, m_G00, m_AcrossAxis, m_UpAxis, m_Out, m_GlassW, m_GlassH)) continue;
                    float firstDepth = Vector3.Dot(firstPoint - m_Origin, m_Out), secondDepth = Vector3.Dot(secondPoint - m_Origin, m_Out), thirdDepth = Vector3.Dot(thirdPoint - m_Origin, m_Out);
                    if (Mathf.Max(firstDepth, Mathf.Max(secondDepth, thirdDepth)) < 0f || Mathf.Min(firstDepth, Mathf.Min(secondDepth, thirdDepth)) > BuildingToRoomSnow.GLASS_SNOW_REACH) continue;
                    float firstAcross = Vector3.Dot(firstPoint - m_Origin, m_AcrossAxis), secondAcross = Vector3.Dot(secondPoint - m_Origin, m_AcrossAxis), thirdAcross = Vector3.Dot(thirdPoint - m_Origin, m_AcrossAxis);
                    float firstUp = Vector3.Dot(firstPoint - m_Origin, m_UpAxis), secondUp = Vector3.Dot(secondPoint - m_Origin, m_UpAxis), thirdUp = Vector3.Dot(thirdPoint - m_Origin, m_UpAxis);
                    int minimumBucketX = Mathf.FloorToInt(Mathf.Min(firstAcross, Mathf.Min(secondAcross, thirdAcross)) / m_Width * BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X);
                    int maximumBucketX = Mathf.FloorToInt(Mathf.Max(firstAcross, Mathf.Max(secondAcross, thirdAcross)) / m_Width * BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X);
                    int minimumBucketY = Mathf.FloorToInt(Mathf.Min(firstUp, Mathf.Min(secondUp, thirdUp)) / m_Height * BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y);
                    int maximumBucketY = Mathf.FloorToInt(Mathf.Max(firstUp, Mathf.Max(secondUp, thirdUp)) / m_Height * BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y);
                    if (maximumBucketX < 0 || maximumBucketY < 0 || minimumBucketX >= BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X || minimumBucketY >= BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y) continue;
                    if (m_Material == null) { m_Material = glassSnowSource.Material; m_TextureCoordinatesPerMetre = glassSnowSource.TextureCoordinatesPerMetre; }
                    int index = m_FirstPoints.Count; m_FirstPoints.Add(firstPoint); m_SecondPoints.Add(secondPoint); m_ThirdPoints.Add(thirdPoint);
                    for (int innerIndex = System.Math.Max(0, minimumBucketX); innerIndex <= System.Math.Min(BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X - 1, maximumBucketX); innerIndex++)
                        for (int secondIndex = System.Math.Max(0, minimumBucketY); secondIndex <= System.Math.Min(BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y - 1, maximumBucketY); secondIndex++) m_Buckets[innerIndex, secondIndex].Add(index);
                }
        }

        private Material FirstSnowMaterial()
        {
            foreach (var glassSnowSource in m_Sources) if (glassSnowSource.Material != null) { m_TextureCoordinatesPerMetre = glassSnowSource.TextureCoordinatesPerMetre; return glassSnowSource.Material; }
            return null;
        }

        private bool Inside(Vector3 glassPoint)
        {
            return Raw(glassPoint) || Raw(glassPoint - m_UpAxis * BuildingToRoomSnow.GLASS_SNOW_PAD_UP);
        }

        // Below the terrain, or the first snow surface straight out is a back face.
        private bool Raw(Vector3 glassPoint)
        {
            Vector3 liftedPoint = glassPoint + m_Out * 0.001f;
            foreach (var terrain in m_Terrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 targetPoint = terrain.transform.position, size = terrain.terrainData.size;
                if (liftedPoint.x < targetPoint.x || liftedPoint.z < targetPoint.z || liftedPoint.x > targetPoint.x + size.x || liftedPoint.z > targetPoint.z + size.z) continue;
                if (liftedPoint.y < terrain.SampleHeight(liftedPoint) + targetPoint.y) return true;
            }
            Vector3 offsetFromCorner = glassPoint - m_Origin;
            int bucketX = (int)(Vector3.Dot(offsetFromCorner, m_AcrossAxis) / m_Width * BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X), bucketY = (int)(Vector3.Dot(offsetFromCorner, m_UpAxis) / m_Height * BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y);
            if (bucketX < 0 || bucketY < 0 || bucketX >= BuildingToRoomSnow.GLASS_SNOW_BUCKETS_X || bucketY >= BuildingToRoomSnow.GLASS_SNOW_BUCKETS_Y) return false;
            float best = BuildingToRoomSnow.GLASS_SNOW_REACH; bool back = false;
            foreach (int deepIndex in m_Buckets[bucketX, bucketY])
            {
                Vector3 firstCorner = m_FirstPoints[deepIndex], firstEdge = m_SecondPoints[deepIndex] - firstCorner, secondEdge = m_ThirdPoints[deepIndex] - firstCorner;
                Vector3 rayCross = Vector3.Cross(m_Out, secondEdge);
                float det = Vector3.Dot(firstEdge, rayCross);
                if (Mathf.Abs(det) < 1e-9f) continue;
                float inv = 1f / det; Vector3 originOffset = liftedPoint - firstCorner;
                float firstBarycentric = Vector3.Dot(originOffset, rayCross) * inv; if (firstBarycentric < 0f || firstBarycentric > 1f) continue;
                Vector3 offsetCross = Vector3.Cross(originOffset, firstEdge);
                float secondBarycentric = Vector3.Dot(m_Out, offsetCross) * inv; if (secondBarycentric < 0f || firstBarycentric + secondBarycentric > 1f) continue;
                float hitDistance = Vector3.Dot(secondEdge, offsetCross) * inv; if (hitDistance <= 0f || hitDistance >= best) continue;
                best = hitDistance; back = Vector3.Dot(Vector3.Cross(firstEdge, secondEdge), m_Out) > 0f;
            }
            return back;
        }
    }
}
