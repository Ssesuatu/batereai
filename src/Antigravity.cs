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
using System.Threading;
using System.Threading.Tasks;

namespace T3Usage {
// Live Antigravity quota for the accounts T3 Code keeps under userdata\providers\antigravity.
// The credentials are the ones Antigravity's own CLI wrote there; they are only read, never rewritten.
public static class Antigravity {
 static Antigravity(){
  try{ServicePointManager.SecurityProtocol|=(SecurityProtocolType)3072;}catch{}
  LoadDiskCache();
 }
 public static void EnsureLoaded(){}
 const string UserAgent="antigravity/hub/2.24.0 (aidev_client; os_type=win32; arch=x64; cl=963137146)";
 const string LoadAssistBody="{\"metadata\":{\"ideType\":\"IDE_UNSPECIFIED\",\"platform\":\"PLATFORM_UNSPECIFIED\",\"pluginType\":\"GEMINI\"}}";
 static readonly string[] Endpoints={"https://daily-cloudcode-pa.googleapis.com","https://cloudcode-pa.googleapis.com"};
 static Timer bgTimer;
 static int refreshing;

 sealed class Cred {
  public string Access="",Refresh="",ClientId="",ClientSecret="",Project="",Email="";
  public DateTime? ExpiryUtc;
 }
 sealed class Source {
  public string Id,Label,CredDir,DedupKey,Account;public int Order;public bool Enabled=true;
 }
 sealed class ProbeResult {
  public string Id,Label,Email,Plan,Project;
  public int Order;
  public DateTime CheckedAtUtc;
  public List<UsageWindow> Windows;
 }
 sealed class CachedAuth {
  public string Access="",Project="",Email="",Plan="";
  public DateTime ExpiryUtc=DateTime.MinValue,MetaCheckedUtc=DateTime.MinValue,ForbiddenUtc=DateTime.MinValue;
 }
 static readonly object authGate=new object();
 static readonly Dictionary<string,CachedAuth> authCache=new Dictionary<string,CachedAuth>(StringComparer.OrdinalIgnoreCase);
 static readonly Dictionary<string,string> diskProjects=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);

