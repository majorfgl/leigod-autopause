using System;
using System.IO;
using System.Collections.Generic;
using System.Text;

namespace LeigodAutoPause {
 static partial class Program {
  // This snapshot only schedules diagnostics. Installation always validates the signed bundle.
  static string FileSnapshot(IEnumerable<string> paths){
   var text=new StringBuilder();
   foreach(string path in paths){
    var file=new FileInfo(path);
    text.Append(path).Append('|');
    if(file.Exists)text.Append(file.Length).Append(':').Append(file.LastWriteTimeUtc.Ticks);
    else text.Append("missing");
    text.AppendLine();
   }
   return text.ToString();
  }

  static string MaintenanceSnapshot(string root,string stamp){
   var files=new List<string>();
   string dir=PluginDir(root);
   files.Add(DiscoverMount(root).PackagePath);
   files.Add(Path.Combine(root,"leigod.exe"));
   files.Add(Path.Combine(dir,"client-profile.json"));
   files.Add(StateFile(root));
   foreach(string folder in new[]{dir,Base}){
    foreach(string file in new[]{"release.json","release.sig","雷神自动暂停.exe","plugin-hashes.txt"})
     files.Add(Path.Combine(folder,file));
    string plugin=Path.Combine(folder,"plugin");
    RejectLink(folder);RejectLink(plugin);
    if(Directory.Exists(plugin))files.AddRange(Directory.GetFiles(plugin,"*.cjs"));
   }
   files.Sort(StringComparer.OrdinalIgnoreCase);
   return stamp+FileSnapshot(files);
  }

  sealed class RepairScan {
   string lastSnapshot;
   bool result;
   DateTime checkedAt;
   public void Reset(){lastSnapshot=null;}
   public bool Needed(string snapshot,DateTime now,Func<bool> inspect){
    if(lastSnapshot!=null&&lastSnapshot==snapshot&&now>=checkedAt&&now-checkedAt<TimeSpan.FromMinutes(5))return result;
    Reset();
    result=inspect();
    lastSnapshot=snapshot;
    checkedAt=now;
    return result;
   }
  }
  static bool DeferGameMaintenance(bool playing,RepairScan scan){
   if(!playing)return false;
   scan.Reset();
   return true;
  }
 }
}
