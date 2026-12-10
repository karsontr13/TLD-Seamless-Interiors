using Il2Cpp;
using System;
using System.IO;

namespace SeamlessInteriors
{
    internal static class SaveStoreMigration
    {
        // Holds the session token of the session that imported the old files and PlayerPrefs.
        internal const string LegacyDataImportedEntry = "legacy_data_imported";

        // Old files go here once ModData has them on disk.
        internal const string ImportedFilesFolderName = "ImportedToModData";

        // Called by SaveStore each time ModData has loaded a save.
        internal static void OnSaveStorePrepared(string saveName)
        {
            string importingSession = ModServices.Saves.Read(LegacyDataImportedEntry);
            if (importingSession == null) ImportLegacySaveData(saveName);
            else if (importingSession != ModServices.Saves.SessionToken) MoveImportedLegacyFilesAside(saveName);

            VanillaReturn.ApplyPendingSetAside(saveName);
        }

        // Copies the save's old SeamlessInteriorsData files and PlayerPrefs records into ModData.
        private static void ImportLegacySaveData(string saveName)
        {
            int importedFiles = 0;
            foreach (string filePath in ListLegacyFiles(saveName))
            {
                string fileName = Path.GetFileName(filePath);
                if (!SaveNames.IsImportableLegacyFile(fileName)) continue;

                string entryName = fileName.Substring(saveName.Length + 1);
                if (ModServices.Saves.Exists(entryName)) continue;

                try
                {
                    if (ModServices.Saves.Write(entryName, File.ReadAllText(filePath))) importedFiles++;
                }
                catch (Exception exception)
                {
                    ModLogger.ErrorOnce($"[SAVE-STORE] '{fileName}' could not be imported", exception);
                }
            }

            int importedRecords = ImportLegacyPlayerPrefs(saveName);
            ModServices.Saves.Write(LegacyDataImportedEntry, ModServices.Saves.SessionToken);

            if (importedFiles > 0 || importedRecords > 0)
                ModLogger.Info($"[SAVE-STORE] '{saveName}': {importedFiles} old data files and {importedRecords} PlayerPrefs records moved into ModData.");
        }

        private static int ImportLegacyPlayerPrefs(string saveName)
        {
            int imported = 0;
            foreach (var config in InteriorCatalog.SupportedInteriors)
            {
                if (config == null) continue;
                string key = config.SaveKeyPrefix + saveName;
                if (!UnityEngine.PlayerPrefs.HasKey(key) || ModServices.Saves.Exists(Spawning.GetLootGeneratedEntryName(config))) continue;

                Spawning.SetLootGenerated(config, UnityEngine.PlayerPrefs.GetInt(key, 0) == 1);
                imported++;
            }

            if (UnityEngine.PlayerPrefs.HasKey(SaveData.PLAYER_INSIDE_KEY_PREFIX + saveName) && !ModServices.Saves.Exists(SaveData.PlayerInsideEntry))
            {
                string insideId = UnityEngine.PlayerPrefs.GetString(SaveData.PLAYER_INSIDE_KEY_PREFIX + saveName, "");
                ModServices.Saves.Write(SaveData.PlayerInsideEntry, string.IsNullOrEmpty(insideId) ? SaveData.PlayerOutsideValue : insideId);
                ModServices.Saves.Write(SaveData.PlayerLocalPositionEntry, UnityEngine.PlayerPrefs.GetString(SaveData.PLAYER_LOCALPOS_KEY_PREFIX + saveName, ""));
                ModServices.Saves.Write(SaveData.PlayerLocalRotationEntry, UnityEngine.PlayerPrefs.GetString(SaveData.PLAYER_LOCALROT_KEY_PREFIX + saveName, ""));
                imported++;
            }
            return imported;
        }

        // A later session found the import on disk: the old files are no longer needed.
        private static void MoveImportedLegacyFilesAside(string saveName)
        {
            string targetFolder = Path.Combine(Path.Combine(ModServices.ModPaths.DataDirectory(), ImportedFilesFolderName), saveName);
            int moved = 0;

            foreach (string filePath in ListLegacyFiles(saveName))
            {
                string fileName = Path.GetFileName(filePath);
                if (!SaveNames.IsImportableLegacyFile(fileName) && !SaveNames.IsStagedLegacyFile(fileName)) continue;

                try
                {
                    Directory.CreateDirectory(targetFolder);
                    string targetPath = Path.Combine(targetFolder, fileName);
                    if (File.Exists(targetPath)) File.Delete(targetPath);
                    File.Move(filePath, targetPath);
                    moved++;
                }
                catch (Exception exception)
                {
                    ModLogger.ErrorOnce($"[SAVE-STORE] '{fileName}' could not be moved aside", exception);
                }
            }

            if (moved > 0)
                ModLogger.Info($"[SAVE-STORE] '{saveName}': {moved} old data files are in ModData now and were moved to {targetFolder}.");
        }

        private static string[] ListLegacyFiles(string saveName)
        {
            try { return Directory.GetFiles(ModServices.ModPaths.DataDirectory(), saveName + "_*"); }
            catch (System.Exception exception) { ModLogger.ErrorOnce("[SAVE-STORE] ListLegacyFiles failed", exception); return new string[0]; }
        }
    }
}
