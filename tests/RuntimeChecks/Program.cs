using Rlyeh.Localizer.Core;
using System.Diagnostics;
using System.Text.Json;

// Windows only. The worker runs for the process lifetime. Each child gets
// a scratch copy, never the installed cache or the user's engine settings.
if (args.Length == 1)
{
    var plugin = Path.GetFullPath(args[0]);
    long before = GC.GetTotalMemory(true);
    var timer = Stopwatch.StartNew();
    var catalog = ImageCatalog.Load(Path.Combine(plugin,"images"));
    long elapsed = timer.ElapsedMilliseconds;
    long retained = GC.GetTotalMemory(true) - before;
    Console.WriteLine($"Image catalog {catalog.Count}, {retained} retained bytes, {elapsed} ms");
    Check(catalog.Count > 0 && retained < 16*1024*1024, "index only");
    using var temp = new Scratch();
    foreach (string name in new[]{"hdTransEngine.dll","hdtrans-data/dicts.hdsnap","hdtrans-data/user/names.txt","hdtrans-data/user/userdict.txt","hdtrans-data/user/hdtrans.config.yaml"})
    {
        string dest = Path.Combine(temp.Root,"native",name);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(Path.Combine(plugin,"native",name),dest);
    }
    Directory.CreateDirectory(Path.Combine(temp.Root,"glossary"));
    foreach (var file in Directory.EnumerateFiles(Path.Combine(plugin,"glossary")))
        File.Copy(file,Path.Combine(temp.Root,"glossary",Path.GetFileName(file)));
    foreach (string scenario in new[]{"cold","malformed","locked","readonly","load","catalog","manifest","exact","fallback","conflict","diagnosis","metadata","watch","extra","failure"})
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};
        if (Path.GetFileNameWithoutExtension(start.FileName)=="dotnet")
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add(temp.Root);
        start.ArgumentList.Add(scenario);
        using var child = Process.Start(start)!;
        if (!child.WaitForExit(30000)) { child.Kill(); throw new TimeoutException(scenario); }
        Check(child.ExitCode==0,scenario);
        if (scenario is "diagnosis" or "metadata")
        {
            string dir = Path.Combine(temp.Root,"native","hdtrans-data","user");
            foreach (var path in Directory.GetFiles(dir)) File.SetAttributes(path, FileAttributes.Normal);
            foreach (var name in new[]{"hdtrans.config.yaml","userdict.txt"})
                File.Copy(Path.Combine(plugin,"native","hdtrans-data","user",name),Path.Combine(dir,name),true);
            File.Delete(Path.Combine(dir,"desktop.ini"));
        }
        if (scenario=="load")
        {
            var rows=File.ReadLines(Path.Combine(temp.Root,"cache","ui-observations.jsonl"));
            int count=rows.Count(l=>l.Contains("\"source\""));
            Check(count>=16 && count<30,"observation deduplication");
        }
    }
    return;
}
if (args.Length != 2 || !File.Exists(Path.Combine(args[0],".test-only"))) throw new ArgumentException("Pass the package plugin directory");
string root=args[0], test=args[1], cache=Path.Combine(root,"cache");
string observations=Path.Combine(cache,"ui-observations.jsonl");
string? journal=test=="cold"?null:Directory.GetFiles(cache,"*.jsonl").Single(p=>p!=observations);
if (test=="malformed")
{
    File.AppendAllText(observations,"{}\n{\"id\":3}\n{\"id\":\""+new string('0',64)+"\"}\n{");
    File.AppendAllText(journal!,"[null,\"x\"]\n[\"a\",null]\n"+new string('a',600000)+"\n[");
}
if(test=="readonly") File.SetAttributes(journal!,FileAttributes.ReadOnly);
if(test=="load") File.SetAttributes(journal!,FileAttributes.Normal);
using var first=test=="locked"?File.Open(journal!,FileMode.Open,FileAccess.Read,FileShare.None):null;
using var second=test=="locked"?File.Open(observations,FileMode.Open,FileAccess.Read,FileShare.None):null;
List<string> logs=new();
const string nameKey="[渚風]エレノワール", expected="[물가 바람] 엘레누아르";
string snapshot=Path.Combine(root,"native","hdtrans-data","dicts.hdsnap");
string user=Path.Combine(root,"native","hdtrans-data","user");
if(test=="failure") File.Move(snapshot,snapshot+".disabled");
if(test=="fallback") snapshot+=".missing";
if(test=="conflict") File.AppendAllText(journal!,JsonSerializer.Serialize(new[]{"story\u001f"+nameKey,"stale"})+"\n");
string? blocked=test switch { "catalog"=>"text-catalog.json","exact"=>"exact.json","manifest"=>"manifest.json",_=>null };
using var locked=blocked==null?null:File.Open(Path.Combine(root,"glossary",blocked),FileMode.Open,FileAccess.Read,FileShare.None);
string cfg=Path.Combine(user,"hdtrans.config.yaml"), dict=Path.Combine(user,"userdict.txt");
if(test is "diagnosis" or "metadata")
{
    File.SetAttributes(cfg,FileAttributes.Normal);
    File.SetAttributes(dict,FileAttributes.Normal);
    if(test=="diagnosis") File.AppendAllText(dict,"\nテスト単語\n");
    else
    {
        File.WriteAllText(Path.Combine(user,"desktop.ini"),"[.ShellClassInfo]\n");
        File.WriteAllText(cfg,File.ReadAllText(cfg).ReplaceLineEndings("\r\n"));
    }
}
var stamps=Directory.GetFiles(user).ToDictionary(x=>x,File.GetLastWriteTimeUtc);
foreach(string path in stamps.Keys) File.SetAttributes(path,FileAttributes.ReadOnly);
var mode=new LocalizationSwitch(test!="fallback");
var service=new TranslationService(root,snapshot,logs.Add,test=="load"?60:0,mode);
if(test=="failure") Check(service.TryGetReady(nameKey,"story",out var early) && early==expected,"early exact");
void Wait(Func<bool> condition)
{
    var until=Stopwatch.StartNew();
    do
    {
        service.Drain();
        if(condition()) return;
        Thread.Sleep(5);
    } while(until.ElapsedMilliseconds<12000);
    throw new Exception(test+" timeout "+string.Join(" ",logs));
}
if (test=="failure")
{
    bool notified=false;
    bool accepted=service.Request("失敗","story",(_,error)=>notified=error!=null);
    Wait(()=>service.EngineFailed && (!accepted || notified));
    bool delivered=false;
    Check(service.Request(nameKey,"story",(v,e)=>delivered=v==expected && e==null),"exact accepted after failure");
    Wait(()=>delivered);
    Check(!service.Request("再試行","story",(_,_)=>{}),"fatal rejects future work");
    return;
}
Wait(()=>logs.Any(line=>line.Contains("hdTrans ready 0.9.9")));
Console.WriteLine("ready "+test);
Check(stamps.All(p=>File.GetLastWriteTimeUtc(p.Key)==p.Value),"readonly dictionaries unchanged");
if(test=="fallback")
{
    Check(logs.Any(s=>s.Contains("Configured Dictionary missing")) && !service.TryGetReady(nameKey,"story",out _),"fallback and OFF");
    mode.SetEnabled(true);
}
if(test=="conflict") Check(service.TryGetReady(nameKey,"story",out var hitExact) && hitExact==expected,"exact wins");
if(test=="diagnosis")
{
    var initial=File.ReadAllBytes(journal!);
    Check(logs.Any(s=>s.Contains("dictionary diagnostics; translation cache memory only")) &&
        !service.TryGetReady("旧人類の言葉です。","ui",out _),"diagnosis bypasses disk reads");
    string? response=null;
    service.Request("今日は良い天気ですね。","story",(v,e)=>response=v);
    Wait(()=>response!=null);
    Check(response!.Contains("날씨") && service.TryGetReady("今日は良い天気ですね。","story",out _)
        && initial.SequenceEqual(File.ReadAllBytes(journal!)),"native and memory available, disk untouched");
    return;
}
if(test=="metadata")
{
    Check(service.TryGetReady("旧人類の言葉です。","ui",out _),"metadata and CRLF reuse stock revision");
    File.SetAttributes(cfg,FileAttributes.Normal);
    File.WriteAllText(Path.Combine(user,"Thumbs.db"),"");
    File.Delete(Path.Combine(user,"Thumbs.db"));
    // One completed rewrite; a partial read must conservatively invalidate.
    using(var stream=File.Open(cfg,FileMode.Open,FileAccess.Write,FileShare.ReadWrite))
    {
        var bytes=System.Text.Encoding.UTF8.GetBytes("ehnd: false\nstrict_dict: true\nspeech_levels: auto\n");
        stream.Write(bytes);
        stream.SetLength(bytes.Length);
    }
    Thread.Sleep(350);
    service.Drain();
    Check(service.TryGetReady("旧人類の言葉です。","ui",out _),"metadata and equivalent live config ignored");
    File.AppendAllText(cfg,"speech_levels: off\n");
    Wait(()=>logs.Any(s=>s.Contains("cache suspended")));
    Check(!service.TryGetReady("旧人類の言葉です。","ui",out _),"material change suspends cache");
    return;
}
if(test=="watch")
{
    File.WriteAllText(Path.Combine(user,"userdict_extra.txt"),"");
    Wait(()=>logs.Any(s=>s.Contains("cache suspended")));
    Check(!service.TryGetReady("旧人類の言葉です。","ui",out _),"live cache suspended");
    return;
}
if(test is "extra" or "manifest" or "catalog" or "exact")
{
    Check(logs.Any(s=>s.Contains("memory only")) && !service.TryGetReady("旧人類の言葉です。","ui",out _),"untrusted revision isolated");
    string? translated=null;
    Check(service.Request("旧人類の言葉です。","story",(v,e)=>translated=v),"native request");
    Wait(()=>translated!=null);
    Check(translated!.Contains("구인류"),"native survived "+test);
    return;
}
if (test=="load")
{
    int replies=0, old=0;
    List<string> order=new();
    void Request(string key, string scope, bool high=false)
    {
        Check(service.Request(key,scope,(v,e)=>{if(e==null && v!=null){order.Add(key);replies++;}},presentation:high),"enqueue "+key,false);
    }
    for (int i=0;i<400;i++) Request("同じ画面","ui");
    for (int i=0;i<15;i++) Request("通常画面"+i,"ui");
    Request("通常画面14","ui",true);
    Request("待ってください","story");
    Wait(()=>replies==417);
    Check(order.IndexOf("待ってください")<order.IndexOf("通常画面3") && order.IndexOf("通常画面14")<order.IndexOf("通常画面3"),"priority and fan-out");
    service.Request("前の台詞","story",(_,_)=>old++);
    service.Mode.SetEnabled(false);
    Check(!service.Request("無効","story",(_,_)=>old++),"disabled");
    service.Mode.SetEnabled(true);
    service.Request("新しい台詞","story",(_,_)=>throw new InvalidOperationException());
    Request("新しい台詞","story");
    Wait(()=>replies==418);
    Check(old==0 && logs.Any(x=>x.Contains("callback skipped")),"mode and callback isolation");
    return;
}
Check(service.TryGetReady("対戦可能回数","ui",out string label) && label=="남은 대전","arena UI only");
Check(!service.TryGetReady("対戦可能回数","story",out _),"UI override does not escape scope");
const string source="旧人類の言葉です。";
if(test=="malformed") Check(service.TryGetReady(source,"ui",out _) && logs.Count(x=>x.Contains("ignored 4"))==2,"bad rows preserve valid cache");
if(test=="locked" || test=="readonly") Check(logs.Count(x=>x.Contains("continuing in memory"))==(test=="locked"?2:1),"file isolation");
string text=test=="readonly"?"これが旧人類です。":source;
string? result=null;
Check(service.Request(text,"ui",(v,e)=>result=v),"request",false);
Wait(()=>result!=null);
Check(result!.Contains("구인류") && service.TryGetReady(text,"ui",out var hit) && hit==result,"native, dictionary and warm cache");
static void Check(bool ok,string name,bool print=true)
{
    if(!ok) throw new Exception(name);
    if(print) Console.WriteLine("PASS "+name);
}
sealed class Scratch : IDisposable
{
    public string Root {get;}=Directory.CreateTempSubdirectory().FullName;
    public Scratch()=>File.WriteAllText(Path.Combine(Root,".test-only"),"");
    public void Dispose()
    {
        foreach(var path in Directory.GetFiles(Root,"*",SearchOption.AllDirectories)) File.SetAttributes(path,FileAttributes.Normal);
        Directory.Delete(Root,true);
    }
}
