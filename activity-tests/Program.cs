using WeeklyMeter;
using System.Text.Json;

var path = Path.GetFullPath("a b # 模型");
void Assert(bool value, string reason)
{
    if (!value) throw new Exception(reason);
}
var now = DateTimeOffset.UtcNow;
var folder = Directory.CreateDirectory(Path.Combine(path, "sessions"));
var file = Path.Combine(folder.FullName, "rollout-b.jsonl");
string Line(int secondsAgo, object payload, string type = "event_msg") =>
    JsonSerializer.Serialize(new {timestamp=now.AddSeconds(-secondsAgo),ordinal=42,type,payload}) + "\n";
string Start(string id, int age = 90) => Line(age,new {type="task_started",turn_attribution=new {source="user"},turn_id=id});
string Context(string id, int age = 80) => Line(age,new {turn_id=id,cwd="."},"turn_context");
string Token(int age,long total,long input=100,long cached=40,long output=5,string? id=null) =>
    Line(age,new {type="token_count",turn_id=id,info=new {
        total_token_usage=new {total_tokens=total},
        last_token_usage=new {input_tokens=input,cached_input_tokens=cached,output_tokens=output,reasoning_output_tokens=1}
    }});
File.WriteAllText(file,Start("T")+Context("T")+Token(5,105));
var turns = Activity.Read(path, "A");
Assert(turns.Count == 2, "only current account including its agent");
var a = turns[0];
Assert(a is { Title: "Read slowly", Kind: "Agent", ParentTitle: "My chat", Model: "gpt", LastItem: "reasoning" }, "metadata");
Assert(a is {TurnId:"T",Tokens:{Input:100,Cached:40,Output:5,Fresh:65}}, "agent rollout and real turn ID");
Assert(turns[1] is {Title: "My chat", Kind: "Chat",Tokens:null}, "chat with missing rollout");
Assert(Activity.Read(path, "B").Single() is {Id:"d",Tokens:null,Reported:null}, "second account and rollout isolation");
Assert(Activity.Read(path, null).Count == 0, "unverified account");
Assert(Activity.Read(path, " ").Count == 0, "blank account");
Assert(Activity.Read(path, "A' or 1=1").Count == 0, "SQL parameter binding");
Assert(Activity.CountActive(path, "A") == turns.Count, "chat and agent counted, archived, stale and superseded agents excluded");
Assert(Activity.CountActive(path, "B") == 1, "ordinary chat counted");
Assert(Activity.CountActive(path, null) == 0 && Activity.CountActive(path, " ") == 0, "no count without account");
Assert(Activity.CountActive(path, "A' or 1=1") == 0, "activity count account parameter binding");
var mixed = Activity.Read(path,"C");
var agents = mixed.Where(t=>t.Kind=="Agent").Select(t=>t.Id).ToHashSet();
Assert(agents.SetEquals(["named","anonymous","fallback"]), "nickname fallback and explicit source classifications");
Assert(mixed.Count == 7 && mixed.Count(t=>t.Kind=="Task") == 2 && mixed.Count(t=>t.Kind=="Review") == 1
    && mixed.Count(t=>t.Kind=="Chat") == 1, "tasks, automation, reviews, chats and agents, excluding completed turns");
Assert(Activity.CountActive(path, "C") == mixed.Count, "compact count matches all panel activity");
Assert(Activity.CountActive(Path.Combine(path,"counts-only"), "A") == 1, "no names, sources, item types or rollout data required");
Assert(Activity.Read(path,"A",false).SequenceEqual(turns.Select(turn=>turn with {Title="",ParentTitle=null})),
    "compact sample preserves all timing, token and identity data except names");
Assert(Activity.Read(path,"C",false).SequenceEqual(mixed.Select(turn=>turn with {Title="",ParentTitle=null})),
    "compact sample matches the full panel for every activity kind");
