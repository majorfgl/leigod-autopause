using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LeigodAutoPause {
 static partial class Program {
  static bool StartupUpdate(string previous,string current,TimeSpan age,bool game,bool healthy){
   Version before,after;
   return !game&&!healthy&&age>=TimeSpan.Zero&&age<TimeSpan.FromSeconds(90)
    &&Version.TryParse(previous,out before)&&Version.TryParse(current,out after)&&after>before;
  }

  static bool StartupBusy(string root){
   return !MaintenanceNotices||!Environment.UserInteractive||!Settings(root).autoRepair
    ||File.Exists(Path.Combine(CacheHome(root),"disabled"))
    ||File.Exists(Path.Combine(CacheHome(root),"pending.txt"))
    ||Process.GetProcessesByName("TslGame").Length!=0;
  }

  static Process StartupWindow(string root){
   Process found=null;
   var processes=Process.GetProcessesByName("leigod");
   try{
    foreach(var p in processes){
     if(p.MainWindowHandle==IntPtr.Zero)continue;
     string path=ImagePath(p);
     if(path==null||!Same(path,Path.Combine(root,"leigod.exe")))continue;
     if(found!=null){found=null;break;}
     found=p;
    }
    return found;
   }finally{foreach(var p in processes)if(p!=found)p.Dispose();}
  }

  static Process WaitForStartupWindow(string root,string stamp){
   for(int i=0;i<20;i++){
    if(!ClientRunning(root)||StartupBusy(root)||ClientStamp(root)!=stamp)return null;
    var window=StartupWindow(root);
    if(window!=null)return window;
    System.Threading.Thread.Sleep(250);
   }
   return null;
  }

  static bool ConfirmRestart(string version,Func<bool> valid){
   using(var dialog=new Form())
   using(var timer=new System.Windows.Forms.Timer{Interval=500}){
    dialog.Text="雷神自动暂停";
    dialog.AutoScaleDimensions=new SizeF(96,96);
    dialog.Font=SystemFonts.MessageBoxFont;
    dialog.AutoScaleMode=AutoScaleMode.Dpi;
    dialog.ClientSize=new Size(438,186);
    dialog.FormBorderStyle=FormBorderStyle.FixedDialog;
    dialog.StartPosition=FormStartPosition.CenterScreen;
    dialog.MaximizeBox=dialog.MinimizeBox=false;
    dialog.Controls.Add(new Label{Text="雷神已更新到 "+version+"，自动暂停需要修复",AutoSize=true,Left=20,Top=18});
    dialog.Controls.Add(new Label{Text="修复需要重启雷神，可能中断加速。请先确认计费已暂停。正在游戏或下载时，可以稍后再处理。\r\n\r\n如果雷神只缩到托盘，请从雷神菜单选择“退出”。",Left=20,Top=48,Width=400,Height=85});
    var later=new Button{Text="稍后处理",DialogResult=DialogResult.Cancel,Left=158,Top=139,Width=103,Height=32};
    var now=new Button{Text="立即修复并重启",DialogResult=DialogResult.OK,Left=271,Top=139,Width=145,Height=32};
    dialog.Controls.AddRange(new Control[]{later,now});
    dialog.CancelButton=later;
    dialog.ActiveControl=later;
    var elapsed=Stopwatch.StartNew();
    timer.Tick+=(sender,args)=>{
     try{if(elapsed.Elapsed.TotalSeconds<60&&valid())return;}catch{}
     dialog.DialogResult=DialogResult.Cancel;
    };
    timer.Start();
    return dialog.ShowDialog()==DialogResult.OK;
   }
  }

  static bool SameRestartTarget(string root,Process client,string stamp){
   return !client.HasExited&&!StartupBusy(root)&&!Healthy(root)&&ClientStamp(root)==stamp
    &&Same(ImagePath(client),Path.Combine(root,"leigod.exe"));
  }

  // A confirmation is scoped to this window and this update. Never persist restart consent.
  static bool OfferStartupRepair(string root,string stamp,out bool handled){
   handled=false;
   try{
    if(StartupBusy(root))return false;
    var previous=Json.Deserialize<ClientProfile>(File.ReadAllText(Path.Combine(PluginDir(root),"client-profile.json")));
    var version=File.ReadAllText(Path.Combine(root,"version_f.txt")).Trim();
    if(!StartupUpdate(previous.clientVersion,version,TimeSpan.Zero,false,false))return false;
    using(var client=WaitForStartupWindow(root,stamp)){
     if(client==null||!StartupUpdate(previous.clientVersion,version,DateTime.UtcNow-client.StartTime.ToUniversalTime(),false,Healthy(root)))return false;
     var handle=client.MainWindowHandle;
     Func<bool> valid=()=>SameRestartTarget(root,client,stamp);

     if(!valid())return false;
     bool confirmed=ConfirmRestart(version,valid);
     if(!confirmed){handled=true;return false;}
     client.Refresh();
     if(!valid()||handle!=client.MainWindowHandle||!NeedsRepair(root)||Quarantined(root,Base))return false;
     ValidateClient(root);
     if(!RestartApproved(confirmed,valid(),()=>client.CloseMainWindow()))return false;
     var clock=Stopwatch.StartNew();
     bool reminded=false;
     while(ClientRunning(root)){
      if(StartupBusy(root)||clock.Elapsed.TotalSeconds>=60||ClientStamp(root)!=stamp)return false;
      using(var current=StartupWindow(root)){
       if(current!=null&&current.Id!=client.Id)return false;
      }
      if(!reminded&&clock.Elapsed.TotalSeconds>=3){
       reminded=true;
       RepairAlert("如果雷神缩到了托盘，请在一分钟内从雷神菜单选择“退出”，完整退出后将自动修复并重新启动。","正在等待雷神退出",false);
      }
      WaitForClientChange(root);
     }
     return CanResumeStartup(root,stamp);
    }
   }catch{return false;}
  }

  static bool RepairStillNeeded(string root,string stamp){
   if(!Settings(root).autoRepair||File.Exists(Path.Combine(CacheHome(root),"disabled"))
      ||File.Exists(Path.Combine(CacheHome(root),"pending.txt"))
      ||Process.GetProcessesByName("TslGame").Length!=0||ClientRunning(root))return false;
   return ClientStamp(root)==stamp&&!Quarantined(root,Base)&&NeedsRepair(root);
  }

  static bool RestartApproved(bool confirmed,bool stillValid,Func<bool> requestClose){
   return confirmed&&stillValid&&requestClose();
  }

  static bool CanResumeStartup(string root,string stamp){
   return !StartupBusy(root)&&!ClientRunning(root)&&ClientStamp(root)==stamp&&!Quarantined(root,Base);
  }
 }
}
