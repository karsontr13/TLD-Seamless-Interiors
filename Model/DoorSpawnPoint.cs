using UnityEngine;

namespace SeamlessInteriors
{
    // Per-door spawn coordinates, for buildings with more than one entrance.
    public class DoorSpawnPoint
    {
        public string DoorName;        // Name of the door object (or a substring of it)
        public Vector3 DoorTransformPosition;
        public Vector3 EntryPosition;  // interior coordinate to spawn at when entering here
        public Vector3 ExitPosition;   // exterior coordinate to spawn at when leaving here
    }
}
