using System;
using System.Collections.Generic;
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

// Save store: preparation, entry list and failure cases against an in-memory storage.
var storage = new MemorySaveEntryStorage();
string saveName = null;
var preparedSaves = new List<string>();
var warnings = new List<string>();
ISaveStore NewStore() => new SaveStore(storage, () => saveName, preparedSaves.Add, warnings.Add);
ISaveStore store = NewStore();

Expect("no save loaded", false, store.Prepare());
Expect("nothing written without a save", false, store.Write("gear", "x"));

saveName = "sandbox1";
storage.IsReady = false;
Expect("storage not ready", false, store.Prepare());
Expect("storage still not ready", false, store.Write("gear", "x"));
Expect("not ready is warned once", 1, warnings.Count);

storage.IsReady = true;
Expect("prepare", true, store.Prepare());
Expect("prepare again", true, store.Prepare());
Expect("prepared callback runs once", "sandbox1", string.Join(",", preparedSaves));

Expect("missing entry", false, store.Exists("gear"));
Expect("missing entry text", null, store.Read("gear"));
Expect("write", true, store.Write("gear", "[1]"));
Expect("read back", "[1]", store.Read("gear"));
store.Write("fires", "[2]");
store.Write("empty", "");
Expect("only written content is listed", "fires,gear", string.Join(",", store.ListEntries().OrderBy(name => name)));

store.Delete("fires");
Expect("deleted entry is missing", false, store.Exists("fires"));
Expect("deleted entry is not listed", "gear", string.Join(",", store.ListEntries()));

Expect("a new session lists the saved entries", "gear", string.Join(",", NewStore().ListEntries()));

string firstToken = store.SessionToken;
storage.Clear();
Expect("reloaded storage is prepared again", true, store.Prepare());
Expect("with a new token", false, firstToken == store.SessionToken);
Expect("and forgets the old entry list", 0, store.ListEntries().Count);

preparedSaves.Clear();
saveName = "sandbox2";
store.Prepare();
Expect("another save is prepared", "sandbox2", string.Join(",", preparedSaves));

// Frame budget, driven by a hand-set clock.
int frameNumber = 1;
float seconds = 10f;
var budget = new FrameBudget(() => frameNumber, () => seconds);
Expect("first call of a frame never stops the loop", false, budget.Exceeded(2f));
seconds = 10.001f;
Expect("inside the budget", false, budget.Exceeded(2f));
seconds = 10.003f;
Expect("over the budget", true, budget.Exceeded(2f));
Expect("a larger budget is not used up", false, budget.Exceeded(5f));
frameNumber = 2;
Expect("a new frame starts again", false, budget.Exceeded(2f));
seconds = 10.02f;
budget.Reset();
Expect("after a reset the next call starts again", false, budget.Exceeded(2f));
Expect("default budget is measured from that call", false, budget.Exceeded());

// The built-in snow patch must stay a consistent mesh.
int vertexCount = WindowDriftMesh.DRIFT_PATCH_VERTICES.Length / 3;
Expect("three numbers a vertex", 0, WindowDriftMesh.DRIFT_PATCH_VERTICES.Length % 3);
Expect("one normal a vertex", vertexCount * 3, WindowDriftMesh.DRIFT_PATCH_NORMALS.Length);
Expect("one texture coordinate a vertex", vertexCount * 2, WindowDriftMesh.DRIFT_PATCH_TEXTURE_COORDINATES.Length);
Expect("three corners a triangle", 0, WindowDriftMesh.DRIFT_PATCH_TRIANGLES.Length % 3);
Expect("triangles use existing vertices", true, WindowDriftMesh.DRIFT_PATCH_TRIANGLES.All(corner => corner >= 0 && corner < vertexCount));

Console.WriteLine($"{checks - failures} of {checks} checks passed");
return failures == 0 ? 0 : 1;
