using Il2Cpp;

namespace SeamlessInteriors
{
    // Builds the mod's services and connects each one to the game.
    internal static class ModServices
    {
        private const string MOD_DATA_NAME = "SeamlessInteriors";

        internal static readonly ISaveStore Saves = new SaveStore(
            new ModDataEntryStorage(MOD_DATA_NAME),
            () => SaveGameSystem.m_CurrentSaveName,
            SaveStoreMigration.OnSaveStorePrepared,
            message => ModLogger.Warning(message, nameof(SaveStore)));
    }
}
