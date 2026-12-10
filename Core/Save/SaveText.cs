using System.Collections.Generic;

namespace SeamlessInteriors
{
    // Plain text work on the mod's save entries; free of game types, so the tests can run it.
    internal static class SaveText
    {
        internal static string CleanGearName(string objectName)
        {
            return objectName.Replace("(Clone)", "").Trim();
        }

        // The serialized payloads are stored as JSON strings, so they have to be escaped.
        internal static string EscapeJson(string text)
        {
            return text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
        }

        internal static string UnescapeJson(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            var builder = new System.Text.StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (character != '\\' || index + 1 >= text.Length)
                {
                    builder.Append(character);
                    continue;
                }

                char next = text[++index];
                switch (next)
                {
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    // EscapeJson produces no other escapes; anything unexpected is kept
                    // verbatim so no data is lost.
                    default: builder.Append('\\').Append(next); break;
                }
            }
            return builder.ToString();
        }

        // Finds the closing quote, skipping escaped quotes (an odd number of preceding
        // backslashes means the quote itself is escaped).
        internal static int FindClosingQuote(string text, int start)
        {
            int index = start;
            while (index < text.Length)
            {
                index = text.IndexOf('"', index);
                if (index < 0) return -1;

                int backslashes = 0;
                int backslashIndex = index - 1;
                while (backslashIndex >= start && text[backslashIndex] == '\\') { backslashes++; backslashIndex--; }

                if (backslashes % 2 == 0) return index;
                index++;
            }
            return -1;
        }

        // Splits a top-level JSON array into element strings without deserializing, aware of quotes and escapes.
        internal static List<string> SplitJsonArray(string json)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(json)) return result;

            int index = json.IndexOf('[');
            if (index < 0) return result;
            index++;

            int depth = 0;
            bool inString = false;
            int elementStart = -1;

            for (; index < json.Length; index++)
            {
                char character = json[index];

                if (inString)
                {
                    if (character == '\\') { index++; continue; }
                    if (character == '"') inString = false;
                    continue;
                }

                if (character == '"')
                {
                    inString = true;
                    if (depth == 0 && elementStart < 0) elementStart = index;
                    continue;
                }

                if (character == '{' || character == '[')
                {
                    if (depth == 0 && elementStart < 0) elementStart = index;
                    depth++;
                    continue;
                }

                if (character == '}' || character == ']')
                {
                    if (depth == 0)
                    {
                        // The closing bracket of the outer array.
                        if (elementStart >= 0) AddTrimmed(result, json, elementStart, index - elementStart);
                        return result;
                    }

                    depth--;
                    if (depth == 0 && elementStart >= 0)
                    {
                        AddTrimmed(result, json, elementStart, index - elementStart + 1);
                        elementStart = -1;
                    }
                    continue;
                }

                if (character == ',')
                {
                    if (depth == 0 && elementStart >= 0)
                    {
                        AddTrimmed(result, json, elementStart, index - elementStart);
                        elementStart = -1;
                    }
                    continue;
                }

                if (depth == 0 && elementStart < 0 && !char.IsWhiteSpace(character)) elementStart = index;
            }

            if (elementStart >= 0) AddTrimmed(result, json, elementStart, json.Length - elementStart);
            return result;
        }

        internal static string ExtractString(string source, string prefix, string suffix)
        {
            int index = source.IndexOf(prefix);
            if (index < 0) return null;
            index += prefix.Length;
            int innerIndex = source.IndexOf(suffix, index);
            if (innerIndex < 0) return source.Substring(index).Trim();
            return source.Substring(index, innerIndex - index).Trim();
        }

        // Reads the number following prefix, accepting exponent notation (the ":R" format
        // can produce values like 1E-07).
        internal static float ExtractFloat(string source, string prefix)
        {
            int index = source.IndexOf(prefix);
            if (index < 0) return 0f;
            index += prefix.Length;
            int innerIndex = index;
            while (innerIndex < source.Length && (char.IsDigit(source[innerIndex]) || source[innerIndex] == '.' || source[innerIndex] == '-' || source[innerIndex] == 'E' || source[innerIndex] == 'e' || source[innerIndex] == '+'))
                innerIndex++;
            string numberText = source.Substring(index, innerIndex - index);
            if (float.TryParse(numberText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float result))
                return result;
            return 0f;
        }

        // Strips "(Clone)" and any " (2)" suffix to get the Addressables key.
        internal static string CleanGearPrefabName(string objectName)
        {
            string cleanName = objectName.Replace("(Clone)", "").Trim();
            int parenthesisIndex = cleanName.LastIndexOf(" (");
            if (parenthesisIndex > 0 && cleanName.EndsWith(")"))
                cleanName = cleanName.Substring(0, parenthesisIndex).Trim();
            return cleanName;
        }

        private static void AddTrimmed(List<string> target, string source, int start, int length)
        {
            if (length <= 0) return;
            string trimmed = source.Substring(start, length).Trim();
            if (trimmed.Length > 0) target.Add(trimmed);
        }
    }
}
