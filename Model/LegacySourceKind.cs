using System.Collections;
using System.Collections.Generic;
using System.IO;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // Where this building's pre-mod data was found in the save slot.
    public enum LegacySourceKind
    {
        None = 0,
        Guid = 1,   // addressed by the entrance door's LoadScene GUID (instanced scenes)
        Name = 2,   // addressed by the plain interior scene name
    }
}
