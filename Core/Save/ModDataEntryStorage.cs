using ModData;

namespace SeamlessInteriors
{
    // Entries kept by the ModData mod, which writes them to disk with the game's save and deletes them with it.
    internal sealed class ModDataEntryStorage : ISaveEntryStorage
    {
        private readonly ModDataManager manager;

        internal ModDataEntryStorage(string modName)
        {
            manager = new ModDataManager(modName, false);
        }

        public string Load(string entryName) => manager.Load(entryName);

        public bool Save(string text, string entryName) => manager.Save(text, entryName);
    }
}
