using System.Collections.Generic;

namespace SeamlessInteriors
{
    // The text form of the saved window states; free of game types.
    internal static class WindowStateText
    {
        // "name":[window,value,...] for every window with a value.
        internal static string WriteWindowValues(Dictionary<int, float> values)
        {
            if (values == null || values.Count == 0) return "";
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            var keys = new List<int>(values.Keys);
            keys.Sort();
            var parts = new List<string>();
            foreach (int window in keys) { parts.Add(window.ToString(invariant)); parts.Add(values[window].ToString("0.###", invariant)); }
            return string.Join(",", parts);
        }

        internal static void ReadWindowValues(string json, string name, Dictionary<int, float> into)
        {
            int foundIndex = json.IndexOf(name, System.StringComparison.Ordinal);
            if (foundIndex < 0) return;
            int open = json.IndexOf('[', foundIndex);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return;
            string[] parts = json.Substring(open + 1, close - open - 1).Split(',');
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            for (int index = 0; index + 1 < parts.Length; index += 2)
            {
                int window;
                float value;
                if (!int.TryParse(parts[index].Trim(), out window) || window < 0) continue;
                if (float.TryParse(parts[index + 1].Trim(), System.Globalization.NumberStyles.Float, invariant, out value)) into[window] = value;
            }
        }

        internal static float ReadJsonFloat(string json, string name, float fallback)
        {
            int foundIndex = json.IndexOf(name, System.StringComparison.Ordinal);
            int colon = foundIndex < 0 ? -1 : json.IndexOf(':', foundIndex);
            int end = colon < 0 ? -1 : json.IndexOfAny(new[] { ',', '}' }, colon);
            float value;
            if (end > colon && float.TryParse(json.Substring(colon + 1, end - colon - 1).Trim(), System.Globalization.NumberStyles.Float,
                                              System.Globalization.CultureInfo.InvariantCulture, out value)) return value;
            return fallback;
        }

        // Reads the integers of  "name":[1,2,3]  . Written by hand to match, so parsed by hand too,
        // the way the junk flag is read.
        internal static void ReadWindowList(string json, string name, bool cleaned, Dictionary<int, bool> into)
        {
            int foundIndex = json.IndexOf(name, System.StringComparison.Ordinal);
            if (foundIndex < 0) return;
            int open = json.IndexOf('[', foundIndex);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return;

            foreach (string part in json.Substring(open + 1, close - open - 1).Split(','))
            {
                int window;
                if (int.TryParse(part.Trim(), out window) && window >= 0) into[window] = cleaned;
            }
        }

        // Reads "name":[window,hour,...], the game hour each cleaned window was cleaned at; numbers use a point so the comma can separate entries.
        internal static void ReadWindowHours(string json, string name, Dictionary<int, bool> cleaned, Dictionary<int, float> into)
        {
            int foundIndex = json.IndexOf(name, System.StringComparison.Ordinal);
            if (foundIndex < 0) return;
            int open = json.IndexOf('[', foundIndex);
            int close = open < 0 ? -1 : json.IndexOf(']', open);
            if (open < 0 || close < 0) return;

            string[] parts = json.Substring(open + 1, close - open - 1).Split(',');
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            for (int index = 0; index + 1 < parts.Length; index += 2)
            {
                int window;
                float hour;
                bool isCleaned;
                if (!int.TryParse(parts[index].Trim(), out window) || window < 0) continue;
                if (!float.TryParse(parts[index + 1].Trim(), System.Globalization.NumberStyles.Float, invariant, out hour)) continue;
                if (cleaned.TryGetValue(window, out isCleaned) && isCleaned) into[window] = hour;
            }
        }

        internal static string WriteWindowHours(List<int> cleanedList, Dictionary<int, float> hours)
        {
            var parts = new List<string>();
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            if (hours != null)
                foreach (int window in cleanedList)
                {
                    float hour;
                    if (!hours.TryGetValue(window, out hour)) continue;
                    parts.Add(window.ToString(invariant));
                    parts.Add(hour.ToString("0.###", invariant));
                }
            return string.Join(",", parts);
        }
    }
}
