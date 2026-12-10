using UnityEngine;

namespace SeamlessInteriors
{
    // Link definition for nested scene transitions (e.g. FarmHouse -> Basement):
    // doors that lead from one interior scene into another.
    public class SubInteriorLink
    {
        // InstanceId of the target instance (the key in the ActiveInteriors dictionary).
        public string TargetInstanceId;

        // World-space position of the door inside the parent scene (used for matching).
        public Vector3 ParentDoorPosition;

        // Where the player spawns when entering the child (in the child clone's space).
        public Vector3 ChildSpawnPosition;

        // Where the player spawns when coming back (in the parent clone's space).
        public Vector3 ParentSpawnPosition;
    }
}
