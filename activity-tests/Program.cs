using WeeklyMeter;
var path = Path.GetFullPath("a b # 模型");
void Assert(bool value, string reason)
{
    if (!value) throw new Exception(reason);
}
var turns = Activity.Read(path, "A");
Assert(turns.Count == 2, "only current account including its agent");
var a = turns[0];
Assert(a is { Title: "Read slowly", Kind: "Agent", ParentTitle: "My chat", Model: "gpt", LastItem: "reasoning" }, "metadata");
Assert(turns[1] is {Title: "My chat", Kind: "Chat"}, "chat");
Assert(Activity.Read(path, "B").Count == 1, "second account isolation");
Assert(Activity.Read(path, null).Count == 0, "unverified account");
Assert(Activity.Read(path, " ").Count == 0, "blank account");
Assert(Activity.Read(path, "A' or 1=1").Count == 0, "SQL parameter binding");
try { Activity.Read(path + "-missing", "A"); throw new Exception("Should have failed"); }
catch (FileNotFoundException) {}
Console.WriteLine("PASS");
