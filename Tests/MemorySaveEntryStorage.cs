using System.Collections.Generic;

namespace SeamlessInteriors
{
    // Stands in for ModData: a dictionary that can refuse writes or be emptied like a reload.
    internal sealed class MemorySaveEntryStorage : ISaveEntryStorage
    {
        private readonly Dictionary<string, string> entries = new Dictionary<string, string>();

        public bool IsReady { get; set; } = true;

        public string Load(string entryName) => entries.TryGetValue(entryName, out string text) ? text : null;

        public bool Save(string text, string entryName)
        {
            if (!IsReady) return false;
            entries[entryName] = text;
            return true;
        }

        public void Clear() => entries.Clear();
    }
}
