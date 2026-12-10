using System.Globalization;

namespace SeamlessInteriors
{
    // Edits single fields of the game's saved JSON in place; free of game types.
    internal static class VanillaSaveText
    {
        // The [..] value of a top-level array field, brackets included.
        internal static string ExtractJsonArrayOf(string json, string field)
        {
            int start = FindTopField(json, field);
            if (start < 0 || start >= json.Length || json[start] != '[') return "[]";
            int depth = 0;
            bool inString = false;
            for (int index = start; index < json.Length; index++)
            {
                char character = json[index];
                if (inString) { if (character == '\\') index++; else if (character == '"') inString = false; continue; }
                if (character == '"') inString = true;
                else if (character == '[') depth++;
                else if (character == ']' && --depth == 0) return json.Substring(start, index - start + 1);
            }
            return "[]";
        }

        // Index of `"field":` at the object's own level. Nested payloads are escaped
        // strings, so their keys read \"field\" and never match.
        internal static int FindTopField(string json, string field)
        {
            string marker = "\"" + field + "\":";
            int index = json.IndexOf(marker, System.StringComparison.Ordinal);
            while (index > 0 && json[index - 1] == '\\')
                index = json.IndexOf(marker, index + marker.Length, System.StringComparison.Ordinal);
            return index < 0 ? -1 : index + marker.Length;
        }

        internal static float[] ReadTopNumbers(string json, string field)
        {
            int start = FindTopField(json, field);
            if (start < 0 || start >= json.Length || json[start] != '[') return null;
            int end = json.IndexOf(']', start);
            if (end < 0) return null;
            var parts = json.Substring(start + 1, end - start - 1).Split(',');
            var result = new float[parts.Length];
            for (int index = 0; index < parts.Length; index++)
                if (!float.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out result[index])) return null;
            return result;
        }
    }
}
