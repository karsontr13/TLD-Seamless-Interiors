using System;
using System.Linq;
using SeamlessInteriors;

int failures = 0;
int checks = 0;

void Expect<TValue>(string what, TValue expected, TValue actual)
{
    checks++;
    if (Equals(expected, actual)) return;
    failures++;
    Console.WriteLine($"FAIL {what}: expected <{expected}>, got <{actual}>");
}

string Elements(string json) => string.Join(" | ", SaveText.SplitJsonArray(json));

foreach (string payload in new[] { "", "plain", "a \"quoted\" word", "back\\slash", "two\nlines\r\n", "{\"m_Name\":\"x\\\\y\"}", "ends with backslash\\" })
    Expect($"escape round trip of {payload}", payload, SaveText.UnescapeJson(SaveText.EscapeJson(payload)));

Expect("escaped quote", "say \\\"hi\\\"", SaveText.EscapeJson("say \"hi\""));
Expect("unknown escape is kept", "a\\tb", SaveText.UnescapeJson("a\\tb"));

Expect("closing quote", 3, SaveText.FindClosingQuote("abc\",", 0));
Expect("closing quote skips an escaped quote", 4, SaveText.FindClosingQuote("a\\\"b\"", 0));
Expect("closing quote after an escaped backslash", 3, SaveText.FindClosingQuote("a\\\\\"", 0));
Expect("no closing quote", -1, SaveText.FindClosingQuote("abc", 0));

Expect("empty text", "", Elements(""));
Expect("empty array", "", Elements("[ ]"));
Expect("two objects", "{\"a\":1} | {\"b\":[2,3]}", Elements("[{\"a\":1}, {\"b\":[2,3]}]"));
Expect("brackets and commas inside strings", "{\"d\":\"],{\\\"x\"} | {}", Elements("[{\"d\":\"],{\\\"x\"},{}]"));
Expect("bare values", "1 | \"two\" | true", Elements("[1, \"two\", true]"));
Expect("element count", 3, SaveText.SplitJsonArray("[\n{},\n{},\n{}\n]").Count);

Expect("extract string", "abc", SaveText.ExtractString("{\"g\":\"abc\",\"d\":1}", "\"g\":\"", "\""));
Expect("extract missing string", null, SaveText.ExtractString("{}", "\"g\":\"", "\""));

Expect("extract number", -12.5f, SaveText.ExtractFloat("\"px\":-12.5,", "\"px\":"));
Expect("extract exponent number", 1E-07f, SaveText.ExtractFloat("\"px\":1E-07}", "\"px\":"));
Expect("extract missing number", 0f, SaveText.ExtractFloat("{}", "\"px\":"));

Expect("clone suffix", "GEAR_Stick", SaveText.CleanGearName("GEAR_Stick(Clone)"));
Expect("clone and number suffix", "GEAR_Stick", SaveText.CleanGearPrefabName("GEAR_Stick (2)(Clone)"));
Expect("name without suffix", "GEAR_Stick", SaveText.CleanGearPrefabName("GEAR_Stick"));

Console.WriteLine($"{checks - failures} of {checks} checks passed");
return failures == 0 ? 0 : 1;
