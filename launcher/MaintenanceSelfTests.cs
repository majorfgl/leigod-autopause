using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.IO.Compression;
namespace LeigodAutoPause {
 static partial class Program {
  static void MaintenanceSelfTest(string[] args){
   var passed=new List<string>();string fixture=Path.Combine(Path.GetTempPath(),"leigod-maintenance-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(fixture);
   if(DevelopmentBuild)FixtureCacheRoot=Path.Combine(fixture,"cache");
   Action<string,Action> test=(name,action)=>{action();passed.Add(name);};
   Action<Action,string> rejected=(action,text)=>{try{action();}catch(Exception e){if(text==null||e.Message.Contains(text))return;throw new Exception("Unexpected rejection: "+e.Message);}throw new Exception("Expected rejection.");};
   test("signed-bundle",()=>VerifyBundle(Base));
   test("trailing-separator-does-not-trigger-self-handover",()=>{if(!Same(Base,Base.TrimEnd('\\','/')))throw new Exception("Directory identity differs.");});
   test("inherited-preview-is-cleared",()=>{if(Environment.GetEnvironmentVariable("LEIGOD_AUTOPAUSE_PREVIEW")!=null)throw new Exception("Preview flag leaked into normal launch.");});
   test("watcher-starts-during-client-replacement",()=>{if(!Same(WatchRoot(fixture),fixture))throw new Exception("Watcher requires client files to exist.");});
   test("operations-are-mutually-exclusive",()=>{bool entered=false;using(var gate=new System.Threading.Mutex(false,MutexName(fixture)+"-operation")){gate.WaitOne();var worker=new System.Threading.Thread(()=>WithOperation(fixture,()=>entered=true));worker.Start();System.Threading.Thread.Sleep(150);if(entered)throw new Exception("Operation lock bypassed.");gate.ReleaseMutex();if(!worker.Join(5000)||!entered)throw new Exception("Operation did not resume.");}});
   byte[] manifest=File.ReadAllBytes(Path.Combine(Base,"release.json"));string sig=File.ReadAllText(Path.Combine(Base,"release.sig"));
   test("manifest-tampering",()=>{var b=(byte[])manifest.Clone();b[0]^=1;rejected(()=>VerifySigned(b,sig),"签名");});
   test("signature-tampering",()=>{var b=Convert.FromBase64String(sig);b[0]^=1;rejected(()=>VerifySigned(manifest,Convert.ToBase64String(b)),"签名");});
   foreach(var value in new[]{"../outside","C:/outside","/outside","a\\b","file:stream","a./b","a /b"}){string v=value;test("unsafe-path-"+passed.Count,()=>rejected(()=>Within(fixture,v),null));}
   test("HTTPS-required",()=>rejected(()=>Https("http://updates.invalid/feed.json"),"HTTPS"));
   test("file-feed-rejected",()=>rejected(()=>Https("file:///C:/feed.json"),"HTTPS"));
   test("URL-credentials-rejected",()=>rejected(()=>Https("https://user:fixture@updates.invalid/feed.json"),"HTTPS"));
   test("URL-fragment-rejected",()=>rejected(()=>Https("https://updates.invalid/feed.json#fragment"),"HTTPS"));
   test("HTTPS-valid",()=>Https("https://updates.invalid/feed.json"));
   test("default-public-feed",()=>{if(Settings(fixture).feedUrl!=DefaultFeedUrl)throw new Exception("Default feed missing.");});
   test("blank-feed-remains-disabled",()=>{SaveSettings(fixture,new MaintenanceSettings{feedUrl="",autoUpdate=false});var s=Settings(fixture);if(s.feedUrl!=""||s.autoUpdate)throw new Exception("Explicit opt-out overridden.");});
   test("no-feed-explicit",()=>{if(!CheckUpdates(fixture).Contains("尚未配置"))throw new Exception("Missing no-feed status.");});
   test("launch-trial-does-not-quarantine-updated-client",()=>{
    var trial=new LaunchTrial{fingerprint="old"};
    if(SameLaunchTarget(trial,"new",false)||SameLaunchTarget(trial,"old",true)||!SameLaunchTarget(trial,"old",false))
     throw new Exception("Launch trial must match an intact target.");
   });
   test("startup-repair-only-after-upgrade",()=>{
    var age=TimeSpan.FromSeconds(12);
    if(!StartupUpdate("11.3.3.5","11.3.3.6",age,false,false))throw new Exception("Startup update missed.");
    foreach(var old in new[]{"11.3.3.6","11.3.3.7","unknown",null})
     if(StartupUpdate(old,"11.3.3.6",age,false,false))throw new Exception("Unexpected restart offer.");
   });
   test("startup-repair-skips-running-game-or-healthy-client",()=>{
    if(StartupUpdate("1.0","1.1",TimeSpan.Zero,true,false)||StartupUpdate("1.0","1.1",TimeSpan.Zero,false,true))
     throw new Exception("Client in use.");
   });
   test("startup-repair-bounded-window",()=>{
    foreach(var seconds in new[]{-1,90,600})
     if(StartupUpdate("1.0","1.1",TimeSpan.FromSeconds(seconds),false,false))throw new Exception("Stale startup.");
   });
   test("restart-requires-consent-and-current-window",()=>{
    int attempts=0;
    Func<bool> close=()=>{attempts++;return true;};
    if(RestartApproved(false,true,close)||RestartApproved(true,false,close)||attempts!=0)
     throw new Exception("Unexpected close request.");
    if(!RestartApproved(true,true,close)||attempts!=1||RestartApproved(true,true,()=>false))
     throw new Exception("Close request result ignored.");
   });
   test("unchanged-files-skip-repeated-checks",()=>{
    var scan=new RepairScan();int checks=0;var now=DateTime.UtcNow;
    for(int i=0;i<20;i++)scan.Needed("same",now.AddSeconds(i*15),()=>{checks++;return false;});
    if(checks!=1||!scan.Needed("same",now.AddMinutes(5),()=>true))throw new Exception("Unexpected verification cadence.");
   });
   test("file-changes-trigger-fresh-check",()=>{
    string file=Path.Combine(fixture,"snapshot.txt");
    var files=new[]{file};var scan=new RepairScan();var now=DateTime.UtcNow;
    File.WriteAllText(file,"one");
    scan.Needed(FileSnapshot(files),now,()=>false);
    File.SetLastWriteTimeUtc(file,now.AddMinutes(-1));
    if(!scan.Needed(FileSnapshot(files),now,()=>true))throw new Exception("Timestamp change missed.");
    File.Delete(file);
    if(scan.Needed(FileSnapshot(files),now,()=>false))throw new Exception("Deletion missed.");
   });
   test("game-skips-inspection-and-rechecks-after-exit",()=>{
    var scan=new RepairScan();var now=DateTime.UtcNow;
    scan.Needed("same",now,()=>false);
    for(int i=0;i<40;i++)if(!DeferGameMaintenance(true,scan))throw new Exception("Game not protected.");
    if(DeferGameMaintenance(false,scan)||!scan.Needed("same",now,()=>true))throw new Exception("Missing post-game check.");
   });
   test("failed-inspection-never-cached",()=>{
    var scan=new RepairScan();var now=DateTime.UtcNow;
    rejected(()=>scan.Needed("same",now,()=>{throw new IOException("busy");}),"busy");
    if(!scan.Needed("same",now,()=>true))throw new Exception("Transient error cached.");
   });
   test("normal-maintenance-cadence",()=>{
    int ticks=0;
    WaitForMaintenance(false,()=>false,()=>true,()=>{},()=>ticks++);
    if(ticks!=15)throw new Exception("Normal cadence changed.");
   });
   test("repair-wakes-after-last-client-exit",()=>{
    int clients=3,ticks=0;
    WaitForMaintenance(true,()=>false,()=>clients>0,()=>clients--,()=>ticks++);
    if(clients!=0||ticks!=0)throw new Exception("Missed exit.");
   });
   test("repair-exit-handle-fallback",()=>{
    int ticks=0;
    WaitForMaintenance(true,()=>false,()=>ticks==0,()=>{throw new InvalidOperationException();},()=>ticks++);
    if(ticks!=1)throw new Exception("Expected a single fallback wait.");
   });
   test("repair-wait-cancellable",()=>{
    int polls=0;
    WaitForMaintenance(true,()=>polls==2,()=>true,()=>polls++,()=>{});
    if(polls!=2)throw new Exception("Stop ignored.");
   });
   test("repair-notice-once-per-incident",()=>{
    string session="";
    if(!MarkRepairNotice(fixture,"repair-a",ref session))throw new Exception("First repair notice missing.");
    for(int i=0;i<10;i++)if(MarkRepairNotice(fixture,"repair-a",ref session))throw new Exception("Repeated scan would show another notice.");
   });
   test("repair-notice-survives-watcher-restart",()=>{
    string session="";
    if(MarkRepairNotice(fixture,"repair-a",ref session))throw new Exception("Watcher restart would repeat the same notice.");
   });
   test("repair-notice-for-new-client-change",()=>{
    string session="repair-a";
    if(!MarkRepairNotice(fixture,"repair-b",ref session))throw new Exception("Changed client did not receive a new notice.");
   });
   test("repair-notice-resets-after-recovery",()=>{
    string session="repair-b";
    ClearRepairNotice(fixture,ref session);
    if(session!=""||File.Exists(RepairNoticeFile(fixture)))throw new Exception("Recovered state retained its notice marker.");
    if(!MarkRepairNotice(fixture,"repair-b",ref session))throw new Exception("A later repair incident would be suppressed.");
   });
   test("repair-notice-recovers-from-invalid-marker",()=>{
    File.WriteAllText(RepairNoticeFile(fixture),"invalid-json");string session="";
    if(!MarkRepairNotice(fixture,"repair-c",ref session))throw new Exception("Corrupt notice marker suppressed notification.");
    if(Json.Deserialize<RepairNotice>(File.ReadAllText(RepairNoticeFile(fixture))).key!="repair-c")throw new Exception("Corrupt notice marker was not replaced.");
   });
   test("repair-notice-cache-failure-is-nonfatal",()=>{
    string root=Path.Combine(fixture,"notice-cache-failure"),session="";
    EnsureHome(root);Directory.CreateDirectory(RepairNoticeFile(root));
    if(!MarkRepairNotice(root,"repair-d",ref session))throw new Exception("Cache failure suppressed first notice.");
    if(MarkRepairNotice(root,"repair-d",ref session))throw new Exception("Cache failure caused repeated notices.");
    ClearRepairNotice(root,ref session);
   });
   test("GitHub-asset-redirect",()=>{if(!AllowedRedirect(new Uri("https://github.com/owner/repo/releases/download/v1/file.zip"),new Uri("https://release-assets.githubusercontent.com/test")))throw new Exception("GitHub CDN rejected.");});
   test("same-host-redirect",()=>{if(!AllowedRedirect(new Uri("https://updates.example/a"),new Uri("https://updates.example/b")))throw new Exception("Same-host redirect rejected.");});
   test("foreign-host-redirect-rejected",()=>{if(AllowedRedirect(new Uri("https://updates.example/a"),new Uri("https://untrusted.example/b")))throw new Exception("Foreign redirect accepted.");});
   test("lookalike-host-redirect-rejected",()=>{if(AllowedRedirect(new Uri("https://github.com/a"),new Uri("https://release-assets.githubusercontent.com.evil.example/b")))throw new Exception("Lookalike host accepted.");});
   test("redirect-HTTPS-required",()=>rejected(()=>AllowedRedirect(new Uri("https://github.com/a"),new Uri("http://release-assets.githubusercontent.com/b")),"HTTPS"));
   byte[] archive=File.ReadAllBytes(Arg(args,"--zip"));string valid=null;
   test("signed-ZIP",()=>{valid=StageZip(fixture,archive);VerifyBundle(valid,true);});
   test("ZIP-path-traversal",()=>rejected(()=>StageZip(fixture,TestZip("../outside",new byte[]{1},0)),"路径"));
   test("ZIP-link-rejected",()=>rejected(()=>StageZip(fixture,TestZip("link",new byte[]{1},0xA000<<16)),"结构"));
   test("ZIP-size-limit",()=>rejected(()=>StageZip(fixture,TestZip("oversize",new byte[17*1024*1024],0)),"结构"));
   test("ZIP-unsigned-outer-file",()=>{using(var stream=new MemoryStream()){stream.Write(archive,0,archive.Length);using(var zip=new ZipArchive(stream,ZipArchiveMode.Update,true)){using(var output=zip.CreateEntry("unsigned.txt").Open())output.WriteByte(1);}rejected(()=>StageZip(fixture,stream.ToArray()),"清单目录");}});
   test("ZIP-payload-tampering",()=>{using(var stream=new MemoryStream()){stream.Write(archive,0,archive.Length);using(var zip=new ZipArchive(stream,ZipArchiveMode.Update,true)){ZipArchiveEntry target=null;foreach(var e in zip.Entries)if(e.FullName.EndsWith("/plugin/core.cjs")){target=e;break;}if(target==null)throw new Exception("No fixture payload.");string name=target.FullName;target.Delete();using(var output=zip.CreateEntry(name).Open())output.WriteByte(1);}rejected(()=>StageZip(fixture,stream.ToArray()),"校验");}});
   var stateFolder=PluginDir(fixture);Directory.CreateDirectory(stateFolder);
   test("same-version-replay-rejected",()=>{File.WriteAllText(StateFile(fixture),Json.Serialize(new State{Root=fixture,Version=ToolVersion}));rejected(()=>QueueBundle(fixture,valid),"降级");});
   test("older-version-rejected",()=>{File.WriteAllText(StateFile(fixture),Json.Serialize(new State{Root=fixture,Version="99.0.0"}));rejected(()=>QueueBundle(fixture,valid),"降级");});
   test("health-rejects-missing",()=>{if(Healthy(fixture))throw new Exception("Unverified health accepted.");});
   test("automatic-install-respects-uninstall-marker",()=>{File.WriteAllText(Path.Combine(fixture,"leigod.exe"),"fixture");File.WriteAllText(Path.Combine(fixture,"resources/app.asar"),"fixture");File.WriteAllText(Path.Combine(CacheHome(fixture),"disabled"),"fixture");bool saved=AutomaticInstall;try{AutomaticInstall=true;rejected(()=>Install(fixture,false),"维护已停止");}finally{AutomaticInstall=saved;}});
   test("signed-feed",()=>{var feed=ReadFeed(File.ReadAllBytes(Arg(args,"--feed-fixture")));if(feed.releases.Length!=1||feed.releases[0].version!=ToolVersion)throw new Exception("Feed mismatch.");});
   test("feed-tampering",()=>{var env=Json.Deserialize<Envelope>(File.ReadAllText(Arg(args,"--feed-fixture")));var b=Convert.FromBase64String(env.payload);b[0]^=1;env.payload=Convert.ToBase64String(b);rejected(()=>ReadFeed(Encoding.UTF8.GetBytes(Json.Serialize(env))),"签名");});
   AdaptiveSelfTests(fixture,passed);
   string report=Arg(args,"--output");if(report!=null)File.WriteAllText(report,Json.Serialize(new{ok=true,count=passed.Count,passed}),new UTF8Encoding(false));
  }
  static byte[] TestZip(string name,byte[] bytes,int attributes){using(var stream=new MemoryStream()){using(var archive=new ZipArchive(stream,ZipArchiveMode.Create,true)){var entry=archive.CreateEntry(name);entry.ExternalAttributes=attributes;using(var output=entry.Open())output.Write(bytes,0,bytes.Length);}return stream.ToArray();}}
 }
}
