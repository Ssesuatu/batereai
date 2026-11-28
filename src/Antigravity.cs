using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace T3Usage {
// Live Antigravity quota for the accounts T3 Code keeps under userdata\providers\antigravity.
// The credentials are the ones Antigravity's own CLI wrote there; they are only read, never rewritten.
public static class Antigravity {
 static Antigravity(){try{ServicePointManager.SecurityProtocol|=(SecurityProtocolType)3072;}catch{}}
 const string UserAgent="antigravity/hub/2.24.0 (aidev_client; os_type=win32; arch=x64; cl=963137146)";
 static readonly string[] Endpoints={"https://daily-cloudcode-pa.googleapis.com","https://cloudcode-pa.googleapis.com"};

 sealed class Cred {
  public string Access="",Refresh="",ClientId="",ClientSecret="",Project="",Email="";
  public bool Fresh=false;
  public DateTime? ExpiryUtc;
 }
 sealed class Source {
  public string Id,Label,CredDir,DedupKey,Account;public int Order;
 }

 public static string Home {get{string h=Environment.GetEnvironmentVariable("T3CODE_HOME");return string.IsNullOrWhiteSpace(h)?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".t3"):h;}}

 static JsonObj ReadJson(string path){try{if(!File.Exists(path))return null;using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var r=new StreamReader(f,Encoding.UTF8))return SimpleJson.ParseObject(r.ReadToEnd().TrimStart('\uFEFF'));}catch(Exception e){Log.Error("Antigravity read "+path,e);return null;}}
 static DateTime? Date(string s){DateTime d;return DateTime.TryParse(s,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out d)?(DateTime?)d:null;}
 static string Sha256Hex(string text){using(var sha=SHA256.Create()){var bytes=sha.ComputeHash(Encoding.UTF8.GetBytes(text??""));var sb=new StringBuilder(bytes.Length*2);for(int i=0;i<bytes.Length;i++)sb.Append(bytes[i].ToString("x2"));return sb.ToString();}}

 // Two files can hold the same login: the CLI's antigravity-oauth-token (newer) and acp_token.json.
 static List<Cred> ReadCreds(string acpDir){
  var list=new List<Cred>();
  if(string.IsNullOrEmpty(acpDir)||!Directory.Exists(acpDir))return list;
  var cli=ReadJson(Path.Combine(acpDir,"antigravity-oauth-token"));
  var acp=ReadJson(Path.Combine(acpDir,"acp_token.json"));
  JsonObj cliTok=null;
  if(cli!=null){
   cliTok=cli.GetObj("token");
   if(cliTok==null)cliTok=cli;
  }
  string access=PickField(cliTok,cli,acp,"access_token");
  string refresh=PickField(cliTok,cli,acp,"refresh_token");
  if(access==""&&refresh=="")return list;
  string email="";
  if(cli!=null){
   email=cli.GetString("id_token_email");
   if(string.IsNullOrEmpty(email))email=cli.GetString("email");
  }
  if(email==null)email="";
  DateTime? expiry=null;
  if(cliTok!=null)expiry=Date(cliTok.GetString("expiry"));
  if(!expiry.HasValue&&cli!=null)expiry=Date(cli.GetString("expiry"));
  var cred=new Cred();
  cred.Access=access;
  cred.Refresh=refresh;
  cred.ClientId=PickField(cliTok,cli,acp,"client_id");
  cred.ClientSecret=PickField(cliTok,cli,acp,"client_secret");
  cred.Project=PickField(cliTok,cli,acp,"project_id");
  cred.Email=email;
  if(string.IsNullOrEmpty(cred.Project)&&acp!=null){string pr=acp.GetString("project_id");if(!string.IsNullOrEmpty(pr))cred.Project=pr.Trim();}
  cred.ExpiryUtc=expiry;
  list.Add(cred);
  return list;
 }

 static string PickField(JsonObj tok,JsonObj cli,JsonObj acp,string key){
  string v=null;
  if(tok!=null)v=tok.GetString(key);
  if(string.IsNullOrEmpty(v)&&cli!=null)v=cli.GetString(key);
  if(string.IsNullOrEmpty(v)&&acp!=null)v=acp.GetString(key);
  if(v==null)return "";
  return v.Trim();
 }

 // The OAuth client the Antigravity CLI uses is not stored in the token files; it lives in agy.exe.
 // Without it Google refuses a refresh ("Could not determine client ID"), so the pairs are extracted once.
 static volatile List<string[]> cachedClients;static string cachedClientsKey="";
 static List<string[]> Clients(List<Cred> creds){
  var pairs=new List<string[]>();
  Action<string,string> add=(id,sec)=>{if(string.IsNullOrEmpty(id)||string.IsNullOrEmpty(sec))return;foreach(var p in pairs)if(p[0]==id&&p[1]==sec)return;pairs.Add(new[]{id,sec});};
  if(creds!=null)foreach(var c in creds)add(c.ClientId,c.ClientSecret);
  string exe=FindAgy();
  if(exe!=null&&(cachedClients==null||cachedClientsKey!=exe)){
   try{
    string ascii=Encoding.GetEncoding(1252).GetString(File.ReadAllBytes(exe));
    var ids=new List<string>();var secs=new List<string>();
    foreach(Match m in Regex.Matches(ascii,@"[0-9]{10,}-[a-z0-9]{20,}\.apps\.googleusercontent\.com"))if(!ids.Contains(m.Value))ids.Add(m.Value);
    foreach(Match m in Regex.Matches(ascii,@"GOCSPX-[A-Za-z0-9_-]{28}"))if(!secs.Contains(m.Value))secs.Add(m.Value);
    var found=new List<string[]>();
    for(int i=0;i<ids.Count&&i<secs.Count;i++)found.Add(new[]{ids[i],secs[i]});
    cachedClients=found;cachedClientsKey=exe;
   }catch(Exception e){Log.Error("Antigravity clients",e);}
  }
  if(cachedClients!=null)foreach(var p in cachedClients)add(p[0],p[1]);
  return pairs;
 }

 static string FindAgy(){
  try{
   string tools=Path.Combine(Home,"tools","antigravity-acp");
   if(!Directory.Exists(tools))return null;
   string best=null;DateTime bestTime=DateTime.MinValue;
   foreach(var f in Directory.GetFiles(tools,"agy.exe",SearchOption.AllDirectories)){var t=File.GetLastWriteTimeUtc(f);if(t>bestTime){bestTime=t;best=f;}}
   return best;
  }catch{return null;}
 }

 static List<Source> Discover(){
  var list=new List<Source>();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);int order=10;
  string root=Path.Combine(Home,"userdata","providers","antigravity");
  if(!Directory.Exists(root))return list;
  var meta=new Dictionary<string,Tuple<string,string,int>>(StringComparer.OrdinalIgnoreCase);
  bool hasInstances=false;
  try{var instances=(ReadJson(Path.Combine(Home,"userdata","settings.json"))??new JsonObj()).GetObj("providerInstances");
   if(instances!=null&&instances.OrderedKeys.Count>0){hasInstances=true;int i=10;foreach(var k in instances.OrderedKeys){var cfg=instances.GetObj(k);string disp=cfg==null?null:cfg.GetString("displayName");if(disp==null)disp=k;meta[Sha256Hex(k)]=Tuple.Create(k,disp,i++);}}}catch{}
  foreach(var dir in Directory.GetDirectories(root).OrderBy(d=>d,StringComparer.OrdinalIgnoreCase)){
   string acpDir=Path.Combine(dir,"antigravity-acp");var creds=ReadCreds(acpDir);if(creds.Count==0)continue;
   string name=Path.GetFileName(dir);Tuple<string,string,int> m;bool mapped=meta.TryGetValue(name,out m);
   if(hasInstances&&!mapped)continue;
   string key=Sha256Hex(creds[0].Refresh==""?creds[0].Access:creds[0].Refresh);if(!seen.Add(key))continue;
   list.Add(new Source{Id=mapped?m.Item1:"ag_"+name.Substring(0,Math.Min(8,name.Length)),Label=mapped?m.Item2:"Antigravity",CredDir=acpDir,DedupKey=key,Order=mapped?m.Item3:order++,Account=creds[0].Email});
  }
  return list;
 }

 static JsonObj Http(string url,string body,IDictionary<string,string> headers,int timeoutMs,out int status){
  status=0;var req=(HttpWebRequest)WebRequest.Create(url);req.Method="POST";req.Timeout=timeoutMs;req.ReadWriteTimeout=timeoutMs;
  req.UserAgent="Batereai/0.1";
  if(headers!=null)foreach(var kv in headers){if(string.Equals(kv.Key,"User-Agent",StringComparison.OrdinalIgnoreCase))req.UserAgent=kv.Value;else if(string.Equals(kv.Key,"Content-Type",StringComparison.OrdinalIgnoreCase))req.ContentType=kv.Value;else req.Headers[kv.Key]=kv.Value;}
  if(body!=null){var bytes=Encoding.UTF8.GetBytes(body);req.ContentLength=bytes.Length;using(var s=req.GetRequestStream())s.Write(bytes,0,bytes.Length);}
  try{using(var resp=(HttpWebResponse)req.GetResponse()){status=(int)resp.StatusCode;using(var r=new StreamReader(resp.GetResponseStream(),Encoding.UTF8))return SimpleJson.ParseObject(r.ReadToEnd());}}
  catch(WebException ex){var hr=ex.Response as HttpWebResponse;if(hr!=null){status=(int)hr.StatusCode;hr.Close();}throw;}
 }

 static string RefreshToken(Cred c){
  if(string.IsNullOrEmpty(c.Refresh))return "";
  var pairs=Clients(new List<Cred>{c});
  foreach(var pair in pairs){
   try{
    string form="client_id="+Uri.EscapeDataString(pair[0])+"&client_secret="+Uri.EscapeDataString(pair[1])
     +"&refresh_token="+Uri.EscapeDataString(c.Refresh)+"&grant_type=refresh_token";
    int code;var resp=Http("https://oauth2.googleapis.com/token",form,new Dictionary<string,string>{{"Content-Type","application/x-www-form-urlencoded"}},10000,out code);
    string access=resp==null?"":(resp.GetString("access_token")??"");
    if(access!="")return access;
   }catch(Exception e){Log.Error("Antigravity token refresh",e);}
  }
  return "";
 }

 static List<UsageWindow> ParseSummary(JsonObj summary,DateTime now){
  var map=new Dictionary<string,UsageWindow>(StringComparer.Ordinal);
  if(summary==null)return new List<UsageWindow>();
  var groups=(summary.GetArray("groups")??new List<object>()).OfType<JsonObj>().Where(g=>{var b=g.GetArray("buckets");return b!=null&&b.Count>0;}).ToList();
  if(groups.Count==0&&summary.GetArray("buckets")!=null){var fake=new JsonObj();fake.Set("buckets",summary.GetArray("buckets"));groups.Add(fake);}
  foreach(var g in groups){
   string groupName=(g.GetString("displayName")??"").Trim();var buckets=g.GetArray("buckets");if(buckets==null)continue;
   foreach(var b in buckets.OfType<JsonObj>()){
    if(b.GetBool("disabled")==true)continue;
    string bid=b.GetString("bucketId")??"";if(bid=="")continue;
    double? rem=b.GetDouble("remainingFraction");if(!rem.HasValue)continue;
    double used=Math.Max(0,Math.Min(100,(1.0-rem.Value)*100.0));
    string win=(b.GetString("window")??"").Trim().ToLowerInvariant();
    string kindRaw=(b.GetString("bucketKind")??b.GetString("kind")??"").Trim().ToLowerInvariant();
    if(win==""&&(kindRaw=="5h"||kindRaw=="session"))win="5h";
    if(win==""&&(kindRaw=="weekly"||kindRaw=="week"))win="weekly";
    string family=bid.StartsWith("gemini-argon-")?(groupName!=""?groupName:"Gemini 4 Argon")
     :bid.StartsWith("gemini-carbon-")?(groupName!=""?groupName:"Gemini 4 Carbon")
     :bid.StartsWith("gemini-")?"Gemini"
     :bid.StartsWith("3p-")?"Claude & GPT (shared)"
     :(groupName!=""?groupName:bid);
    bool weekly=win=="weekly",session=win=="5h";
    string span=weekly?"Weekly":session?"5-hour":(!string.IsNullOrWhiteSpace(b.GetString("displayName"))?b.GetString("displayName").Trim():"Quota");
    DateTime? reset=Date(b.GetString("resetTime"));
    // A full bucket whose reset is exactly one window away has not started yet: no countdown to show.
    if(reset.HasValue&&rem.Value>=1.0){int mins=weekly?10080:session?300:0;if(mins>0&&Math.Abs((reset.Value-now).TotalMinutes-mins)<=1.5)reset=null;}
    if(!map.ContainsKey(bid))map[bid]=new UsageWindow(bid,family+" · "+span,weekly?"weekly":(session?"session":"other"),used,reset,"",false,false);
   }
  }
  return map.Values.ToList();
 }

 static string FetchEmail(Cred c){
  if(!string.IsNullOrEmpty(c.Email))return c.Email;
  try{
   var req=(HttpWebRequest)WebRequest.Create("https://www.googleapis.com/oauth2/v2/userinfo");req.Method="GET";req.Timeout=8000;req.UserAgent="Batereai/0.1";
   req.Headers["Authorization"]="Bearer "+c.Access;
   using(var resp=(HttpWebResponse)req.GetResponse())using(var r=new StreamReader(resp.GetResponseStream(),Encoding.UTF8)){var o=SimpleJson.ParseObject(r.ReadToEnd());return o==null?"":(o.GetString("email")??"").Trim();}
  }catch{return "";}
 }

 static Provider Probe(Source src){
  try{
   var creds=ReadCreds(src.CredDir);if(creds.Count==0)return null;
   foreach(var c in creds){
    bool fresh=c.Fresh&&!string.IsNullOrEmpty(c.Access)&&c.ExpiryUtc.HasValue&&c.ExpiryUtc.Value>DateTime.UtcNow.AddMinutes(2);
    if(!fresh||string.IsNullOrEmpty(c.Access)){string t=RefreshToken(c);if(t!=""){c.Access=t;c.Fresh=true;}}
    if(string.IsNullOrEmpty(c.Access))continue;
    var headers=new Dictionary<string,string>{{"Authorization","Bearer "+c.Access},{"User-Agent",UserAgent},{"Content-Type","application/json"}};
    string body=string.IsNullOrEmpty(c.Project)?"{}":Json.Encode(new{project=c.Project});
    var now=DateTime.UtcNow;List<UsageWindow> wins=new List<UsageWindow>();
    foreach(var ep in Endpoints){
     try{
      int code;var sum=Http(ep+"/v1internal:retrieveUserQuotaSummary",body,headers,10000,out code);
      wins=ParseSummary(sum,now);if(wins.Count>0)break;
     }catch(WebException we){
      var hr=we.Response as HttpWebResponse;int st=hr==null?0:(int)hr.StatusCode;if(hr!=null)hr.Close();
      if(st==401){string t=RefreshToken(c);if(t!=""){c.Access=t;c.Fresh=true;headers["Authorization"]="Bearer "+t;}}
     }catch(Exception e){Log.Error("Antigravity quota "+src.Id,e);}
    }
    if(wins.Count==0)continue;
    string email=FetchEmail(c);
    string label=src.Label;
    if((label=="Antigravity"||label.StartsWith("ag_"))&&email.Contains("@"))label=email.Substring(0,email.IndexOf('@'));
    return new Provider(src.Id,"antigravity",label,"#8C7BD1",src.Order,now,new List<UsageModel>(),wins);
   }
  }catch(Exception e){Log.Error("Antigravity probe "+src.Id,e);}
  return null;
 }

 // Quota windows keyed by provider instance id; instances that fail keep whatever T3 last reported.
 public static Dictionary<string,List<UsageWindow>> Fetch(){
  var map=new Dictionary<string,List<UsageWindow>>(StringComparer.OrdinalIgnoreCase);
  var sources=Discover();if(sources.Count==0)return map;
  var results=new Provider[sources.Count];
  var gate=new object();var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  var sem=new System.Threading.SemaphoreSlim(4);
  Task.WaitAll(sources.Select((src,i)=>Task.Run(async()=>{
   await sem.WaitAsync().ConfigureAwait(false);
   try{var p=Probe(src);if(p!=null)lock(gate)results[i]=p;}finally{sem.Release();}
  })).ToArray());
  for(int i=0;i<results.Length;i++){
   var p=results[i];if(p==null)continue;
   if(p.Label!="Antigravity"&&p.Label.StartsWith("ag_")==false&&!seen.Add(p.Label.ToLowerInvariant()))continue;
   map[p.Id]=p.Windows.ToList();
  }
  return map;
 }

 // The account behind a provider instance (its Google login), shown under the card's name.
 public static Dictionary<string,string> Accounts(){
  var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  try{
   foreach(var src in Discover()){
    if(string.IsNullOrEmpty(src.Account))continue;
    map[src.Id]=src.Account.Trim();
   }
  }catch(Exception e){Log.Error("Antigravity accounts",e);}
  return map;
 }

 // Refreshes the cache on its own timer so a provider change shows up without waiting for T3.
 public static void StartBackground(Action completed){
  var timer=new System.Threading.Timer(_=>{try{DataCore.SetLiveAccounts(Accounts());}catch(Exception e){Log.Error("Antigravity accounts",e);}try{DataCore.SetLiveAntigravity(Fetch());}catch(Exception e){Log.Error("Antigravity refresh",e);}try{if(completed!=null)completed();}catch(Exception e){Log.Error("Antigravity refresh callback",e);}},null,TimeSpan.Zero,TimeSpan.FromMinutes(2));
  GC.KeepAlive(timer);
 }
}
}
