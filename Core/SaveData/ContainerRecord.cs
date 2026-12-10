using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // Matching a saved container to a clone container: position is the stable identity (the game's own lookup), then name and nearest, and the old name+index key only as a fallback.
    internal class ContainerRecord
    {
        public string key;
        public string name;
        public Vector3 position;
        public bool hasPosition;
        public string data;
        public string raw;   // the record as written, for carrying it forward unmatched
    }
}
