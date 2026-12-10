using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class FrostCells
    {
        public readonly List<Vector3> Points = new List<Vector3>();   // (along A, along B, -)
        public readonly List<Vector2> Uvs = new List<Vector2>();
        public readonly List<int> Tris = new List<int>();

        public Mesh ToMesh(System.Func<Vector3, Vector3> place)
        {
            var mesh = new Mesh { name = "SI_HallFrost" };
            var vertices = new Vector3[Points.Count];
            for (int index = 0; index < vertices.Length; index++) vertices[index] = place(Points[index]);
            mesh.vertices = vertices;
            mesh.uv = Uvs.ToArray();
            mesh.triangles = Tris.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
