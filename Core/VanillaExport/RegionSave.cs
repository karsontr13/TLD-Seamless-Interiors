using Il2Cpp;
using MelonLoader;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace SeamlessInteriors
{
    // What the region's own entry in the save says: its RandomSpawnObject choices (town layouts) and its
    // doors' ids, which differ from save to save. Both null when the region has no entry.
    internal class RegionSave
    {
        public Dictionary<string, HashSet<string>> Choices;
        public List<KeyValuePair<Vector3, string>> Doors;
    }
}
