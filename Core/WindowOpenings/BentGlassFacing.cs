using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class BentGlassFacing
    {
        public Vector3 Normal;          // level, as modeled: may look into the room or out of it
        public float Area;
        public List<Vector3> Corners = new List<Vector3>();
        public Vector3 Middle;
    }
}
