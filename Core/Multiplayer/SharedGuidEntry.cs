#if SI_MULTIPLAYER
using Il2Cpp;
using System.Collections.Generic;
using UnityEngine;

namespace SeamlessInteriors
{
    internal sealed class SharedGuidEntry
    {
        internal GameObject Owner;
        internal string OwnGuid;
        internal string SharedGuid;
    }
}
#endif
