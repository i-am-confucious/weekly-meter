using WeeklyMeter;
using System.Text.Json;
using System.Text;

var home = Path.GetFullPath("test-data");
var now = DateTimeOffset.UtcNow;
var path = Path.Combine(home, "sessions", "2020", "01", "01");
Directory.CreateDirectory(path);
string Record(string type, object payload, int age = 20) => JsonSerializer.Serialize(new
    {timestamp=now.AddSeconds(-age),type,payload}) + "\n";
string Header(string account) => Record("session_meta", new {creator_account_id=account, padding=new string('X',10000)});
string Token(double? used, int age = 20, string limit = "codex", long reset = 111, int minutes = 10080, bool second = false)
{
    var window = new {used_percent = used, window_minutes = minutes, resets_at = reset};
    var limits = new {limit_id = limit, primary = second ? null : window, secondary = second ? window : null};
    return Record("event_msg", new { type = "token_count", rate_limits = limits }, age);
}
void Write(string name, string text) => File.WriteAllText(Path.Combine(path, "rollout-" + name + ".jsonl"),text);
Write("other", Header("B") + Token(2));
Write("bad", "broken\n" + Token(22));
Write("nested", Record("session_meta",new{nested=new{creator_account_id="A"}}) + Token(5));
Write("long", Header("A")+Token(3) + Record("response_item",new{text=new string('a',14*1024*1024)}) + Token(75,30));
Write("many", Header("A")+Token(3,700)+Token(null)+Token(1,minutes:300)+Token(1,limit:"other")+Token(0,reset:112)
      +"{\"type\":\"token_count\"\n"+Token(65,60,second:true)+Token(65,60,second:true)+Token(85,10)+Token(95,5).TrimEnd());
Write("meta",Record("session_meta",new{padding=new string('x',12000),creator_account_id="A"})+Token(49.5,80));
var result=RecentUsage.Read(home,"A",111,now.AddMinutes(-10));
Console.WriteLine(string.Join(",",result.Select(p=>p.Left)));
if(!result.Select(p=>p.Left).SequenceEqual(new double[]{50.5,35,25,15}))throw new Exception("seed data mismatch");
if(RecentUsage.Read(home,"B",111,now.AddMinutes(-10)).Single().Left!=98)throw new Exception("account filter");
if(RecentUsage.Read(home,"A",112,now.AddMinutes(-10)).Single().Left!=100)throw new Exception("reset filter");
Console.WriteLine("PASS");
