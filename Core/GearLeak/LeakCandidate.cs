using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal struct LeakCandidate
    {
        public Il2Cpp.GearItem Gear;
        public Vector3 Position;
        public bool Lifted;
        public bool HasOldPosition;
        public Vector3 OldPosition;
        public bool FellOut;
    }
}
