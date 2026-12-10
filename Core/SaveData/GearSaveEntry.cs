using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // ─── Restoring saved gear (for items lost across a game restart) ───
    internal class GearSaveEntry
    {
        public string name;
        public string guid;
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;
        public bool active = true;
        // The output of the game's own GearItem.SerializeToString(); older files lack it and only the transform is restored.
        public string serialized;
    }
}
