using MelonLoader;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // A room's windows are found once, not once per view; the answer is kept per room and returned as a copy, and dropped when the room moves or changes.
    internal class WindowOpeningsFound
    {
        public GameObject Room;
        public Matrix4x4 Placed;
        public List<InteriorWindowOpening> Openings;
    }
}
