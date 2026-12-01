using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace T3Usage {
public sealed class DataCore:IDisposable {
 readonly object gate=new object();volatile Snapshot current=new Snapshot(new Provider[0],null);string signature="";volatile bool disposed;volatile string threadId="";
 sealed class PickerOverride {
  public readonly string ThreadId,DbThreadId,DbProviderId,DbModelSlug,ProviderId,ModelSlug,ModelName;public readonly DateTime SetAtUtc;
  public PickerOverride(string thread,string dbThread,string dbProvider,string dbSlug,string provider,string slug,string name,DateTime at){ThreadId=thread;DbThreadId=dbThread;DbProviderId=dbProvider;DbModelSlug=dbSlug;ProviderId=provider;ModelSlug=slug;ModelName=name;SetAtUtc=at;}
 }
 PickerOverride pickerOverride;Active lastDbActive;
 readonly List<FileSystemWatcher> watchers=new List<FileSystemWatcher>();readonly BoundedRefresh fullTimer,activeTimer;
 public readonly string Home; public event EventHandler SnapshotChanged;
 // Live Antigravity quota, timestamps, account email, and subscription plan per provider instance.
 static volatile Dictionary<string,List<UsageWindow>> liveAntigravity=new Dictionary<string,List<UsageWindow>>(StringComparer.OrdinalIgnoreCase);
 static volatile Dictionary<string,DateTime> liveStamps=new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
 static volatile Dictionary<string,string> liveAccounts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 static volatile Dictionary<string,string> livePlans=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 static volatile Dictionary<string,string> cacheAccounts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 static volatile Dictionary<string,string> cachePlans=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);

 internal static Dictionary<string,List<UsageWindow>> LiveAntigravitySnapshot(){return new Dictionary<string,List<UsageWindow>>(liveAntigravity,StringComparer.OrdinalIgnoreCase);}
 internal static Dictionary<string,DateTime> LiveStampsSnapshot(){return new Dictionary<string,DateTime>(liveStamps,StringComparer.OrdinalIgnoreCase);}
 internal static Dictionary<string,string> LiveAccountsSnapshot(){return new Dictionary<string,string>(liveAccounts,StringComparer.OrdinalIgnoreCase);}
 internal static Dictionary<string,string> LivePlansSnapshot(){return new Dictionary<string,string>(livePlans,StringComparer.OrdinalIgnoreCase);}

 public static void SetLiveAccounts(Dictionary<string,string> accounts){
  if(accounts==null)return;
  var next=new Dictionary<string,string>(liveAccounts,StringComparer.OrdinalIgnoreCase);
  foreach(var kv in accounts)if(!string.IsNullOrEmpty(kv.Value))next[kv.Key]=kv.Value;
  liveAccounts=next;
 }
 public static void SetLivePlans(Dictionary<string,string> plans){
  if(plans==null)return;
  var next=new Dictionary<string,string>(livePlans,StringComparer.OrdinalIgnoreCase);
  foreach(var kv in plans)if(!string.IsNullOrEmpty(kv.Value))next[kv.Key]=kv.Value;
  livePlans=next;
 }
 public static void SetLiveAntigravity(Dictionary<string,List<UsageWindow>> windows){SetLiveAntigravity(windows,null);}
 public static void SetLiveAntigravity(Dictionary<string,List<UsageWindow>> windows,Dictionary<string,DateTime> stamps){
  if(windows==null)return;
  var nextWins=new Dictionary<string,List<UsageWindow>>(liveAntigravity,StringComparer.OrdinalIgnoreCase);
  var nextStamps=new Dictionary<string,DateTime>(liveStamps,StringComparer.OrdinalIgnoreCase);
  var now=DateTime.UtcNow;
  foreach(var kv in windows){
   if(kv.Value==null||kv.Value.Count==0)continue;
   nextWins[kv.Key]=kv.Value;
   DateTime st;
   nextStamps[kv.Key]=(stamps!=null&&stamps.TryGetValue(kv.Key,out st))?st:now;
  }
  Log.Info("Antigravity live set "+nextWins.Count+" keys="+string.Join(",",nextWins.Keys));
  liveAntigravity=nextWins;
  liveStamps=nextStamps;
 }
 public static string AccountOf(string id){
  if(id==null)return null;
  Antigravity.EnsureLoaded();
  string account;
  if(liveAccounts.TryGetValue(id,out account)&&!string.IsNullOrEmpty(account))return account;
  string[] fields;
  if(Plans().TryGetValue(id,out fields)&&fields.Length>0&&!string.IsNullOrEmpty(fields[0]))return fields[0];
  if(cacheAccounts.TryGetValue(id,out account)&&!string.IsNullOrEmpty(account))return account;
  return null;
 }
 // Account e-mail and subscription plan, set by the user per provider instance (or auto-discovered).
 // Kept in a small JSON file: { "<providerId>": { "email": "...", "plan": "Ultra" } }.
 static readonly object planGate=new object();
 static Dictionary<string,string[]> planCache=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
 static DateTime planWriteUtc=DateTime.MinValue;static long planLength=-1;static string planPathChecked="";
 public static string PlansPath{get{string h=Environment.GetEnvironmentVariable("T3CODE_HOME");if(string.IsNullOrWhiteSpace(h))h=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".t3");return Path.Combine(h,"t3-usage-plans.json");}}
 public static Dictionary<string,string[]> Plans(){
  lock(planGate){
   var map=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
   try{
    string path=PlansPath;
    var fi=new FileInfo(path);
    if(fi.Exists){
     if(path!=planPathChecked||fi.LastWriteTimeUtc!=planWriteUtc||fi.Length!=planLength){LoadPlans(path,map);planPathChecked=path;planWriteUtc=fi.LastWriteTimeUtc;planLength=fi.Length;planCache=map;}
     return planCache;
    }
    if(path!=planPathChecked){planPathChecked=path;planCache=map;}
   }catch(Exception e){Log.Error("Plans read",e);}
   return planCache.Count>0?planCache:map;
  }
 }
 static void LoadPlans(string path,Dictionary<string,string[]> into){
  string text=File.ReadAllText(path);
  var o=SimpleJson.ParseObject(text.TrimStart('\uFEFF'));
  if(o==null)return;
  foreach(var k in o.OrderedKeys){
   var e=o.GetObj(k);if(e==null)continue;
   string mail=e.GetString("email"),plan=e.GetString("plan");
   into[k]=new[]{mail==null?"":mail.Trim(),plan==null?"":plan.Trim()};
  }
 }
 public static string PlanOf(string id){
  if(id==null)return null;
  Antigravity.EnsureLoaded();
  var m=Plans();string[] v;
  if(m.TryGetValue(id,out v)&&v.Length>1&&!string.IsNullOrEmpty(v[1]))return v[1];
  string plan;
  if(livePlans.TryGetValue(id,out plan)&&!string.IsNullOrEmpty(plan))return plan;
  if(cachePlans.TryGetValue(id,out plan)&&!string.IsNullOrEmpty(plan))return plan;
  return null;
 }
 public Snapshot Current{get{return current;}}
 public double LastModelsMs;
 public DataCore(){Antigravity.EnsureLoaded();Home=Environment.GetEnvironmentVariable("T3CODE_HOME");if(string.IsNullOrWhiteSpace(Home))Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".t3");fullTimer=new BoundedRefresh(500,()=>Reload(false));activeTimer=new BoundedRefresh(900,()=>Reload(true));}
 internal static JsonObj Read(string p){using(var f=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))using(var s=new StreamReader(f))return SimpleJson.ParseObject(s.ReadToEnd().TrimStart('\uFEFF'));}
 internal static DateTime? Date(string s){DateTime d;return DateTime.TryParse(s,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out d)?(DateTime?)d:null;}
 internal static string Serialize(object o){return Json.Encode(o);}
  static object Normalize(object o){var j=o as JsonObj;if(j!=null)return j.Map.ToDictionary(k=>k.Key,k=>Normalize(k.Value));var a=o as System.Collections.Generic.List<object>;if(a!=null)return a.Select(Normalize).ToArray();return o;}
 static IEnumerable<JsonObj> Objects(JsonObj o,string key){return (o==null?new List<object>():o.GetArray(key)??new List<object>()).OfType<JsonObj>();}
 public void Start(){EnsureWatchers();Refresh();} /* T3 Code may create its folders after Batereai starts; every reload retries missing watchers. */ void EnsureWatchers(){if(disposed||watchers.Count>=2)return;string c=Path.Combine(Home,"caches"),u=Path.Combine(Home,"userdata");int n=watchers.Count;if(!watchers.Any(w=>w.Path==c))Watch(c,"*.json",false);if(!watchers.Any(w=>w.Path==u))Watch(u,"*",true);if(watchers.Count>n&&n>0)fullTimer.Signal();}
 void Watch(string path,string filter,bool user){if(!Directory.Exists(path))return;var w=new FileSystemWatcher(path,filter);w.NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.FileName|NotifyFilters.Size;FileSystemEventHandler h=(s,e)=>Schedule(e.Name,user);w.Changed+=h;w.Created+=h;w.Deleted+=h;w.Renamed+=(s,e)=>{Schedule(e.Name,user);Schedule(e.OldName,user);};w.Error+=(s,e)=>{Log.Error("Watcher",e.GetException());Refresh();};w.EnableRaisingEvents=true;watchers.Add(w);}
 void Schedule(string name,bool user){if(disposed)return;try{if(!user||name=="settings.json")fullTimer.Signal();else if(name=="statev2.sqlite-wal"||name=="statev2.sqlite")activeTimer.Signal();}catch(ObjectDisposedException){}}
 public void Refresh(){Refresh(null);}
 public void Refresh(Action completed){if(!disposed)ThreadPool.QueueUserWorkItem(o=>{try{Reload(false);}finally{if(completed!=null)completed();}});}
 public void SetThreadId(string id){string nextId=id??"";lock(gate){if(threadId==nextId)return;threadId=nextId;if(pickerOverride!=null&&pickerOverride.ThreadId!=nextId)pickerOverride=null;}if(!disposed)activeTimer.Signal();}
 public void RefreshActive(){if(!disposed)activeTimer.Signal();}
 public void SetProviderEnabled(string id,bool enabled){lock(gate){string path=Path.Combine(Home,"userdata","settings.json");var stamp=File.GetLastWriteTimeUtc(path);var settings=Read(path);var instances=settings.GetObj("providerInstances")??new JsonObj();var cfg=instances.GetObj(id)??new JsonObj();cfg.Set("enabled",enabled);instances.Set(id,cfg);settings.Set("providerInstances",instances);string temp=path+".t3usage.tmp";File.WriteAllText(temp,Serialize(Normalize(settings)));if(File.GetLastWriteTimeUtc(path)!=stamp){File.Delete(temp);throw new IOException("T3 settings changed. Try again.");}File.Replace(temp,path,path+".t3usage.bak");}if(enabled)ThreadPool.QueueUserWorkItem(_=>{Antigravity.RefreshNow();Refresh();});else Refresh();}
 static string SnapshotSig(Snapshot s){var meta=s.Providers.Select(p=>p.Id+":"+(AccountOf(p.Id)??"")+":"+(PlanOf(p.Id)??"")).ToArray();return Serialize(new {s.Providers,s.Active,s.LastModels,Meta=meta});}
 // T3 keeps draft-thread and cross-provider model switches in renderer memory until a turn is sent,
 // so keep Batereai's picker selection across reloads until the thread changes, SQLite updates, or T3's native picker changes it.
 public void SetSelectedModel(string provider,string slug){
  lock(gate){
   var p=current.Providers.FirstOrDefault(x=>x.Id==provider);
   var m=p==null?null:p.Models.FirstOrDefault(x=>x.Slug==slug);
   if(p==null||m==null)return;
   var a=current.Active;
   var baseDb=lastDbActive;
   string curThread=threadId??"";
   string activeThread=!string.IsNullOrEmpty(curThread)?curThread:(a!=null?a.ThreadId:"");
   bool useMeta=a!=null&&a.ThreadId==activeThread;
   pickerOverride=new PickerOverride(
    curThread,
    baseDb!=null?baseDb.ThreadId:"",
    baseDb!=null?baseDb.ProviderId:"",
    baseDb!=null?baseDb.ModelSlug:"",
    provider,slug,m.Name,DateTime.UtcNow);
   var nextActive=new Active(activeThread,useMeta?a.Title:"",provider,slug,m.Name,useMeta?a.Options:"[]",useMeta?a.RuntimeMode:null,"picker");
   current=new Snapshot(current.Providers,nextActive,current.LastModels);
   signature=SnapshotSig(current);
  }
  var h=SnapshotChanged;if(h!=null)h(this,EventArgs.Empty);
  RefreshActive();
 }
 public void ClearSelectedModel(){
  bool had;
  lock(gate){had=pickerOverride!=null;pickerOverride=null;}
  if(had)RefreshActive();
 }
 public void NotifyPickerName(string pickerName){
  if(string.IsNullOrEmpty(pickerName))return;
  bool cleared=false;
  lock(gate){
   var ov=pickerOverride;
   if(ov==null||(DateTime.UtcNow-ov.SetAtUtc).TotalMilliseconds<1500)return;
   int i=pickerName.IndexOf(", ",StringComparison.Ordinal);
   string displayed=(i>0?pickerName.Substring(0,i):pickerName).Trim();
   if(!string.Equals(displayed,ov.ModelName,StringComparison.OrdinalIgnoreCase)&&!string.Equals(displayed,ov.ModelSlug,StringComparison.OrdinalIgnoreCase)){
    pickerOverride=null;cleared=true;
   }
  }
  if(cleared)RefreshActive();
 }
 public Snapshot LoadOnce(){lock(gate){var s=Load();current=s;signature=SnapshotSig(s);return s;}}
 void Reload(bool activeOnly){if(disposed)return;try{lock(gate){if(disposed)return;EnsureWatchers();Snapshot next;if(activeOnly){var act=LoadActive(current.Providers);if(SameActiveFull(act,current.Active))return;next=new Snapshot(current.Providers,act,SameActive(act,current.Active)?(IDictionary<string,string>)current.LastModels:LoadLastModels());}else next=Load();string sig=SnapshotSig(next);if(sig==signature)return;signature=sig;current=next;}var h=SnapshotChanged;if(h!=null)h(this,EventArgs.Empty);}catch(Exception e){Log.Error("Reload",e);if(!disposed)try{fullTimer.Signal();}catch(ObjectDisposedException){}}}
 readonly Dictionary<string,Tuple<long,long,JsonObj>> jsonCache=new Dictionary<string,Tuple<long,long,JsonObj>>();
 JsonObj ReadCached(string path){var f=new FileInfo(path);if(!f.Exists)return new JsonObj();Tuple<long,long,JsonObj> old;if(jsonCache.TryGetValue(path,out old)&&old.Item1==f.LastWriteTimeUtc.Ticks&&old.Item2==f.Length)return old.Item3;var value=Read(path);jsonCache[path]=Tuple.Create(f.LastWriteTimeUtc.Ticks,f.Length,value);return value;}
 Snapshot Load(){
 var settings=ReadCached(Path.Combine(Home,"userdata","settings.json"))??new JsonObj();var instances=settings.GetObj("providerInstances")??new JsonObj();var prefs=settings.GetObj("providerModelPreferences")??new JsonObj();
 var order=new List<string>{"codex","claudeAgent"};order.AddRange(instances.OrderedKeys.Where(k=>!order.Contains(k)));var orderSet=new HashSet<string>(order,StringComparer.OrdinalIgnoreCase);var providers=new List<Provider>();
 var nextCacheAccounts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 var nextCachePlans=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 foreach(var file in Directory.Exists(Path.Combine(Home,"caches"))?Directory.GetFiles(Path.Combine(Home,"caches"),"*.json"):new string[0]){
 try{string fn=Path.GetFileNameWithoutExtension(file);if(!orderSet.Contains(fn))continue;
 var raw=ReadCached(file);var d=raw.GetObj("data")??raw;string id=d.GetString("instanceId")??fn,driver=d.GetString("driver")??id;
 var cfg=instances.GetObj(id);if(!orderSet.Contains(id))continue;
 var auth=d.GetObj("auth")??raw.GetObj("auth");
 if(auth!=null){
  string em=(auth.GetString("email")??"").Trim();if(em!="")nextCacheAccounts[id]=em;
  foreach(string fk in new[]{"plan","tier","subscriptionType","accountType","label"}){string pl=Antigravity.NormalizePlan(auth.GetString(fk));if(pl!=""){nextCachePlans[id]=pl;break;}}
  if(!nextCachePlans.ContainsKey(id)){string at=(auth.GetString("type")??"").Trim().ToLowerInvariant();if(at=="apikey"||at=="api_key"||at=="gemini-api-key")nextCachePlans[id]="API";else if(at=="oauth-business")nextCachePlans[id]="Enterprise";}
 }
 var ul=raw.GetObj("usageLimits")??d.GetObj("usageLimits");DateTime? stamp=Date(ul==null?null:ul.GetString("checkedAt"))??Date(d.GetString("checkedAt"));
 var wins=Objects(ul,"windows").Select(w=>new UsageWindow(w.GetString("id")??"",w.GetString("label")??w.GetString("id"),w.GetString("kind")??"other",w.GetDouble("usedPercent")??0,Date(w.GetString("resetsAt")),w.GetString("detail"),w.GetBool("dateOnly")==true,w.GetBool("monthly")==true)).ToList();
 // T3 stopped reporting Antigravity quota; use the fresher of T3's cache or Batereai's direct probe.
 List<UsageWindow> live;if(driver=="antigravity"){if(liveAntigravity.TryGetValue(id,out live)&&live!=null&&live.Count>0){DateTime lst;DateTime? liveAt=liveStamps.TryGetValue(id,out lst)?(DateTime?)lst:null;if(wins.Count==0||!stamp.HasValue||(liveAt.HasValue&&liveAt.Value>=stamp.Value)){wins=live;stamp=liveAt??DateTime.UtcNow;}}}
 if(id=="kiro"){var k=Kiro.Load();if(k!=null){string kp=Antigravity.NormalizePlan(k.GetString("plan"));if(kp!="")nextCachePlans[id]=kp;var kt=Date(k.GetString("checkedAt"));if(kt.HasValue&&(wins.Count==0||!stamp.HasValue||kt>stamp)){stamp=kt;wins=new List<UsageWindow>{new UsageWindow("credits","Credits","monthly",k.GetDouble("percent")??0,Date(k.GetString("resetsAt")),k.GetString("detail"),true,true)};}}}
 var hidden=new HashSet<string>(((prefs.GetObj(id)??new JsonObj()).GetArray("hiddenModels")??new List<object>()).OfType<string>(),StringComparer.OrdinalIgnoreCase);
 var models=Objects(d,"models").Where(m=>!hidden.Contains(m.GetString("slug")??"")).Select(m=>new UsageModel(m.GetString("slug"),m.GetString("name")??m.GetString("slug"),Serialize(m.GetObj("capabilities")))).ToList();
 string label=(cfg==null?null:cfg.GetString("displayName"))??d.GetString("displayName")??(driver=="claudeAgent"?"Claude":id=="codex"?"Codex":id);
 string[] ds={"codex","claudeAgent","antigravity","kiro","cursor","opencode","pi","muse"},colors={"#F5F5F5","#D97757","#8C7BD1","#9046FF","#8B8B8B","#5B9BBD","#4D9F8A","#0866FF"};int ix=Array.IndexOf(ds,driver);
 var provider=new Provider(id,driver,label,ix<0?"#F5F5F5":colors[ix],order.IndexOf(id),stamp,models,wins);provider.Enabled=cfg!=null&&cfg.GetBool("enabled").HasValue?cfg.GetBool("enabled").Value:d.GetBool("enabled")==true;providers.Add(provider);
 }catch(Exception e){Log.Error("Cache "+Path.GetFileName(file),e);}}
 cacheAccounts=nextCacheAccounts;cachePlans=nextCachePlans;
 providers=providers.OrderBy(p=>p.Order).ThenBy(p=>p.Id).ToList();var active=LoadActive(providers);return new Snapshot(providers,active,LoadLastModels());
 }
 static bool SameActive(Active a,Active b){if(a==null||b==null)return a==b;return a.ThreadId==b.ThreadId&&a.ProviderId==b.ProviderId&&a.ModelSlug==b.ModelSlug;}
 static bool SameActiveFull(Active a,Active b){if(a==null||b==null)return a==b;return a.ThreadId==b.ThreadId&&a.Title==b.Title&&a.ProviderId==b.ProviderId&&a.ModelSlug==b.ModelSlug&&a.ModelName==b.ModelName&&a.Options==b.Options&&a.RuntimeMode==b.RuntimeMode&&a.Source==b.Source;}
 // Model of each provider instance's most recently visited eligible thread (same eligibility as LoadActive).
 // Re-read on full reloads and when the active thread or model changes, not on every WAL write.
 Dictionary<string,string> LoadLastModels(){
  var map=new Dictionary<string,string>();var sw=System.Diagnostics.Stopwatch.StartNew();
  try{
   string db=Path.Combine(Home,"userdata","statev2.sqlite");
   var rows=Sqlite.QueryRows(db,"SELECT coalesce(json_extract(payload_json,'$.modelSelection.instanceId'),provider_instance_id) AS inst,json_extract(payload_json,'$.modelSelection.model'),max(coalesce(json_extract(payload_json,'$.lastVisitedAt'),json_extract(payload_json,'$.updatedAt'),updated_at)) FROM orchestration_v2_projection_threads WHERE deleted_at IS NULL AND archived_at IS NULL AND thread_id NOT LIKE 'thread:delegated-task:%' AND coalesce(json_extract(payload_json,'$.lineage.relationshipToParent'),'')!='subagent' GROUP BY inst ORDER BY inst",3,500);
   foreach(var r in rows)if(!string.IsNullOrEmpty(r[0])&&!string.IsNullOrEmpty(r[1])&&!map.ContainsKey(r[0]))map[r[0]]=r[1];
  }catch(Exception e){Log.Error("Last models",e);}
  LastModelsMs=sw.Elapsed.TotalMilliseconds;if(LastModelsMs>100)Log.Info("Last models query "+LastModelsMs.ToString("0",CultureInfo.InvariantCulture)+" ms");
  return map;
 }
 Active LoadActive(IEnumerable<Provider> providers){
  var dbActive=LoadActiveFromDb(providers);
  lastDbActive=dbActive;
  return ApplyPickerOverride(dbActive,providers);
 }
 Active ApplyPickerOverride(Active dbActive,IEnumerable<Provider> providers){
  var ov=pickerOverride;
  if(ov==null)return dbActive;
  string curThread=threadId??"";
  if(ov.ThreadId!=curThread){pickerOverride=null;return dbActive;}
  if(dbActive!=null){
   bool exactUrl=!string.IsNullOrEmpty(curThread)&&dbActive.Source=="url"&&dbActive.ThreadId==curThread;
   bool sameAsOverride=dbActive.ProviderId==ov.ProviderId&&dbActive.ModelSlug==ov.ModelSlug;
   if(exactUrl&&(sameAsOverride||dbActive.ProviderId!=ov.DbProviderId||dbActive.ModelSlug!=ov.DbModelSlug)){
    pickerOverride=null;return dbActive;
   }
   if(string.IsNullOrEmpty(curThread)&&(dbActive.ThreadId!=ov.DbThreadId||dbActive.ProviderId!=ov.DbProviderId||dbActive.ModelSlug!=ov.DbModelSlug)){
    pickerOverride=null;return dbActive;
   }
  }
  var p=providers.FirstOrDefault(x=>x.Id==ov.ProviderId);
  var m=p==null?null:p.Models.FirstOrDefault(x=>x.Slug==ov.ModelSlug);
  string modelName=m!=null?m.Name:ov.ModelName;
  bool useDbMeta=dbActive!=null&&(string.IsNullOrEmpty(curThread)||dbActive.ThreadId==curThread);
  string actThread=!string.IsNullOrEmpty(curThread)?curThread:(dbActive!=null?dbActive.ThreadId:"");
  return new Active(actThread,useDbMeta?dbActive.Title:"",ov.ProviderId,ov.ModelSlug,modelName,useDbMeta?dbActive.Options:"[]",useDbMeta?dbActive.RuntimeMode:null,"picker");
 }
 Active LoadActiveFromDb(IEnumerable<Provider> providers){
 string db=Path.Combine(Home,"userdata","statev2.sqlite");var rows=new List<ThreadRow>();string source="lastVisitedAt";
 // Explicit URL id bypasses ranking while retaining archived/deleted/subagent filtering.
 if(!string.IsNullOrEmpty(threadId)){var a=Sqlite.QuerySingleRow(db,"SELECT thread_id,title,provider_instance_id,updated_at,payload_json FROM orchestration_v2_projection_threads WHERE deleted_at IS NULL AND archived_at IS NULL AND thread_id NOT LIKE 'thread:delegated-task:%' AND coalesce(json_extract(payload_json, '$.lineage.relationshipToParent'), '') != 'subagent' AND thread_id='"+threadId.Replace("'","''")+"' LIMIT 1",5);if(a!=null){rows=new List<ThreadRow>{new ThreadRow{ThreadId=a[0],Title=a[1],ProviderInstanceId=a[2],UpdatedAt=a[3],PayloadJson=a[4]}};source="url";}}
 // The visible T3 window's URL identifies its thread. Another window may have a
 // newer lastVisitedAt, but that must not replace the model shown in this picker.
 if(rows.Count==0){rows=Sqlite.QueryRecentThreads(db,1);source="lastVisitedAt";}
 foreach(var r in rows){var payload=SimpleJson.ParseObject(r.PayloadJson)??new JsonObj();if(r.ThreadId.StartsWith("thread:delegated-task:")||(payload.GetObj("lineage")??new JsonObj()).GetString("relationshipToParent")=="subagent")continue;var sel=payload.GetObj("modelSelection")??new JsonObj();string id=sel.GetString("instanceId")??r.ProviderInstanceId,slug=sel.GetString("model");var p=providers.FirstOrDefault(x=>x.Id==id);var m=p==null?null:p.Models.FirstOrDefault(x=>x.Slug==slug);return new Active(r.ThreadId,r.Title,id,slug,m==null?slug:m.Name,Serialize(sel.GetArray("options")??new List<object>()),payload.GetString("runtimeMode"),source);}
 return null;
 }
 public void Dispose(){disposed=true;fullTimer.Dispose();activeTimer.Dispose();foreach(var w in watchers)w.Dispose();}
}}
