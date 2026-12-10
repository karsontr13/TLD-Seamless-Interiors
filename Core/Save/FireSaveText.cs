using System.Collections.Generic;

namespace SeamlessInteriors
{
    // Reads the burning flags of the game's saved fires; free of game types.
    internal static class FireSaveText
    {
        internal const string FIRE_REC_PAYLOAD = "\"m_SearializedFire\":\"";

        internal const string FIRE_REC_GUID = "\",\"m_Guid\":\"";

        // FireState: Off=0, Starting_*=1..5, FullBurn=6, Blownout=7. A record with no state
        // at all is a fire that was never lit - the scene template already has it that way.
        internal static bool RecordSaysBurning(string payload)
        {
            string state = SaveText.ExtractString(payload, "\"m_FireStateProxy\":\"", "\"");
            if (string.IsNullOrEmpty(state)) return false;

            return state != "Off" && state != "Blownout";
        }

        // The blob is one record after another ("m_SearializedFire":"<escaped json>","m_Guid":"<guid>") and the separator cannot occur inside the escaped payload, so pairs can be lifted out without a JSON parser.
        internal static Dictionary<string, string> ParseBurningFireRecords(string blob)
        {
            var result = new Dictionary<string, string>();

            int index = 0;
            while (true)
            {
                int start = blob.IndexOf(FIRE_REC_PAYLOAD, index, System.StringComparison.Ordinal);
                if (start < 0) break;
                start += FIRE_REC_PAYLOAD.Length;

                int end = blob.IndexOf(FIRE_REC_GUID, start, System.StringComparison.Ordinal);
                if (end < 0) break;

                int guidStart = end + FIRE_REC_GUID.Length;
                int guidEnd = blob.IndexOf('"', guidStart);
                if (guidEnd < 0) break;

                index = guidEnd + 1;

                string guid = blob.Substring(guidStart, guidEnd - guidStart);
                if (string.IsNullOrEmpty(guid)) continue;

                string payload = JsonUnescape(blob.Substring(start, end - start));
                if (!RecordSaysBurning(payload)) continue;

                result[guid] = payload;
            }

            return result;
        }

        private static string JsonUnescape(string text)
        {
            if (text.IndexOf('\\') < 0) return text;

            var builder = new System.Text.StringBuilder(text.Length);
            for (int index = 0; index < text.Length; index++)
            {
                char character = text[index];
                if (character != '\\' || index + 1 >= text.Length) { builder.Append(character); continue; }

                char next = text[++index];
                switch (next)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    default: builder.Append('\\').Append(next); break;
                }
            }
            return builder.ToString();
        }
    }
}
