using System;

namespace SeamlessInteriors
{
    // Names, keys and hashes the saves depend on; free of game types.
    internal static class SaveNames
    {
        // Per save: "seen|ticks", "X|id|key" exported, "R|id|key" to re-import; kept as a file because it is written after the game's disk save.
        internal const string VanillaStateFileSuffix = "_vanilla_state.txt";

        // FNV-1a. NOT string.GetHashCode: .NET randomises that per process, which is the
        // one property a seed meant to survive a restart must not have.
        internal static int StableHash(string text)
        {
            unchecked
            {
                uint hash = 2166136261u;
                for (int index = 0; index < text.Length; index++)
                {
                    hash ^= text[index];
                    hash *= 16777619u;
                }
                return (int)hash;
            }
        }

        // A slot name is a type prefix followed by the game id ("sandbox29", "story4"); nothing else is offered to the game as a save name.
        internal static bool LooksLikeSlotName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 32) return false;

            int index = 0;
            while (index < name.Length && char.IsLetter(name[index])) index++;

            if (index == 0) return false;            // no prefix
            if (index == name.Length) return false;  // no id

            for (int innerIndex = index; innerIndex < name.Length; innerIndex++)
                if (!char.IsDigit(name[innerIndex])) return false;

            return true;
        }

        // A tag is the "N" form of a Guid - 32 hex characters, nothing else - so anything
        // else that happens to come back from the slot is not mistaken for one.
        internal static bool IsPlainTag(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length != 32) return false;
            foreach (char character in text)
            {
                bool hex = (character >= '0' && character <= '9') || (character >= 'a' && character <= 'f') || (character >= 'A' && character <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        // Building data files; uninstall records, exports and backups stay where they are.
        internal static bool IsImportableLegacyFile(string fileName)
        {
            if (IsStagedLegacyFile(fileName)) return false;
            if (fileName.EndsWith(VanillaStateFileSuffix, StringComparison.OrdinalIgnoreCase)) return false;
            if (fileName.EndsWith("_vanilla_export.json", StringComparison.OrdinalIgnoreCase)) return false;
            if (fileName.EndsWith("_before_export.json", StringComparison.OrdinalIgnoreCase)) return false;
            if (fileName.Contains(".okunamadi_") || fileName.Contains(".unreadable_") || fileName.Contains(".before_reinstall_")) return false;
            return true;
        }

        // Files the old version wrote before a disk save; never part of the save.
        internal static bool IsStagedLegacyFile(string fileName)
        {
            return fileName.EndsWith(".pending", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
        }
    }
}
