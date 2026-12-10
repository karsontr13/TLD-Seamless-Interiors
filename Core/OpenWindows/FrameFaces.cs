using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // A frame mesh's room-facing flat faces, in (A, B) from origin, to read its texture and material at a point.
    internal sealed class FrameFaces
    {
        private readonly Vector2[] ProjectedPoints, TextureCoordinates;
        private readonly float[] OutwardDistances;
        private readonly int[] Triangles;
        public readonly Mesh Mesh;

        public FrameFaces(MeshFilter meshFilter, Vector3 origin, Vector3 firstAxis, Vector3 secondAxis, Vector3 outwardDirection)
        {
            Mesh = meshFilter.sharedMesh;
            var world = WindowSashes.WorldVerts(meshFilter);
            TextureCoordinates = Mesh.uv;
            Triangles = Mesh.triangles;
            ProjectedPoints = new Vector2[world.Length];
            OutwardDistances = new float[world.Length];
            for (int index = 0; index < world.Length; index++)
            {
                Vector3 cornerOffset = NoGarbageMath.Sub(world[index], origin);
                // Field by field: a Vector2 constructor is a call into the game, once a point.
                Vector2 projected = default(Vector2);
                projected.x = NoGarbageMath.Dot(cornerOffset, firstAxis); projected.y = NoGarbageMath.Dot(cornerOffset, secondAxis);
                ProjectedPoints[index] = projected;
                OutwardDistances[index] = NoGarbageMath.Dot(cornerOffset, outwardDirection);
            }
        }

        // The texture point on the room-most face at (a, b), or fallback when no face lies there; tri is that
        // face's first index in the triangle list, or -1.
        public Vector2 TextureCoordinateAt(Vector2 point, Vector2 fallback, out int triangle)
        {
            triangle = -1;
            if (TextureCoordinates.Length != ProjectedPoints.Length) return fallback;
            float best = float.MaxValue;
            Vector2 bestTextureCoordinate = fallback;
            for (int triangleStart = 0; triangleStart + 2 < Triangles.Length; triangleStart += 3)
            {
                int firstIndex = Triangles[triangleStart], secondIndex = Triangles[triangleStart + 1], thirdIndex = Triangles[triangleStart + 2];
                // Flat faces facing the room only, near the glass.
                if (OutwardDistances[firstIndex] > 0.01f || OutwardDistances[firstIndex] < -0.15f || System.Math.Abs(OutwardDistances[firstIndex] - OutwardDistances[secondIndex]) > 0.003f || System.Math.Abs(OutwardDistances[firstIndex] - OutwardDistances[thirdIndex]) > 0.003f || OutwardDistances[firstIndex] >= best) continue;
                Vector2 corner = ProjectedPoints[firstIndex], secondCorner = ProjectedPoints[secondIndex], thirdCorner = ProjectedPoints[thirdIndex];
                Vector2 firstEdge = new Vector2(secondCorner.x - corner.x, secondCorner.y - corner.y), secondEdge = new Vector2(thirdCorner.x - corner.x, thirdCorner.y - corner.y);
                Vector2 pointOffset = new Vector2(point.x - corner.x, point.y - corner.y);
                float determinant = firstEdge.x * secondEdge.y - secondEdge.x * firstEdge.y;
                if (System.Math.Abs(determinant) < 1e-8f) continue;
                float firstWeight = (pointOffset.x * secondEdge.y - secondEdge.x * pointOffset.y) / determinant, secondWeight = (firstEdge.x * pointOffset.y - pointOffset.x * firstEdge.y) / determinant;
                if (firstWeight < 0f || secondWeight < 0f || firstWeight + secondWeight > 1f) continue;
                best = OutwardDistances[firstIndex];
                triangle = triangleStart;
                float cornerWeight = 1f - firstWeight - secondWeight;
                Vector2 cornerTexture = TextureCoordinates[firstIndex], secondTexture = TextureCoordinates[secondIndex], thirdTexture = TextureCoordinates[thirdIndex];
                bestTextureCoordinate = new Vector2(cornerTexture.x * cornerWeight + secondTexture.x * firstWeight + thirdTexture.x * secondWeight,
                                                    cornerTexture.y * cornerWeight + secondTexture.y * firstWeight + thirdTexture.y * secondWeight);
            }
            return bestTextureCoordinate;
        }

        // The material of the sub-mesh holding the face starting at tri, or fallback.
        public Material MaterialOf(int triangle, MeshRenderer renderer, Material fallback)
        {
            if (triangle < 0 || renderer == null) return fallback;
            var materials = renderer.sharedMaterials;
            for (int subMeshIndex = 0; subMeshIndex < Mesh.subMeshCount && subMeshIndex < materials.Length; subMeshIndex++)
            {
                var sub = Mesh.GetSubMesh(subMeshIndex);
                if (triangle >= sub.indexStart && triangle < sub.indexStart + sub.indexCount) return materials[subMeshIndex] ?? fallback;
            }
            return fallback;
        }
    }
}
