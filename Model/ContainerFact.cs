using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public class ContainerFact
    {
        public string Guid, Name, PlaceableGuid;
        public Vector3 Position, RelativePosition;
        public Quaternion Rotation = Quaternion.identity, RelativeRotation = Quaternion.identity;
    }
}