var smart = Path.Combine(path,"smart");
var sessions = Directory.CreateDirectory(Path.Combine(smart,"sessions"));
File.WriteAllText(Path.Combine(sessions.FullName,"rollout-live.jsonl"),Start("T")+Token(2,105));
Assert(Activity.Read(smart,"A",includeNames:false).Single() is
    {Id:"live",Title:"",ParentTitle:null,Kind:"Agent",TurnId:"T",LastItem:"reasoning",Model:"gpt",Tokens.Fresh:65},
    "compact sample works without name, path and parent columns");
Assert(Activity.Read(smart,"B",false).Count==0 && Activity.Read(smart,null,false).Count==0,
    "compact sample still requires a matching account");
var past = Activity.Completed(smart,"A");
Assert(past.SequenceEqual(new CompletedTurn[] {
    new("chat","Chat","gpt",TimeSpan.FromSeconds(90)),
    new("agent","Agent","gpt",TimeSpan.FromMilliseconds(350)),
    new("task","Task","gpt",TimeSpan.FromSeconds(10)),
    new("review","Review","",TimeSpan.FromSeconds(5)),
    new("space","Chat","gpt",TimeSpan.FromSeconds(20)),
    new("legacy","Agent","gpt",TimeSpan.FromSeconds(30)),
    new("chat","Chat","gpt",TimeSpan.FromSeconds(20)),
}),"history uses newest valid completed wall durations with millisecond fallback and matching kinds");
Assert(Activity.Completed(smart,"B").Single().ThreadId=="other","completed account filter");
Assert(Activity.Completed(smart,null).Count==0 && Activity.Completed(smart," ").Count==0 &&
    Activity.Completed(smart,"A' or 1=1").Count==0,"history requires a verified account and bound parameters");
Assert(Activity.Completed(path,"A").Count==0 && Activity.Completed(path+"-missing","A").Count==0,
    "missing duration schema and absent history are optional");
var bulk = Activity.Completed(smart,"D");
Assert(bulk.Count==3000 && bulk[0].Duration.TotalSeconds==1 && bulk[^1].Duration.TotalSeconds==3000,
    "history capped at newest 3000 matching turns");
try { Activity.CountActive(path + "-missing", "A"); throw new Exception("Missing activity data should be unavailable"); }
catch (FileNotFoundException) {}
try { Activity.Read(path + "-missing", "A"); throw new Exception("Should have failed"); }
catch (FileNotFoundException) {}

var local = a with {Started=now.AddSeconds(-90), Reported=null, Tokens=null};
LocalTurn Sample(string text)
{
    File.WriteAllText(file,text);
    return Activity.WithUsage(path,file,local,now);
}
var repeated = Sample(Start("T")+Token(40,105)+Token(20,210)+Token(15,210)+Token(4,105));
Assert(repeated.Tokens is {Input:200,Cached:80,Output:10,Fresh:130} && repeated.Reported==now.AddSeconds(-20),
    "identical calls with different cumulative counters, ignore repeated totals and preserve true timestamp");
var quiet = Sample(Start("T")+Token(80,105)+Token(5,105));
Assert(quiet.Tokens is {Fresh:0,Input:0} && quiet.Reported==now.AddSeconds(-80),"old usage echoed inside minute");
Assert(Sample(Start("T")+Token(61,105)+Token(60,210)+Token(-5,315)) is {Tokens.Fresh:65},
    "last minute only, excluding future events");
Assert(Sample(Token(100,105)+Token(20,210)) is {Tokens.Fresh:65},"timestamp fallback without markers");
Assert(Sample(Start("previous")+Token(30,105)+Start("T",30)+Token(29,105)+Token(18,210)+Token(6,315,id:"other"))
    is {Tokens.Fresh:65},"adjacent turns, duplicated previous report and explicit wrong turn");
