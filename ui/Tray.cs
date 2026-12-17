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
            if(FindWindow("Shell_TrayWnd",null)==IntPtr.Zero)return;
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
            e.Cancel=true;
            Hide();
        }

        string TrayText {get {return Text+(notified==null?" · 后台运行":" · 已轮到你");}}

        void CheckReady(Reply result)
        {
            if(!result.ok || result.tasks==null)return;
            var ready=result.tasks.Find(t=>t.mine && t.status=="ready");
            var id=ready==null?null:ready.id;
            if(id==notified)return;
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
