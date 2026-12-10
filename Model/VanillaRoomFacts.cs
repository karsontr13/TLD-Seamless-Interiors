using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Fixed facts of the game's scenes (scene ids, the clone's place in the region) needed to export a building without its region loaded.
    public class VanillaRoomFacts
    {
        public string Id, Scene, Region, Key;
        public string ExportKey;   // the key this save's export wrote it under
        public Matrix4x4 WorldToLocal = Matrix4x4.identity;
        public Quaternion InverseRotation = Quaternion.identity;
        public Vector3 BoundsMinimum, BoundsMaximum;
        public bool HasTransform;
        public readonly HashSet<string> SceneIds = new HashSet<string>();
        public readonly List<ContainerFact> Containers = new List<ContainerFact>();
        public readonly Dictionary<string, PlaceableFact> Placeables = new Dictionary<string, PlaceableFact>();
        public readonly List<FireFact> Fires = new List<FireFact>();
        public readonly List<DoorFact> Doors = new List<DoorFact>();

        // A door into this building. Towns with random layouts (Milton) hold one per layout at the same spot;
        // the layout is a RandomSpawnObject choice the region's save keeps (VariantPdid picked VariantName).
        public class DoorFact
        {
            public string Guid, VariantPdid, VariantName;
            public bool Instanced, HasPosition;
            public Vector3 Position;
        }

        // The key for the layout this save has; null with absent = true when the building is not in it.
        // A door's id differs from save to save, so it is read from the save's own door records by position.
        public string KeyFor(Dictionary<string, HashSet<string>> chosen, List<KeyValuePair<Vector3, string>> savedDoors,
                             out bool absent, out bool guessed)
        {
            absent = false; guessed = false;
            if (Doors.Count == 0) { guessed = true; return Key; }
            bool unknown = false;
            foreach (var doorFact in Doors)
            {
                HashSet<string> names;
                if (!string.IsNullOrEmpty(doorFact.VariantPdid))
                {
                    if (chosen == null || !chosen.TryGetValue(doorFact.VariantPdid, out names)) { unknown = true; continue; }
                    if (!names.Contains(doorFact.VariantName)) continue;
                }
                return DoorKey(doorFact, savedDoors, out guessed);
            }
            if (unknown) { guessed = true; return Key; }
            absent = true;
            return null;
        }

        private string DoorKey(DoorFact doorFact, List<KeyValuePair<Vector3, string>> savedDoors, out bool guessed)
        {
            guessed = false;
            if (!doorFact.Instanced) return Scene;
            if (doorFact.HasPosition && savedDoors != null)
                foreach (var pair in savedDoors)
                    if ((pair.Key - doorFact.Position).sqrMagnitude < 0.25f) return Scene + "_" + pair.Value;
            guessed = true;
            return Scene + "_" + doorFact.Guid;
        }

        public class ContainerFact
        {
            public string Guid, Name, PlaceableGuid;
            public Vector3 Position, RelativePosition;
            public Quaternion Rotation = Quaternion.identity, RelativeRotation = Quaternion.identity;
        }

        public class PlaceableFact { public string Guid, Name, Addressable; }

        public class FireFact
        {
            public string Guid;
            public Vector3 StovePosition, FirePosition;
            public Quaternion FireRotation = Quaternion.identity;
        }

        public Vector3 ToLocal(Vector3 world) { return WorldToLocal.MultiplyPoint3x4(world); }
        public Quaternion ToLocal(Quaternion world) { return InverseRotation * world; }

        public bool ContainsLocal(Vector3 point, float margin)
        {
            return point.x >= BoundsMinimum.x - margin && point.y >= BoundsMinimum.y - margin && point.z >= BoundsMinimum.z - margin
                && point.x <= BoundsMaximum.x + margin && point.y <= BoundsMaximum.y + margin && point.z <= BoundsMaximum.z + margin;
        }
    }
}
