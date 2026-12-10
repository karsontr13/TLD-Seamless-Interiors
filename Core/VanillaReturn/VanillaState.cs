using Il2Cpp;
using MelonLoader;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SeamlessInteriors
{
    internal class VanillaState
    {
        public long Seen;
        public readonly Dictionary<string, string> Exported = new Dictionary<string, string>();
        public readonly Dictionary<string, string> Reimport = new Dictionary<string, string>();
    }
}
