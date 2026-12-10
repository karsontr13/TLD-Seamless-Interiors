using System;
using System.Collections.Generic;

namespace SeamlessInteriors
{
    // Per-save mod data: one-time preparation per loaded save, and a list of the entries written.
    internal sealed class SaveStore : ISaveStore
    {
        // Internal entries; never mod content.
        private const string SessionTokenEntry = "session_token";
        private const string EntryListEntry = "entry_list";

        private readonly ISaveEntryStorage storage;
        private readonly Func<string> readCurrentSaveName;
        private readonly Action<string> onSavePrepared;
        private readonly Action<string> reportWarning;
        private readonly HashSet<string> entryNames = new HashSet<string>();

        private string preparedSaveName;
        private bool notReadyReported;

        internal SaveStore(ISaveEntryStorage storage, Func<string> readCurrentSaveName, Action<string> onSavePrepared, Action<string> reportWarning)
        {
            this.storage = storage;
            this.readCurrentSaveName = readCurrentSaveName;
            this.onSavePrepared = onSavePrepared;
            this.reportWarning = reportWarning;
        }

        private static bool IsInternalEntry(string entryName)
        {
            return entryName == SessionTokenEntry || entryName == EntryListEntry;
        }

        public string SessionToken { get; private set; }

        public bool Prepare()
        {
            string saveName = readCurrentSaveName();
            if (string.IsNullOrEmpty(saveName)) return false;

            if (saveName == preparedSaveName && SessionToken != null && storage.Load(SessionTokenEntry) == SessionToken)
                return true;

            // A fresh token tells a reloaded storage cache apart from the one prepared before.
            string newToken = Guid.NewGuid().ToString("N");
            if (!storage.Save(newToken, SessionTokenEntry))
            {
                if (!notReadyReported)
                {
                    notReadyReported = true;
                    reportWarning($"[SAVE-STORE] ModData has not loaded '{saveName}' yet; mod data cannot be read or written now.");
                }
                return false;
            }

            notReadyReported = false;
            SessionToken = newToken;
            preparedSaveName = saveName;
            LoadEntryList();
            onSavePrepared(saveName);
            return true;
        }

        public bool Exists(string entryName)
        {
            if (string.IsNullOrEmpty(entryName) || !Prepare()) return false;
            return !string.IsNullOrEmpty(storage.Load(entryName));
        }

        public string Read(string entryName)
        {
            if (string.IsNullOrEmpty(entryName) || !Prepare()) return null;
            string text = storage.Load(entryName);
            return string.IsNullOrEmpty(text) ? null : text;
        }

        public bool Write(string entryName, string text)
        {
            if (string.IsNullOrEmpty(entryName) || !Prepare()) return false;

            if (!storage.Save(text ?? string.Empty, entryName))
            {
                reportWarning($"[SAVE-STORE] '{entryName}' could not be written to ModData.");
                return false;
            }

            if (!string.IsNullOrEmpty(text) && entryNames.Add(entryName)) SaveEntryList();
            return true;
        }

        // The storage has no delete; an empty entry counts as missing.
        public void Delete(string entryName)
        {
            if (Exists(entryName)) storage.Save(string.Empty, entryName);
        }

        public List<string> ListEntries()
        {
            var result = new List<string>();
            if (!Prepare()) return result;

            foreach (string entryName in entryNames)
                if (!IsInternalEntry(entryName) && !string.IsNullOrEmpty(storage.Load(entryName))) result.Add(entryName);
            return result;
        }

        private void LoadEntryList()
        {
            entryNames.Clear();
            string list = storage.Load(EntryListEntry);
            if (string.IsNullOrEmpty(list)) return;

            foreach (string entryName in list.Split('\n'))
                if (entryName.Length > 0) entryNames.Add(entryName);
        }

        private void SaveEntryList()
        {
            storage.Save(string.Join("\n", entryNames), EntryListEntry);
        }
    }
}
