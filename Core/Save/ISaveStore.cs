using System.Collections.Generic;

namespace SeamlessInteriors
{
    // The mod's data for the save that is loaded.
    internal interface ISaveStore
    {
        // The token this session wrote. An entry holding it was written in this session.
        string SessionToken { get; }

        // True when the current save's data is loaded. Runs the one-time preparation per loaded save.
        bool Prepare();

        bool Exists(string entryName);

        // The entry's text, or null when it does not exist.
        string Read(string entryName);

        bool Write(string entryName, string text);

        void Delete(string entryName);

        // Every content entry this save holds.
        List<string> ListEntries();
    }
}
