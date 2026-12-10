namespace SeamlessInteriors
{
    // Where the save store keeps its text entries.
    internal interface ISaveEntryStorage
    {
        // The entry's text, or null when there is none.
        string Load(string entryName);

        // False when the storage cannot take data yet.
        bool Save(string text, string entryName);
    }
}