Assert(Sample(Context("previous")+Token(45,105)+Context("T",38)+Token(30,210)+Context("T",25)+Token(20,315)+Context("next",15)+Token(10,420))
    is {Tokens.Fresh:130},"context boundaries and repeated context within a turn");
Assert(Sample(Context("other")+Token(30,105)) is {Tokens:null,Reported:null},"only another turn");
Assert(Sample(Start("T")+Line(10,new { type="token_count", info=(object?)null })) is { Tokens.Fresh:0, Reported:null },
    "quota-only notification with confirmed quiet turn");
Assert(Sample(Start("T")+Token(20,50,input:50,cached:25,output:0)) is {Tokens.Fresh:25},"input-only usage");
Assert(Sample(Start("T")+Line(10,new {type="token_count",info=new {last_token_usage=new {input_tokens=10}}}))
    is {Tokens:null},"missing output counts are unknown");
Assert(Sample(Line(30,new {turn_id="other",type="task_started"})+Token(20,105)) is {Tokens:null},"marker field order");
var simple = Line(30,new {type="token_count",info=new {last_token_usage=new {input_tokens=10,cached_input_tokens=2,output_tokens=3}}});
Assert(Sample(simple+simple) is {Tokens.Fresh:11},"same event repeated with no cumulative counter");
Assert(Sample(Token(30,105,cached:101)) is {Tokens:null,Reported:not null},"invalid cached subset");
Assert(Sample(Line(10,new {type="token_count",info=new {last_token_usage=new {output_tokens=7}}}))
    is {Tokens:null,Reported:not null},"older output-only reports still provide a timestamp");
Assert(Sample("broken\n"+Token(10,105)+Token(5,210)[..^5]+"\n"+Token(2,315).TrimEnd())
    is {Tokens.Fresh:65},"malformed and unfinished records");
Assert(Sample(Line(4,new {type="token_count",info=new {last_token_usage=new {output_tokens=5}}},"response_item"))
    is {Tokens:null,Reported:null},"ignore non-event payloads");
Assert(Sample("malformed\n") is {Tokens:null,Reported:null},"unreadable rollout");
var busy=Line(15,new {type="message",text=new string('a',600*1024)},"response_item");
Assert(Sample(Token(50,105)+busy+Token(5,210)) is {Tokens.Fresh:130},"expands a partial minute for busy turns");
var oversized=Line(80,new {type="message",text=new string('a',4200*1024)},"response_item");
Assert(Sample(oversized+Token(2,105)) is {Tokens:null,Reported:not null},"partial minute coverage");
Assert(Sample(oversized+Token(65,105)+Token(10,210)) is {Tokens.Fresh:65},"bounded tail with full minute coverage");
Assert(Sample(oversized+Start("T",30)+Token(5,105)) is {Tokens.Fresh:65},"young turn entirely in tail");
Assert(Activity.WithUsage(path,Path.Combine(path,"rollout-b.jsonl"),local,now).Tokens==null,"outside sessions");

