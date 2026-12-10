using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SeamlessInteriors
{
    // A fire holds the frost off: while a fire burns in a building its cleaned windows' hours are kept at now; checked once a second, fires re-found every minute.
    internal class WindowFrostFires
    {
        public UnityEngine.GameObject Room;
        public readonly List<Il2Cpp.Fire> Fires = new List<Il2Cpp.Fire>();
        public float NextScan;
        public bool Burning;
    }
}
