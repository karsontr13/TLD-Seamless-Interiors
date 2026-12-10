using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace SeamlessInteriors
{
    public class FireFact
    {
        public string Guid;
        public Vector3 StovePosition, FirePosition;
        public Quaternion FireRotation = Quaternion.identity;
    }
}
