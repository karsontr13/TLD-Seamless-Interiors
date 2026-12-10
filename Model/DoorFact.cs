using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    // A door into this building. Towns with random layouts (Milton) hold one per layout at the same spot;
    // the layout is a RandomSpawnObject choice the region's save keeps (VariantPdid picked VariantName).
    public class DoorFact
    {
        public string Guid, VariantPdid, VariantName;
        public bool Instanced, HasPosition;
        public Vector3 Position;
    }
}
