using System.Collections.Generic;
using Il2Cpp;
using Il2CppTLD.Interactions;
using UnityEngine;

namespace SeamlessInteriors
{
    internal class WindowDrift
    {
        public int Opening;
        public bool Unplaceable;
        public GameObject GameObject;
        public TimedHoldInteraction Hold;
        public Vector3 FloorPoint;
        public Quaternion Rotation;
        public Vector3 FullScale;
        public float ShownDrift = -1f;
        public bool Cancelled;
    }
}