 public static string DefaultHome{get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".t3");}}
 public static string Home{get{string h=Environment.GetEnvironmentVariable("T3CODE_HOME");return string.IsNullOrWhiteSpace(h)?DefaultHome:h;}}
 static string CachePath{get{return Path.Combine(Log.DirectoryPath,"antigravity.json");}}

 public static string NormalizePlan(string raw){
  if(string.IsNullOrWhiteSpace(raw))return "";
  string s=raw.Trim();
  var m=Regex.Match(s,@"\b(pro\+|pro_plus|proplus|ultra|max|pro|plus|power|basic|team|business|enterprise|edu|education|go|free|starter)\b",RegexOptions.IgnoreCase);
  if(!m.Success){
   string lo=s.ToLowerInvariant();
   if(lo.Contains("ultra"))return "Ultra";
   if(lo.Contains("pro+")||lo.Contains("pro_plus"))return "Pro+";
   if(lo.Contains("enterprise"))return "Enterprise";
   if(lo.Contains("business"))return "Business";
   if(lo.Contains("pro"))return "Pro";
   if(lo.Contains("plus"))return "Plus";
   if(lo.Contains("basic"))return "Basic";
   if(lo.Contains("free")||lo.Contains("starter"))return "Free";
   if(lo=="api"||lo=="apikey"||lo=="api_key"||lo=="gemini-api-key")return "API";
   return "";
  }
  switch(m.Groups[1].Value.ToLowerInvariant()){
   case "ultra":return "Ultra";
   case "max":return "Max";
   case "pro+":case "pro_plus":case "proplus":return "Pro+";
   case "pro":return "Pro";
   case "plus":return "Plus";
   case "power":return "Power";
   case "basic":return "Basic";
   case "team":return "Team";
   case "business":return "Business";
   case "enterprise":return "Enterprise";
   case "edu":case "education":return "Edu";
   case "go":return "Go";
   case "free":case "starter":return "Free";
   default:return "";
  }
 }

 static void LoadDiskCache(){
  try{
   if(!File.Exists(CachePath))return;
   var root=ReadJson(CachePath);if(root==null)return;
   var accounts=root.GetObj("accounts");if(accounts==null)return;
   var wins=new Dictionary<string,List<UsageWindow>>(StringComparer.OrdinalIgnoreCase);
   var stamps=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
   var emails=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
   var plans=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    foreach(var id in accounts.OrderedKeys){
     var a=accounts.GetObj(id);if(a==null)continue;
     string em=(a.GetString("email")??"").Trim();if(em!="")emails[id]=em;
     string pl=NormalizePlan(a.GetString("plan"));if(pl!="")plans[id]=pl;
     string pr=(a.GetString("project")??"").Trim();if(pr!="")lock(authGate)diskProjects[id]=pr;
     DateTime? st=Date(a.GetString("checkedAt"));if(st.HasValue)stamps[id]=st.Value;
     var arr=a.GetArray("windows");
     if(arr!=null){
      var list=new List<UsageWindow>();
      foreach(var w in arr.OfType<JsonObj>()){
       string wid=w.GetString("id")??"";if(wid=="")continue;
       list.Add(new UsageWindow(wid,w.GetString("label")??wid,w.GetString("kind")??"other",w.GetDouble("usedPercent")??0,Date(w.GetString("resetsAt")),w.GetString("detail")??"",false,false));
      }
      if(list.Count>0)wins[id]=list;
     }
    }
    DataCore.SetLiveAccounts(emails);
    DataCore.SetLivePlans(plans);
    DataCore.SetLiveAntigravity(wins,stamps);
   }catch(Exception e){Log.Error("Antigravity cache read",e);}
  }

  static void SaveDiskCache(Dictionary<string,List<UsageWindow>> wins,Dictionary<string,DateTime> stamps,Dictionary<string,string> emails,Dictionary<string,string> plans){
   try{
    Directory.CreateDirectory(Log.DirectoryPath);
    var allIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    if(wins!=null)foreach(var k in wins.Keys)allIds.Add(k);
    if(emails!=null)foreach(var k in emails.Keys)allIds.Add(k);
    if(plans!=null)foreach(var k in plans.Keys)allIds.Add(k);
    var accObj=new Dictionary<string,object>(StringComparer.OrdinalIgnoreCase);
    foreach(var id in allIds){
     string em=null,pl=null,pr=null;DateTime st=DateTime.UtcNow;List<UsageWindow> wl=null;
     if(emails!=null)emails.TryGetValue(id,out em);
     if(plans!=null)plans.TryGetValue(id,out pl);
     lock(authGate)diskProjects.TryGetValue(id,out pr);
     if(stamps!=null&&stamps.TryGetValue(id,out st)){}
     if(wins!=null)wins.TryGetValue(id,out wl);
     accObj[id]=new{
      email=em??"",
      plan=pl??"",
      project=pr??"",
      checkedAt=st.ToString("o",CultureInfo.InvariantCulture),
      windows=(wl??new List<UsageWindow>()).Select(w=>new{
       id=w.Id,
       label=w.Label,
       kind=w.Kind,
       usedPercent=Math.Round(w.UsedPercent,4),
       resetsAt=w.ResetsAtUtc.HasValue?w.ResetsAtUtc.Value.ToString("o",CultureInfo.InvariantCulture):null
      }).ToArray()
     };
    }
   string json=DataCore.Serialize(new{updatedAt=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture),accounts=accObj});
   string tmp=CachePath+"."+Guid.NewGuid().ToString("N")+".tmp";
   File.WriteAllText(tmp,json,Encoding.UTF8);
   if(File.Exists(CachePath))File.Replace(tmp,CachePath,null);else File.Move(tmp,CachePath);
  }catch(Exception e){Log.Error("Antigravity cache write",e);}
 }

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
  if(string.IsNullOrEmpty(email)&&acp!=null)email=acp.GetString("email");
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
  cred.Email=email.Trim();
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
    var ids=new List<string>();var secs=new List<string>();
    var idRx=new Regex(@"[0-9]{10,}-[a-z0-9]{20,}\.apps\.googleusercontent\.com");
    var secRx=new Regex(@"GOCSPX-[A-Za-z0-9_-]{28}");
    var enc=Encoding.GetEncoding(1252);
    const int chunkSize=32768,overlap=256;
    var buf=new byte[chunkSize+overlap];
    int carry=0;
    using(var fs=new FileStream(exe,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){
     int read;
     while((read=fs.Read(buf,carry,chunkSize))>0){
      int total=carry+read;
      bool hasAnchor=false;
      for(int i=0,lim=total-6;i<=lim;i++){
       byte b=buf[i];
       if((b==(byte)'G'&&buf[i+1]==(byte)'O'&&buf[i+2]==(byte)'C'&&buf[i+3]==(byte)'S'&&buf[i+4]==(byte)'P'&&buf[i+5]==(byte)'X')||
          (b==(byte)'.'&&buf[i+1]==(byte)'a'&&buf[i+2]==(byte)'p'&&buf[i+3]==(byte)'p'&&buf[i+4]==(byte)'s'&&buf[i+5]==(byte)'.')){hasAnchor=true;break;}
      }
      if(hasAnchor){
       string ascii=enc.GetString(buf,0,total);
       foreach(Match m in idRx.Matches(ascii))if(!ids.Contains(m.Value))ids.Add(m.Value);
       foreach(Match m in secRx.Matches(ascii))if(!secs.Contains(m.Value))secs.Add(m.Value);
      }
      if(read==chunkSize){Buffer.BlockCopy(buf,total-overlap,buf,0,overlap);carry=overlap;}
      else carry=0;
     }
    }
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
  var meta=new Dictionary<string,Tuple<string,string,int,bool>>(StringComparer.OrdinalIgnoreCase);
  bool hasInstances=false;
  try{var instances=(ReadJson(Path.Combine(Home,"userdata","settings.json"))??new JsonObj()).GetObj("providerInstances");
   if(instances!=null&&instances.OrderedKeys.Count>0){hasInstances=true;int i=10;foreach(var k in instances.OrderedKeys){var cfg=instances.GetObj(k);string disp=cfg==null?null:cfg.GetString("displayName");if(disp==null)disp=k;bool en=cfg==null||!cfg.GetBool("enabled").HasValue||cfg.GetBool("enabled").Value;meta[Sha256Hex(k)]=Tuple.Create(k,disp,i++,en);}}}catch{}
  foreach(var dir in Directory.GetDirectories(root).OrderBy(d=>d,StringComparer.OrdinalIgnoreCase)){
   string acpDir=Path.Combine(dir,"antigravity-acp");var creds=ReadCreds(acpDir);if(creds.Count==0)continue;
   string name=Path.GetFileName(dir);Tuple<string,string,int,bool> m;bool mapped=meta.TryGetValue(name,out m);
   if(hasInstances&&!mapped)continue;
   string key=Sha256Hex(creds[0].Refresh==""?creds[0].Access:creds[0].Refresh);if(!seen.Add(key))continue;
   list.Add(new Source{Id=mapped?m.Item1:"ag_"+name.Substring(0,Math.Min(8,name.Length)),Label=mapped?m.Item2:"Antigravity",CredDir=acpDir,DedupKey=key,Order=mapped?m.Item3:order++,Account=creds[0].Email,Enabled=!mapped||m.Item4});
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

 static string RefreshToken(Cred c,out DateTime expiryUtc){
  expiryUtc=DateTime.UtcNow.AddMinutes(50);
  if(string.IsNullOrEmpty(c.Refresh))return "";
  var pairs=Clients(new List<Cred>{c});
  foreach(var pair in pairs){
   try{
    string form="client_id="+Uri.EscapeDataString(pair[0])+"&client_secret="+Uri.EscapeDataString(pair[1])
     +"&refresh_token="+Uri.EscapeDataString(c.Refresh)+"&grant_type=refresh_token";
    int code;var resp=Http("https://oauth2.googleapis.com/token",form,new Dictionary<string,string>{{"Content-Type","application/x-www-form-urlencoded"}},10000,out code);
    string access=resp==null?"":(resp.GetString("access_token")??"");
    if(access!=""){
     double? expSec=resp.GetDouble("expires_in");
     if(expSec.HasValue&&expSec.Value>120)expiryUtc=DateTime.UtcNow.AddSeconds(expSec.Value);
     return access;
    }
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
     :bid.StartsWith("gemini-neon-")?(groupName!=""?groupName:"Gemini 4 Neon")
     :bid.StartsWith("gemini-hydrogen-")?(groupName!=""?groupName:"Gemini 4 Hydrogen")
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

 static string FetchEmail(string access,string hintEmail){
  if(!string.IsNullOrEmpty(hintEmail))return hintEmail;
  if(string.IsNullOrEmpty(access))return "";
  try{
   var req=(HttpWebRequest)WebRequest.Create("https://www.googleapis.com/oauth2/v2/userinfo");req.Method="GET";req.Timeout=8000;req.UserAgent="Batereai/0.1";
   req.Headers["Authorization"]="Bearer "+access;
   using(var resp=(HttpWebResponse)req.GetResponse())using(var r=new StreamReader(resp.GetResponseStream(),Encoding.UTF8)){var o=SimpleJson.ParseObject(r.ReadToEnd());return o==null?"":(o.GetString("email")??"").Trim();}
  }catch{return "";}
 }

 static ProbeResult Probe(Source src,bool force){
  try{
   var creds=ReadCreds(src.CredDir);if(creds.Count==0)return null;
   foreach(var c in creds){
    var now=DateTime.UtcNow;
    CachedAuth ca;
    lock(authGate){
     if(!authCache.TryGetValue(src.DedupKey,out ca)){ca=new CachedAuth();authCache[src.DedupKey]=ca;}
     if(string.IsNullOrEmpty(ca.Project)){string pr;if(diskProjects.TryGetValue(src.Id,out pr)&&!string.IsNullOrEmpty(pr))ca.Project=pr;}
    }
    if(!force&&(now-ca.ForbiddenUtc)<TimeSpan.FromMinutes(30))return null;
    if(string.IsNullOrEmpty(ca.Email)){string em;if(DataCore.LiveAccountsSnapshot().TryGetValue(src.Id,out em)&&!string.IsNullOrEmpty(em))ca.Email=em;}
    if(string.IsNullOrEmpty(ca.Plan)){string pl;if(DataCore.LivePlansSnapshot().TryGetValue(src.Id,out pl)&&!string.IsNullOrEmpty(pl))ca.Plan=pl;}
    if(ca.MetaCheckedUtc==DateTime.MinValue&&!string.IsNullOrEmpty(ca.Plan)&&!string.IsNullOrEmpty(ca.Project))ca.MetaCheckedUtc=now;
    string access="";
    if(!string.IsNullOrEmpty(ca.Access)&&ca.ExpiryUtc>now.AddMinutes(2))access=ca.Access;
    else if(!string.IsNullOrEmpty(c.Access)&&c.ExpiryUtc.HasValue&&c.ExpiryUtc.Value>now.AddMinutes(2)){access=c.Access;ca.Access=access;ca.ExpiryUtc=c.ExpiryUtc.Value;}
    else{
     DateTime exp;string t=RefreshToken(c,out exp);
     if(t!=""){access=t;ca.Access=t;ca.ExpiryUtc=exp;}
     else if(!string.IsNullOrEmpty(c.Access)&&!c.ExpiryUtc.HasValue)access=c.Access;
    }
    if(string.IsNullOrEmpty(access))continue;
    var headers=new Dictionary<string,string>{{"Authorization","Bearer "+access},{"User-Agent",UserAgent},{"Content-Type","application/json"}};
    string email=!string.IsNullOrEmpty(c.Email)?c.Email:ca.Email;
    string project=!string.IsNullOrEmpty(c.Project)?c.Project:ca.Project;
    string plan=ca.Plan;
    bool needMeta=string.IsNullOrEmpty(plan)||string.IsNullOrEmpty(project)||(now-ca.MetaCheckedUtc)>TimeSpan.FromMinutes(30);
    if(needMeta){
     foreach(var ep in Endpoints){
      try{
       int code;var assist=Http(ep+"/v1internal:loadCodeAssist",LoadAssistBody,headers,8000,out code);
       if(assist!=null){
        string p="";
        var paid=assist.GetObj("paidTier");
        if(paid!=null)p=NormalizePlan((paid.GetString("id")??"")+" "+(paid.GetString("name")??""));
        if(p==""){var cur=assist.GetObj("currentTier");if(cur!=null)p=NormalizePlan((cur.GetString("id")??"")+" "+(cur.GetString("name")??""));}
        if(p!="")plan=p;
        string pr=(assist.GetString("cloudaicompanionProject")??"").Trim();
        if(pr!="")project=pr;
        ca.Plan=plan;ca.Project=project;ca.MetaCheckedUtc=now;
        if(plan!=""||project!="")break;
       }
      }catch(WebException we){
       var hr=we.Response as HttpWebResponse;int st=hr==null?0:(int)hr.StatusCode;if(hr!=null)hr.Close();
       if(st==401){DateTime exp;string t=RefreshToken(c,out exp);if(t!=""){access=t;ca.Access=t;ca.ExpiryUtc=exp;headers["Authorization"]="Bearer "+t;}}
       else if(st==403||st==400){ca.ForbiddenUtc=now;break;}
      }catch{}
     }
    }
    if(string.IsNullOrEmpty(email)){email=FetchEmail(access,c.Email);if(email!="")ca.Email=email;}
    string body=string.IsNullOrEmpty(project)?"{}":Json.Encode(new{project=project});
    List<UsageWindow> wins=new List<UsageWindow>();
    foreach(var ep in Endpoints){
     try{
      int code;var sum=Http(ep+"/v1internal:retrieveUserQuotaSummary",body,headers,10000,out code);
      wins=ParseSummary(sum,now);if(wins.Count>0)break;
     }catch(WebException we){
      var hr=we.Response as HttpWebResponse;int st=hr==null?0:(int)hr.StatusCode;if(hr!=null)hr.Close();
      if(st==401){DateTime exp;string t=RefreshToken(c,out exp);if(t!=""){access=t;ca.Access=t;ca.ExpiryUtc=exp;headers["Authorization"]="Bearer "+t;}}
      else if(st==403||st==400){ca.ForbiddenUtc=now;break;}
     }catch(Exception e){Log.Error("Antigravity quota "+src.Id,e);}
    }
    if(string.IsNullOrEmpty(email)){email=FetchEmail(access,c.Email);if(email!="")ca.Email=email;}
    if(!string.IsNullOrEmpty(project))lock(authGate)diskProjects[src.Id]=project;
    if(wins.Count==0&&email==""&&plan=="")continue;
    string label=src.Label;
    if((label=="Antigravity"||label.StartsWith("ag_"))&&email.Contains("@"))label=email.Substring(0,email.IndexOf('@'));
    return new ProbeResult{Id=src.Id,Label=label,Order=src.Order,Windows=wins,Email=email,Plan=plan,Project=project,CheckedAtUtc=now};
   }
  }catch(Exception e){Log.Error("Antigravity probe "+src.Id,e);}
  return null;
 }

 // Quota windows keyed by provider instance id; also updates discovered account emails, timestamps, and subscription tiers.
 public static Dictionary<string,List<UsageWindow>> Fetch(){return Fetch(false);}
 public static Dictionary<string,List<UsageWindow>> Fetch(bool includeDisabled){
  var map=new Dictionary<string,List<UsageWindow>>(StringComparer.OrdinalIgnoreCase);
  var stamps=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
  var emails=Accounts();
  var plans=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  var existingWins=DataCore.LiveAntigravitySnapshot();
  var sources=Discover();
  if(!includeDisabled){
   sources=sources.Where(s=>{
    if(s.Enabled)return true;
    List<UsageWindow> w;
    return !existingWins.TryGetValue(s.Id,out w)||w==null||w.Count==0;
   }).ToList();
  }
  if(sources.Count==0){DataCore.SetLiveAccounts(emails);return existingWins;}
  var results=new ProbeResult[sources.Count];
  var gate=new object();
  var sem=new SemaphoreSlim(4);
  Task.WaitAll(sources.Select((src,i)=>Task.Run(async()=>{
   await sem.WaitAsync().ConfigureAwait(false);
   try{var p=Probe(src,includeDisabled);if(p!=null)lock(gate)results[i]=p;}finally{sem.Release();}
  })).ToArray());
  for(int i=0;i<results.Length;i++){
   var p=results[i];if(p==null)continue;
   if(!string.IsNullOrEmpty(p.Email))emails[p.Id]=p.Email;
   if(!string.IsNullOrEmpty(p.Plan))plans[p.Id]=p.Plan;
   if(p.Windows!=null&&p.Windows.Count>0){map[p.Id]=p.Windows;stamps[p.Id]=p.CheckedAtUtc;}
  }
  DataCore.SetLiveAccounts(emails);
  DataCore.SetLivePlans(plans);
  DataCore.SetLiveAntigravity(map,stamps);
  SaveDiskCache(DataCore.LiveAntigravitySnapshot(),DataCore.LiveStampsSnapshot(),DataCore.LiveAccountsSnapshot(),DataCore.LivePlansSnapshot());
  return DataCore.LiveAntigravitySnapshot();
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

 public static void RefreshNow(){RefreshNow(false);}
 public static void RefreshNow(bool includeDisabled){
  if(Interlocked.CompareExchange(ref refreshing,1,0)!=0)return;
  try{
   try{DataCore.SetLiveAccounts(Accounts());}catch(Exception e){Log.Error("Antigravity accounts",e);}
   try{Fetch(includeDisabled);}catch(Exception e){Log.Error("Antigravity refresh",e);}
  }finally{Interlocked.Exchange(ref refreshing,0);}
 }

 // Refreshes the cache on its own timer so a provider change shows up without waiting for T3.
 public static void StartBackground(Action completed){
  if(bgTimer!=null)return;
  try{DataCore.SetLiveAccounts(Accounts());}catch(Exception e){Log.Error("Antigravity initial accounts",e);}
  bgTimer=new Timer(_=>{RefreshNow(false);try{if(completed!=null)completed();}catch(Exception e){Log.Error("Antigravity refresh callback",e);}},null,TimeSpan.Zero,TimeSpan.FromMinutes(2));
 }
}
}
