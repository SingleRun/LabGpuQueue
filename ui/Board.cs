using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LabQueue
{
    // This type deliberately omits payload, account identity, arbitrary file paths for logs
    // and the service's internal worker operations.
    public sealed class DesktopAction
    {
        public string op,id,command,cwd,name,instance,kind;
        public int minutes,pid,seq,year,sidebar;
        public int? revision,expectedAttempt;
        public int position;
        public int? expectedPosition,personalLimit,previousPersonalLimit;
        public bool? queuePaused,continueOnFailure,expectedPersonal;
        public DesktopAction[] items;
        public PushSpec push;
        public string[] taskIds;
        public string target,ticketId,search,cursor;
        public int offset;
        public bool favorite,isDefault,savedOnly,confirmImmediate,rearm,confirmDuplicate;
        public bool? pushPaused;
        public bool confirmStop;
        public bool? expectedCommandRunning;
        public string expectedPauseUntil;
        public int pauseMinutes,renewWindowMinutes,previousPauseMinutes,previousRenewWindowMinutes;
        public bool showTerminal=true;
        public MailSelection notify;
        public string address,mailSecret,verification;
        public string draft,due,guideText;
        public bool desktopOnly;
        public KernelSample[] kernels;
    }

    public sealed partial class Board : Form
    {
        const string Home="https://labqueue.invalid/";
        const string Policy="default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; "+
            "img-src 'self' data:; font-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        readonly WebView2 web=new WebView2 {Dock=DockStyle.Fill,AllowExternalDrop=false};
        readonly Timer tick=new Timer { Interval=3000 };
        readonly Timer meterTick=new Timer { Interval=1000 };
        WindowsGpu meter;
        string meterUuid,meterPci;
        bool meterBusy;
        int meterGeneration;
        readonly GpuHistory gpuHistory=new GpuHistory();
        readonly UsageLedger localUsage=new UsageLedger(null,DateTime.UtcNow);
        readonly LocalMonitor monitor=new LocalMonitor();
        GpuTrend backgroundTrend;
        bool usageFirst;
        readonly string cwd;
        bool closed,reading,runAgain,editing,started,backgrounded,usageVisible,historyVisible,performanceVisible,agentVisible;
        int usageYear;
        string notified,lastSnapshot;
        [DllImport("user32.dll")] static extern bool FlashWindow(IntPtr handle,bool invert);

        public Board(bool showUsage=false,bool demo=false,bool restore=false)
        {
            Common.Demo=demo;
            usageFirst=usageVisible=showUsage;
            Text=Common.ProductName+(demo?" · 个人体验":"");
            cwd=Environment.CurrentDirectory;
            if(cwd.TrimEnd('\\').Equals(Common.AppDir.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) ||
                cwd.Equals(Environment.SystemDirectory,StringComparison.OrdinalIgnoreCase))
                cwd=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            FormBorderStyle=FormBorderStyle.None;
            StartPosition=FormStartPosition.Manual;
            AutoScaleMode=AutoScaleMode.None;
            var work=Screen.FromPoint(Cursor.Position).WorkingArea;
            float scale;
            // CreateGraphics on the form would create its native window at the default size.
            using(var g=Graphics.FromHwnd(IntPtr.Zero)) scale=g.DpiX/96f;
            InitializeFrame(scale,work);
            Location=new Point(work.Left+(work.Width-Width)/2,work.Top+(work.Height-Height)/2);
            BackColor=Color.FromArgb(18,21,29);
            web.DefaultBackgroundColor=BackColor;
            try {Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);}catch {}
            Controls.Add(web);
            Shown+=(s,e)=>StartBrowser();
            tick.Tick+=(s,e)=>{if(!reading)RefreshStatus();};
            meterTick.Tick+=(s,e)=>ReadMeter();
            Resize+=(s,e)=>{UpdateFrame();UpdateVisibility();};
            VisibleChanged+=(s,e)=>UpdateVisibility();
            FormClosing+=CloseToTray;
            ReadResume(restore);
            FormClosed+=(s,e)=>{
                closed=true;
                DisposeTray();
                tick.Stop();
                tick.Dispose();
                meterTick.Dispose();
                if(web.CoreWebView2!=null)web.CoreWebView2.WebMessageReceived-=Receive;
                web.Dispose();
                if(!reading)monitor.Dispose();
            };
        }
        void UpdateVisibility()
        {
            if(closed || !started || web.IsDisposed || web.CoreWebView2==null)return;
            bool hide=!Visible || WindowState==FormWindowState.Minimized;
            if(hide==backgrounded)return;
            backgrounded=hide;
            web.Visible=!hide;
            tick.Interval=hide?6000:3000;
            try {
                web.CoreWebView2.MemoryUsageTargetLevel=hide?CoreWebView2MemoryUsageTargetLevel.Low:CoreWebView2MemoryUsageTargetLevel.Normal;
            }catch(NotImplementedException){}catch(COMException){}
            if(hide){
                if(backgroundTrend==null)backgroundTrend=new GpuTrend();
                StopMeter();
            }
            else {
                if(tray!=null)tray.Visible=false;
                lastSnapshot=null;RefreshStatus();
            }
        }
        void StopMeter()
        {
            meterTick.Stop();
            meterGeneration++;
            meter=null;meterUuid=null;meterPci=null;
        }
        void SetMeter(Reply reply)
        {
            var gpu=reply.gpu;
            if(!reply.ok || Common.Demo || backgrounded || usageVisible || historyVisible || performanceVisible || updateVisible || releasesVisible || agentVisible ||
                gpu==null || gpu.error!=null || String.IsNullOrEmpty(gpu.pciBusId)){
                StopMeter();return;
            }
            if(meterTick.Enabled && meterUuid==gpu.uuid && meterPci==gpu.pciBusId)return;
            StopMeter();
            meterUuid=gpu.uuid;meterPci=gpu.pciBusId;
            meterTick.Start();
            ReadMeter();
        }
        async void ReadMeter()
        {
            if(meterBusy || closed || backgrounded || !meterTick.Enabled)return;
            meterBusy=true;
            var current=meter;
            int generation=meterGeneration;
            string id=meterUuid,pci=meterPci;
            bool first=current==null;
            try {
                int? load=await Task.Run(()=>{
                    if(current==null)current=WindowsGpu.Find(pci);
                    return current==null?null:current.ReadLive();
                });
                if(closed || !meterTick.Enabled || generation!=meterGeneration)return;
                meter=current;
                if(load.HasValue)Post(new{type="meter",uuid=id,at=Common.Now(),load=load.Value});
                else if(current==null || !first){
                    // Force a full fallback snapshot even if all device fields are unchanged.
                    lastSnapshot=null;
                    StopMeter();
                }
            }catch{if(!closed && generation==meterGeneration){lastSnapshot=null;StopMeter();}}
            finally{meterBusy=false;}
        }
        async void StartBrowser()
        {
            try
            {
                string session;
                using(var self=System.Diagnostics.Process.GetCurrentProcess())session=self.SessionId.ToString();
                var cache=Path.Combine(Common.Demo?Common.DemoDir:Common.LocalDir,"WebView2",session+(!Common.Demo && Common.Elevated()?".admin":""));
                var env=await CoreWebView2Environment.CreateAsync(null,cache);
                if(closed)return;
                await web.EnsureCoreWebView2Async(env);
                if(closed)return;
                var core=web.CoreWebView2;
                var settings=core.Settings;
                settings.AreDefaultContextMenusEnabled=false;
                settings.AreDevToolsEnabled=false;
                settings.AreHostObjectsAllowed=false;
                settings.IsStatusBarEnabled=false;
                settings.IsPasswordAutosaveEnabled=false;
                settings.IsGeneralAutofillEnabled=false;
                settings.IsSwipeNavigationEnabled=false;
                settings.IsZoomControlEnabled=false;
                try {settings.IsNonClientRegionSupportEnabled=true;}
                catch(NotImplementedException){nativeDrag=false;}
                catch(COMException){nativeDrag=false;}
                core.NavigationStarting+=(s,e)=>{if(e.Uri!=Home)e.Cancel=true;};
                core.FrameNavigationStarting+=(s,e)=>{e.Cancel=true;};
                core.NewWindowRequested+=(s,e)=>{e.Handled=true;};
                core.DownloadStarting+=(s,e)=>{e.Cancel=true;};
                core.PermissionRequested+=(s,e)=>{e.State=CoreWebView2PermissionState.Deny;};
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(s,e)=>{
                    var path=e.Request.Uri;
                    string file=path==Home?"index.html":path==Home+"app.js"?"app.js":path==Home+"app.css"?"app.css":null;
                    var stream=file==null?null:typeof(Board).Assembly.GetManifestResourceStream("queue."+file);
                    string mime=file=="index.html"?"text/html":file=="app.js"?"text/javascript":"text/css";
                    e.Response=env.CreateWebResourceResponse(stream,stream==null?404:200,stream==null?"Not Found":"OK",
                        "Content-Type: "+mime+"; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: "+Policy);
                };
                core.WebMessageReceived+=Receive;
                core.Navigate(Home);
            }
            catch(Exception ex)
            {
                if(!closed) {
                    MessageBox.Show(this,"无法启动桌面界面。请检查 Microsoft Edge WebView2 运行时和个人目录写入权限。\n"+
                        ex.Message,Common.ProductName,MessageBoxButtons.OK,MessageBoxIcon.Error);
                    ExitBoard();
                }
            }
        }
        void Post(object value)
        {
            if(closed || web.IsDisposed || web.CoreWebView2==null || web.CoreWebView2.Source!=Home)return;
            web.CoreWebView2.PostWebMessageAsJson(Common.Json(value));
        }
        void SendSnapshot(Reply result,int year,bool history)
        {
            // Live readings carry their own times. Keep identical service replies eligible for a heartbeat.
            if(result.mode!="readonly" && result.gpu!=null)result.gpu.sampledAt=null;
            // An empty backfill still identifies the first reading after a short minimize.
            var backfill=backgroundTrend==null?null:backgroundTrend.Since(DateTime.UtcNow.AddSeconds(-60));
            backgroundTrend=null;
            string snapshot=Common.Json(new {type="snapshot",data=result,year,history,backfill});
            if(result.ok && snapshot==lastSnapshot) {Post(new {type="heartbeat"});return;}
            if(closed || web.IsDisposed || web.CoreWebView2==null || web.CoreWebView2.Source!=Home)return;
            web.CoreWebView2.PostWebMessageAsJson(snapshot);
            lastSnapshot=result.ok?snapshot:null;
        }
        Reply Status(bool includeUsage,bool history,int year)
        {
            if(Common.ReadOnly())return monitor.Read(localUsage,includeUsage,year);
            return Wire.Call(new Request{op="status",includeUsage=includeUsage,activeOnly=!history,year=year,calendarView=true,mailDetails=true,
                client=backgrounded?"tray":"desktop",clientVersion=BuildVersion.Value,updateDetails=updateVisible && !backgrounded,
                includeReleases=releasesVisible && !backgrounded});
        }
        async void RefreshStatus()
        {
            if(closed)return;
            if(reading){runAgain=true;return;}
            reading=true;
            try
            {
                Reply result;
                bool includeUsage=usageVisible && !backgrounded;
                bool history=historyVisible && !backgrounded;
                int year=includeUsage?usageYear:0;
                try {result=await Task.Run(()=>Status(includeUsage,history,year));}
                catch(Exception ex){result=Reply.Fail("error",Common.Clean(ex.Message,300));}
                if(closed)return;
                if(result.ok && !Common.Demo)gpuHistory.Add(result.gpu);
                if(backgroundTrend!=null && (backgrounded || runAgain))
                    backgroundTrend.Add(result.gpu??new Card{sampledAt=Common.Now(),error="unavailable"});
                if(runAgain)return;
                CheckReady(result);
                UpdateAvailable(result);
                if(!backgrounded){
                    SetMeter(result);
                    SendSnapshot(result,year,history);
                }
            }
            finally
            {
                reading=false;
                if(closed)monitor.Dispose();
                else if(runAgain){runAgain=false;RefreshStatus();}
            }
        }
        static Reply Dispatch(DesktopAction a)
        {
            if(Common.ReadOnly())return Reply.Fail("readonly","共享调度服务尚未安装。");
            switch(a.op)
            {
                case "mail-code":case "mail-confirm":case "mail-remove":case "mail-set":case "mail-clear":case "mail-test":
                    return Wire.Call(new Request{op=a.op,address=a.address,mailSecret=a.mailSecret,verification=a.verification});
                case "push-jobs":
                    var owned=Wire.Query("status");
                    if(!owned.ok)return owned;
                    return new Reply{tasks=owned.tasks.FindAll(j=>j.mine)};
                case "agent-targets":return AgentTargets.List(a.search,a.cursor,a.target,a.savedOnly);
                case "agent-bookmark":return AgentTargets.Bookmark(a.target,a.favorite,a.isDefault);
                case "push-list":case "push-create":case "push-update":case "push-test":
                case "push-cancel":case "push-retry":case "push-preview":
                    return Wire.Call(new Request{op=a.op,id=a.id,push=a.push,taskIds=a.taskIds,revision=a.revision,
                        pushPaused=a.pushPaused,offset=a.offset,target=a.target,ticketId=a.ticketId,
                        confirmImmediate=a.confirmImmediate,rearm=a.rearm,confirmDuplicate=a.confirmDuplicate});
                case "submit":
                    if(a.kind=="manual")return Wire.Call(new Request{op="submit",kind="manual",name=a.name,minutes=a.minutes,notify=a.notify,push=a.push});
                    if(a.kind!="command")return Reply.Fail("invalid","请选择启动方式。");
                    return Submitter.Submit(a.name,(a.cwd??"").Trim().Trim('"'),Native.Split(a.command),a.minutes,new List<string>(),a.notify,a.showTerminal,a.command,a.push);
                case "submit-batch":
                    if(a.items==null || a.items.Length<1 || a.items.Length>50)return Reply.Fail("invalid","一次请提交 1 至 50 个实验。");
                    var jobs=new List<Submission>();var lines=new List<string>();
                    foreach(var item in a.items){
                        if(item==null || (item.kind!="manual" && item.kind!="command"))return Reply.Fail("invalid","请选择命令执行或自行启动。");
                        if(item.kind=="manual")jobs.Add(new Submission{kind="manual",name=item.name,minutes=item.minutes,notify=item.notify});
                        else{
                            try{jobs.Add(Submitter.Prepare(item.name,(item.cwd??"").Trim().Trim('"'),Native.Split(item.command),
                                item.minutes,new List<string>(),item.notify,item.showTerminal));}
                            catch(Problem ex){return Reply.Fail(ex.Code,"第 "+(jobs.Count+1)+" 项未通过，整批未提交。"+ex.Message);}
                            lines.Add(item.command);
                        }
                        jobs[jobs.Count-1].push=item.push;
                    }
                    return Submitter.Batch(jobs,lines,a.push);
                case "personal-queue":
                    return Wire.Call(new Request{op=a.op,queuePaused=a.queuePaused,continueOnFailure=a.continueOnFailure});
                case "set-pause-policy":
                    return Wire.Call(new Request{op=a.op,pauseMinutes=a.pauseMinutes,renewWindowMinutes=a.renewWindowMinutes,
                        personalLimit=a.personalLimit,previousPersonalLimit=a.previousPersonalLimit,
                        previousPauseMinutes=a.previousPauseMinutes,previousRenewWindowMinutes=a.previousRenewWindowMinutes});
                case "pause-task":case "resume-task":case "extend":case "freeze":case "unfreeze":case "move-to":case "move-last":
                    if(!Common.ValidId(a.id))break;
                    return Wire.Call(new Request{op=a.op,id=a.id,confirmStop=a.confirmStop,position=a.position,
                        expectedPosition=a.expectedPosition,expectedPersonal=a.expectedPersonal,
                        expectedAttempt=a.expectedAttempt,expectedCommandRunning=a.expectedCommandRunning,expectedPauseUntil=a.expectedPauseUntil});
                case "read-command":return Submitter.Command(a.id);
                case "edit-command":
                    if(!a.revision.HasValue)return Reply.Fail("invalid","请先读取原命令。");
                    return Submitter.Command(a.id,Native.Split(a.command),a.revision,a.command);
                case "adopt":
                    return Wire.Call(new Request{op="adopt",pid=a.pid,instance=a.instance,id=a.id,
                        name=a.id==null?a.name:null,minutes=a.id==null?a.minutes:0,notify=a.id==null?a.notify:null,push=a.id==null?a.push:null});
                case "pause":case "resume":return Wire.Query(a.op);
                case "logs":
                    if(!Common.ValidId(a.id))break;
                    var record=Wire.Query("get",a.id);
                    if(!record.ok)return record;
                    if(!record.task.mine || record.task.Manual)return Reply.Fail("denied","只能读取本人命令实验的日志。");
                    return new Reply {log=Common.Tail(a.id,300)};
                case "hold":case "unhold":case "start":case "finish":case "cancel":
                    if(Common.ValidId(a.id))return Wire.Query(a.op,a.id);
                    break;
            }
            return Reply.Fail("invalid","不支持的操作或任务编号。");
        }
        // Give clients the fixed launcher. An update can retire the versioned directory.
        static string McpEntry()
        {
            string path=Common.Exe;
            if(!Common.Demo && (Common.InstallRoot!=null || !Common.ReadOnly()))
                path=Path.Combine(Common.InstallRoot??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Common.Service),"gpuq.exe");
            return File.Exists(path)?path:null;
        }
        async void Receive(object sender,CoreWebView2WebMessageReceivedEventArgs e)
        {
            if(closed || e.Source!=Home)return;
            DesktopAction a;
            try {
                string json=e.WebMessageAsJson;
                if(json.Length>512*1024)return;
                a=Common.Parse<DesktopAction>(json);
            }catch{return;}
            if(a==null)return;
            if(a.op=="window"){WindowCommand(a.kind);return;}
            if(a.op=="frame"){FrameColors(a.kind,a.sidebar);return;}
            if(a.op=="init"){
                lastSnapshot=null;
                Post(new {type="init",usageFirst,cwd,machine=Environment.MachineName,user=Environment.UserName,demo=Common.Demo,
                    releases=ReleaseNote.Catalog,notices=ReadNotices(),
                    installed=Common.InstallRoot!=null,mcpPath=McpEntry(),version=BuildVersion.Value,draft=restored==null?null:restored.draft});
                SendFrameState();
                if(!started){started=true;tick.Start();UpdateVisibility();}
                RefreshStatus();return;
            }
            if(a.op=="release-mark"){MarkNotice(a.kind,a.id);return;}
            if(a.op=="view"){
                bool show=a.kind=="usage",history=a.kind=="history",performance=a.kind=="performance",updates=a.kind=="updates",agent=a.kind=="agent";
                bool releases=a.kind=="releases";
                int year=show?a.year:0;
                if(show!=usageVisible || history!=historyVisible || performance!=performanceVisible || updates!=updateVisible || releases!=releasesVisible || agent!=agentVisible || year!=usageYear){
                    updateVisible=updates;releasesVisible=releases;agentVisible=agent;
                    usageVisible=show;historyVisible=history;performanceVisible=performance;usageYear=year;
                    if(show || history || performance || updates || releases || agent)StopMeter();
                    RefreshStatus();
                }
                return;
            }
            if(a.op=="refresh"){RefreshStatus();return;}
            if(a.op=="restored"){
                if(restored!=null){restored=null;try{File.Delete(ResumePath);}catch{}}
                return;
            }
            if(a.op=="command-history" || a.op=="clear-command-history")
            {
                // Keep the private history out of shared queue replies and periodic snapshots.
                try
                {
                    var history=CommandHistory.Local;
                    if(a.op=="clear-command-history")await Task.Run(()=>history.Clear());
                    var lines=await Task.Run(()=>history.Read());
                    Post(new {type="reply",seq=a.seq,data=new {ok=true,commandHistory=lines}});
                }
                catch
                {
                    Post(new {type="reply",seq=a.seq,data=Reply.Fail("history_error","无法访问本机命令历史。")});
                }
                return;
            }
            Reply reply;
            bool kernels=a.op=="exportKernels";
            bool change=a.op!="push-jobs" && a.op!="agent-targets" && a.op!="push-list" && a.op!="push-preview" && a.op!="read-command" && a.op!="logs" && a.op!="copy" && a.op!="copy-guide" && a.op!="browse" && a.op!="exportGpu" && !kernels;
            if(change && editing){Post(new {type="reply",seq=a.seq,data=Reply.Fail("busy","上一个操作正在处理。")});return;}
            if(change)editing=true;
            try
            {
                if(a.op=="update-choose")reply=await ChooseRelease();
                else if(a.op=="update-publish")reply=await Task.Run(()=>PublishRelease(a));
                else if(a.op=="update-cancel"){
                    RequireAdministrator();
                    reply=await Task.Run(()=>Wire.Call(new Request{op="update-cancel",target=a.id}));
                }
                else if(a.op=="update-restart"){PrepareRestart(a.draft);reply=new Reply();}
                else if(a.op=="exportGpu" || kernels){
                    if(Common.Demo || (!kernels && a.minutes!=1 && a.minutes!=5 && a.minutes!=15 && a.minutes!=60))
                        throw new Problem("invalid","请选择有效的整卡采样时段。");
                    var rows=kernels?GpuHistory.KernelRows(a.kernels):gpuHistory.Since(DateTime.UtcNow.AddMinutes(-a.minutes));
                    string subject=kernels?"内核记录":"整卡采样";
                    if(rows.Length==0)throw new Problem("empty","所选时段没有 GPU 采样，请稍后再试或扩大时段。");
                    await Task.Yield();
                    if(closed)return;
                    reply=new Reply();
                    using(var dlg=new SaveFileDialog{Title="导出"+subject,Filter="CSV 表格 (*.csv)|*.csv",
                        FileName=(kernels?"Kernels-":"GPU-")+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".csv",
                        AddExtension=true,DefaultExt="csv",OverwritePrompt=true,RestoreDirectory=true})
                    {
                        if(dlg.ShowDialog(this)==DialogResult.OK){
                            string path=dlg.FileName;
                            await Task.Run(()=>GpuHistory.Write(path,rows,true,kernels));
                            reply.message="已导出 "+rows.Length+" 条"+subject+"。";
                        }
                    }
                }
                else if(a.op=="browse"){
                    // Show modal dialogs outside the WebView2 event callback.
                    await Task.Yield();
                    if(closed)return;
                    using(var dlg=new FolderBrowserDialog{Description="选择实验的工作目录",SelectedPath=a.cwd??cwd})
                        reply=new Reply {message=dlg.ShowDialog(this)==DialogResult.OK?dlg.SelectedPath:null};
                }
                else if(a.op=="copy" && Common.ValidId(a.id)){Clipboard.SetText(a.id);reply=new Reply();}
                else if(a.op=="copy-guide"){
                    if(!agentVisible || backgrounded || String.IsNullOrWhiteSpace(a.guideText) || a.guideText.Length>8192 || a.guideText.IndexOf('\0')>=0)
                        reply=Reply.Fail("invalid","请在 Agent 接入页选择要复制的内容。");
                    else {Clipboard.SetText(a.guideText);reply=new Reply();}
                }
                else reply=await Task.Run(()=>Dispatch(a));
            }
            catch(Exception ex){reply=Reply.Fail("error",Common.Clean(ex.Message,300));}
            finally{if(change)editing=false;}
            Post(new {type="reply",seq=a.seq,data=reply});
            if(change && !relaunch && a.op!="update-restart")RefreshStatus();
        }
    }
}
