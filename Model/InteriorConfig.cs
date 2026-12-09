using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    // Static configuration of one interior.
    public class InteriorConfig
    {
        // Unique id: several buildings can share a scene or shell, so every config needs its own id; empty falls back to InteriorSceneBaseName.
        public string InstanceId;

        // Returns InstanceId when set, otherwise InteriorSceneBaseName.
        public string ResolvedInstanceId => string.IsNullOrEmpty(InstanceId) ? InteriorSceneBaseName : InstanceId;

        // Names or prefab names of outdoor objects that stick into the interior and
        // therefore have to be hidden.
        public List<string> ExternalObjectsToHide = new List<string>();
        public string ExteriorSceneName;
        public string InteriorSceneBaseName;

        // Scene name the doors of the real building ask for when it differs from the loaded interior scene.
        public string DoorTargetSceneName;

        // True when a door that loads the given scene leads into this interior.
        public bool IsEnteredByScene(string sceneName) =>
            sceneName == InteriorSceneBaseName || (!string.IsNullOrEmpty(DoorTargetSceneName) && sceneName == DoorTargetSceneName);

        public string ExteriorShellPrefabName;
        public float YOffset;
        public Vector3 ScaleAdjustment;
        public Vector3 FallbackPosition;

        // Objects inside the cloned scene to remove or switch off after cloning.
        public List<string> ObjectsToDestroy = new List<string>();
        public List<string> ObjectsToDisable = new List<string>();
        public Vector3 EntrySpawnPosition;  // fallback for single-door buildings
        public Vector3 ExitSpawnPosition;   // fallback for single-door buildings

        // Per-door spawn points, for buildings with more than one entrance.
        public List<DoorSpawnPoint> DoorSpawnPoints = new List<DoorSpawnPoint>();

        // Rotation applied to the clone so it lines up with the exterior shell.
        public Vector3 RotationOffset;

        // Moves the clone away from its shell by this offset (default 80 m straight up) so the two never overlap; Vector3.zero restores the original placement.
        public Vector3 ParkOffset = new Vector3(0f, 80f, 0f);

        public bool IsParked => ParkOffset != Vector3.zero;

        // Pin the clone to FallbackPosition instead of the shell's own position.
        public bool ForceExactPosition;

        // How far from the clone root its parts may reach and still count as the building's volume.
        // Raise it for a sprawling interior (the mine concentrator's wings lie 130 m out).
        public float BoundsRadius = 30f;

        // Terrain hole carved under the building (zero = no hole).
        public Vector3 TerrainHoleSize = Vector3.zero;
        public Vector3 TerrainHoleOffset = Vector3.zero;
        // Set: the hole is a rectangle turned by this yaw, sunk only to TerrainHoleOffset.y
        // (under a basement floor), a shallow pit beside the walls. Unset: world-axis box, sunk deep.
        public float? TerrainHoleYaw = null;
        // More turned rectangles for a building spread over several parts (world centre, size, yaw);
        // each is sunk to its own Offset.y.
        public List<TerrainHoleRectangle> TerrainHoles = null;

        // Nested scene transitions (e.g. the basement door inside FarmHouse).
        public List<SubInteriorLink> SubInteriorLinks = new List<SubInteriorLink>();

        // SaveKeyPrefix is InstanceId based, so buildings sharing a scene never clash.
        public string SaveKeyPrefix => $"{ResolvedInstanceId}Gen_";

        // Optional key this building's data is stored under in the pre-mod save slot; set by hand only when automatic resolution picks the wrong entry (F6 lists the keys).
        public string LegacySceneKeyOverride;

        // Caches for name lookups: HashSets built lazily on first use replace linear list scans per transform.
        private HashSet<string> _destroySet;
        private HashSet<string> _disableSet;

        public HashSet<string> DestroySet
        {
            get
            {
                if (_destroySet == null)
                    _destroySet = (ObjectsToDestroy != null)
                        ? new HashSet<string>(ObjectsToDestroy)
                        : new HashSet<string>();
                return _destroySet;
            }
        }

        public HashSet<string> DisableSet
        {
            get
            {
                if (_disableSet == null)
                    _disableSet = (ObjectsToDisable != null)
                        ? new HashSet<string>(ObjectsToDisable)
                        : new HashSet<string>();
                return _disableSet;
            }
        }
    }
}
