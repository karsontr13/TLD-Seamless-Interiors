using System.Collections;
using System.Collections.Generic;
using System.IO;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public enum LegacyImportState
    {
        Unknown = 0,
        NotNeeded = 1,   // nothing to import (new game, already imported, never visited)
        Pending = 2,     // data found, waiting to be transcoded
        Done = 3,
        Failed = 4,
    }
}