foreach (var (start, end) in new[] { (0, 1), (1, 0), (9, 10), (10, 9), (2, 6), (12, 3),
                                   (0, int.MaxValue), (int.MaxValue, 0) })
{
    var motion = new BadgeMotion(start, end);
    string label = $"badge {start} to {end}";
    Assert(motion.Rising == (end > start) && motion.Drops == Math.Min(5, Math.Abs(end - start)), label + " batching");
    Assert(motion.Duration is > 0 and < 2 && motion.CountAt(0) == start, label + " start");
    // A delayed frame can jump straight to the final contact without replaying earlier frames.
    Assert(motion.CountAt(motion.Contact(motion.Drops - 1)) == end, label + " skipped frames");
    int previous = start;
    for (int i = 0; i < motion.Drops; i++)
    {
        double contact = motion.Contact(i);
        Assert(contact > (i == 0 ? 0 : motion.Contact(i - 1)) && contact < motion.Duration, label + " timing");
        Assert(motion.CountAt(Math.BitDecrement(contact)) == previous, label + " before contact");
        int next = motion.CountAt(contact);
        Assert(motion.Rising ? next > previous && next <= end : next < previous && next >= end, label + " step");
        Assert(motion.ScaleAt(contact) is > 0 and < double.PositiveInfinity, label + " scale");
        previous = next;
    }
    Assert(motion.CountAt(motion.Duration + 1) == end && motion.ScaleAt(motion.Duration) == 1, label + " settled");
}
// Test the same embedded sample and mixing code without opening an audio device.
var merge = BalloonPop.MergeSample;
var split = BalloonPop.SplitSample;
var rub = BalloonPop.RenderRub(110, 0);
for (int i = 0; i < BalloonPop.RubCount; i++)
{
    var brush = BalloonPop.RenderRub(28, i);
    var bump = BalloonPop.RenderRub(175, i);
    Assert(brush.Max() < bump.Max() && bump.Max() < 2500 && bump[^1] == 0, "natural contact levels");
    Assert(BalloonPop.NextRub(i) != i, "avoid immediate repeats");
    for (int j = 0; j < i; j++)
        Assert(!brush.SequenceEqual(BalloonPop.RenderRub(28, j)), "distinct rustles");
}
Assert(split.Length is > 16000 and < 23000 && rub.Length == 16320, "short stretch and rub");
foreach (var cue in new[] { merge, split, rub, BalloonPop.Render(1, 0) })
{
    var pcm = cue.ToArray();
    int Peak() => pcm.Max(v => Math.Abs((int)v));
    int peak = Peak();
    Assert(cue[^1] == 0 && peak is > 800 and <= 9200, "tapered cue");
    BalloonPop.Scale(pcm, 70);
    Assert(pcm.SequenceEqual(cue), "default level");
    BalloonPop.Scale(pcm, 100);
    Assert(Peak() > peak && Peak() < 32767, "boost without clipping");
    BalloonPop.Scale(pcm, 25);
    Assert(Peak() > 0 && Peak() < peak, "quiet playback");
    BalloonPop.Scale(pcm, 0);
    Assert(Peak() == 0, "silent at zero");
}
var leaving = new BadgeMotion(10, 1);
for (int i = 0; i < leaving.Drops; i++)
    Assert(leaving.SplitCue(i) > 0 && leaving.SplitCue(i) < leaving.Contact(i) &&
           leaving.SplitCue(i) + split.Length / 48000d > leaving.Contact(i), "stretch spans release");
Assert(merge.Length is > 4800 and < 11000 && merge[^1] == 0, "short, tapered merge sound");
Assert(merge.Take(960).Max(v => Math.Abs((int)v)) is > 1000 and < 4000, "quiet, prompt merge onset");
Assert(merge.Max(v => Math.Abs((int)v)) < BalloonPop.Render(1, 0).Max(v => Math.Abs((int)v)) / 2,
    "merge softer than pop");
Assert(new BadgeMotion(2,3).Contact(0) == BadgeMotion.MergeAt &&
       new BadgeMotion(2,1).Contact(0) == BadgeMotion.SplitAt, "contact and count share a clock");
Assert(!BalloonPop.Render(1, 0).SequenceEqual(BalloonPop.Render(1, 1)), "pop pitch varies");
foreach (int hits in new[] { 1, 2, 5, 24 })
{
    var pcm = BalloonPop.Render(hits, 0);
    Assert(BalloonPop.Spacing(hits) * (hits - 1) <= .121, "bounded sweep duration");
    Assert(pcm.Length < 12000 && pcm[^1] == 0, "pop ends quietly within 250 ms");
    Assert(pcm.Max(v => Math.Abs((int)v)) is > 6000 and <= 9200, "consistent pop level");
    Assert(pcm.Take(720).Any(v => Math.Abs((int)v) > 4000), "pop heard within 15 ms");
}
Console.WriteLine("PASS");
