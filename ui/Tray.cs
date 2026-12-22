using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LabQueue
{
    public sealed partial class Board
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr FindWindow(string className,string windowName);

        NotifyIcon tray;
        ContextMenuStrip trayMenu;
        bool exiting;
        string lastReservation,pausedTask;

        // Local\ isolates RDP sessions. A SID and queue mode also separate Run As and demo windows.
        // Only wake-up signals cross the process boundary, never commands or user-provided text.
        public void RunDesktop()
        {
            // An elevated settings window must not be redirected to an ordinary tray instance.
            string key=@"Local\LabGpuQueue.Desktop."+Common.Sid+(Common.Demo?".demo."+Common.TestId:Common.Elevated()?".admin":".shared");
            bool first;
            using(var usage=new EventWaitHandle(false,EventResetMode.AutoReset,key+".usage"))
            using(var open=new EventWaitHandle(false,EventResetMode.AutoReset,key+".open",out first))
            {
                if(!first){(usageFirst?usage:open).Set();return;}
                RegisteredWaitHandle openWait=null,usageWait=null;
                Shown+=(s,e)=>{
                    openWait=ThreadPool.RegisterWaitForSingleObject(open,ActivateFromShortcut,false,Timeout.Infinite,false);
                    usageWait=ThreadPool.RegisterWaitForSingleObject(usage,ActivateFromShortcut,true,Timeout.Infinite,false);
                };
                try {Application.Run(this);}
                finally {
                    if(openWait!=null)openWait.Unregister(null);
                    if(usageWait!=null)usageWait.Unregister(null);
                }
            }
            if(relaunch)StartReplacement();
        }

        void ActivateFromShortcut(object usage,bool timedOut)
        {
            try {BeginInvoke(new Action(()=>RestoreBoard((bool)usage)));}
            catch(InvalidOperationException){} // The window was disposed while the signal was in flight.
        }

        void RestoreBoard(bool usage=false)
        {
            if(closed || exiting || IsDisposed)return;
            if(!Visible)Show();
            if(WindowState==FormWindowState.Minimized)
                WindowState=maximized?FormWindowState.Maximized:FormWindowState.Normal;
            if(tray!=null)tray.Visible=false;
            Activate();
            if(usage){
                if(started)Post(new {type="openUsage"});
                else usageFirst=usageVisible=true;
            }
        }

        void ExitBoard()
        {
            exiting=true;
            Close();
        }

        void CloseToTray(object sender,FormClosingEventArgs e)
        {
            // Do not veto logoff, shutdown, application exit or a failed WebView2 startup.
            if(exiting || closed || e.Cancel || e.CloseReason!=CloseReason.UserClosing)return;
            if(!ShowTray())return;
            e.Cancel=true;
            Hide();
        }

        bool ShowTray()
        {
            if(FindWindow("Shell_TrayWnd",null)==IntPtr.Zero)return false;
            if(tray==null){
                trayMenu=new ContextMenuStrip();
                trayMenu.Items.Add("打开看板",null,(s,args)=>RestoreBoard());
                trayMenu.Items.Add(new ToolStripSeparator());
                trayMenu.Items.Add("退出看板",null,(s,args)=>BeginInvoke(new Action(ExitBoard)));
                tray=new NotifyIcon { Icon=Icon??SystemIcons.Application,ContextMenuStrip=trayMenu };
                tray.MouseClick+=(s,args)=>{if(args.Button==MouseButtons.Left)RestoreBoard();};
                tray.BalloonTipClicked+=(s,args)=>RestoreBoard();
            }
            tray.Text=TrayText;
            tray.Visible=true;
            return true;
        }

        string TrayText {get {return Text+(pausedTask!=null?" · GPU 名额保留中":notified==null?" · 后台运行":" · 已轮到你");}}

        void CheckReady(Reply result)
        {
            if(!result.ok || result.tasks==null)return;
            var reserved=result.tasks.Find(t=>t.mine && t.status=="paused");
            string alert=null;
            if(reserved!=null){
                int stage=reserved.remainingSeconds<=60?2:reserved.canExtend?1:0;
                string key=reserved.id+"-"+reserved.pauseUntil+"-"+reserved.pauseCause+"-"+stage;
                if(lastReservation!=key){
                    lastReservation=key;pausedTask=reserved.id;
                    alert=stage==2?"GPU 名额保留不足 1 分钟，请尽快继续任务或续钟。":
                        stage==1?"已进入最后 "+reserved.renewWindowMinutes+" 分钟，可以续钟。":
                        "GPU 名额已为你保留至 "+Labels.Time(reserved.pauseUntil)+"，请及时继续任务或续钟。";
                    if(reserved.commandRunning)alert="命令超时，仍在运行。继续可取消时限，到期将终止命令并冻结任务。"+alert;
                    else if(reserved.pauseCause!=null)alert="实验"+Labels.State(reserved.pauseCause)+"，已自动暂停。"+alert;
                }
            }else if(pausedTask!=null){
                if(result.tasks.Exists(t=>t.id==pausedTask && t.pauseExpired))
                    alert="保留时间已到，GPU 名额已释放。任务和命令已冻结，可解冻重新排队。";
                lastReservation=pausedTask=null;
            }
            if(alert!=null){
                if(backgrounded && (tray==null || !tray.Visible))ShowTray();
                if(tray!=null && tray.Visible)tray.ShowBalloonTip(6000,Text,alert,ToolTipIcon.Warning);
                else if(!ContainsFocus || WindowState==FormWindowState.Minimized)FlashWindow(Handle,true);
                if(!backgrounded)Post(new {type="pause-alert",message=alert});
            }
            var ready=result.tasks.Find(t=>t.mine && t.status=="ready");
            var id=ready==null?null:ready.id;
            if(id==notified){if(tray!=null && tray.Visible)tray.Text=TrayText;return;}
            notified=id;
            if(tray!=null && tray.Visible){
                tray.Text=TrayText;
                if(ready!=null)tray.ShowBalloonTip(6000,Text,"轮到你的实验了。点击打开看板，认领进程或确认开始。",ToolTipIcon.Info);
            }else if(ready!=null && !ContainsFocus)FlashWindow(Handle,true);
        }

        void DisposeTray()
        {
            if(tray!=null){tray.Visible=false;tray.Dispose();}
            if(trayMenu!=null)trayMenu.Dispose();
        }
    }
}
