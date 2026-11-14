using System;
using System.Collections.Generic;
using Il2Cpp;
using ModData;

namespace SeamlessInteriors
{
    // Per-save mod data, kept by the ModData mod inside the save's own .moddata file.
    // ModData writes it to disk together with the game's save and deletes it with the save.
    internal static class SaveStore
    {
        private const string ModDataName = "SeamlessInteriors";

        // Internal entries; never mod content.
        private const string SessionTokenEntry = "session_token";
        private const string EntryListEntry = "entry_list";

        private static readonly ModDataManager Storage = new ModDataManager(ModDataName, false);
        private static readonly HashSet<string> EntryNames = new HashSet<string>();

        private static string preparedSaveName;
        private static string sessionToken;
        private static bool notReadyReported;

        internal static bool IsInternalEntry(string entryName)
        {
            return entryName == SessionTokenEntry || entryName == EntryListEntry;
        }

        // The token this session wrote. An entry holding it was written in this session.
        internal static string SessionToken => sessionToken;

        // True when ModData holds the current save's data. Runs the one-time preparation per loaded save.
        internal static bool Prepare()
        {
            string saveName = SaveGameSystem.m_CurrentSaveName;
            if (string.IsNullOrEmpty(saveName)) return false;

            if (saveName == preparedSaveName && sessionToken != null && Storage.Load(SessionTokenEntry) == sessionToken)
                return true;

            // A fresh token tells a reloaded ModData cache apart from the one prepared before.
            string newToken = Guid.NewGuid().ToString("N");
            if (!Storage.Save(newToken, SessionTokenEntry))
            {
                if (!notReadyReported)
                {
                    notReadyReported = true;
                    ModLogger.Warning($"[SAVE-STORE] ModData has not loaded '{saveName}' yet; mod data cannot be read or written now.");
                }
                return false;
            }

            notReadyReported = false;
            sessionToken = newToken;
            preparedSaveName = saveName;
            LoadEntryList();
            SeamlessInteriorsMod.OnSaveStorePrepared(saveName);
            return true;
        }

        internal static bool Exists(string entryName)
        {
            if (string.IsNullOrEmpty(entryName) || !Prepare()) return false;
            return !string.IsNullOrEmpty(Storage.Load(entryName));
        }

        // The entry's text, or null when it does not exist.
        internal static string Read(string entryName)
        {
            if (string.IsNullOrEmpty(entryName) || !Prepare()) return null;
            string text = Storage.Load(entryName);
            return string.IsNullOrEmpty(text) ? null : text;
        }

        internal static bool Write(string entryName, string text)
        {
            if (string.IsNullOrEmpty(entryName) || !Prepare()) return false;

            if (!Storage.Save(text ?? string.Empty, entryName))
            {
                ModLogger.Warning($"[SAVE-STORE] '{entryName}' could not be written to ModData.");
                return false;
            }

            if (!string.IsNullOrEmpty(text) && EntryNames.Add(entryName)) SaveEntryList();
            return true;
        }

        // ModData has no delete; an empty entry counts as missing.
        internal static void Delete(string entryName)
        {
            if (Exists(entryName)) Storage.Save(string.Empty, entryName);
        }

        // Every content entry this save holds.
        internal static List<string> ListEntries()
        {
            var result = new List<string>();
            if (!Prepare()) return result;

            foreach (string entryName in EntryNames)
                if (!IsInternalEntry(entryName) && !string.IsNullOrEmpty(Storage.Load(entryName))) result.Add(entryName);
            return result;
        }

        private static void LoadEntryList()
        {
            EntryNames.Clear();
            string list = Storage.Load(EntryListEntry);
            if (string.IsNullOrEmpty(list)) return;

            foreach (string entryName in list.Split('\n'))
                if (entryName.Length > 0) EntryNames.Add(entryName);
        }

        private static void SaveEntryList()
        {
            Storage.Save(string.Join("\n", EntryNames), EntryListEntry);
        }
    }
}
