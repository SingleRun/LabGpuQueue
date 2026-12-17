using System;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LabQueue
{
    internal partial class BoardSync
    {
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);

        [DllImport("user32.dll")]
        static extern IntPtr ChildWindowFromPointEx(IntPtr parent,Point p,uint flags);
        [DllImport("user32.dll")]
        static extern bool ScreenToClient(IntPtr hwnd,ref Point point);
        [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
        [DllImport("gdi32.dll")] static extern int GetPixel(IntPtr dc,int x,int y);

        // CapturePreviewAsync only sees WebView2, never the native resize area.
        static void CheckFrameColor(bool dark,string phase)
        {
            int w=form.ClientSize.Width,h=form.ClientSize.Height;
            int bar=ColorTranslator.ToWin32(dark?Color.FromArgb(25,29,39):Color.FromArgb(240,243,248));
            int body=ColorTranslator.ToWin32(dark?Color.FromArgb(18,21,29):Color.FromArgb(247,248,251));
            int sidebar=BoardField<int>("sidebarPixels");
            var hwnd=form.Handle;
            if(sidebar<=0 || form.Padding.Left<=0)throw new Exception("Missing resize area or sidebar "+phase);
            var dc=GetWindowDC(hwnd);
            if(dc==IntPtr.Zero)throw new Exception("Failed to read board window");
            try {
                for(int i=0;i<form.Padding.Left;i++){
                    if(GetPixel(dc,i,h/2)!=bar || GetPixel(dc,w-1-i,h/2)!=body ||
                       GetPixel(dc,sidebar/2,i)!=bar || GetPixel(dc,sidebar/2,h-1-i)!=bar ||
                       GetPixel(dc,w/2,i)!=body || GetPixel(dc,w/2,h-1-i)!=body)
                        throw new Exception(String.Format("Window frame {0}, inset {1}: left {2:X6}, right {3:X6}, top {4:X6}, bottom {5:X6}, sidebar {6}",
                            phase,i,GetPixel(dc,i,h/2),GetPixel(dc,w-1-i,h/2),GetPixel(dc,w/2,i),GetPixel(dc,w/2,h-1-i),sidebar));
                }
            }finally{ReleaseDC(hwnd,dc);}
            Check(true,"native frame matches the theme "+phase);
        }

        static void CheckActivationColors(bool dark)
        {
            string theme=dark?"in dark mode":"in light mode";
            SendMessage(form.Handle,0x86,IntPtr.Zero,IntPtr.Zero); // WM_NCACTIVATE
            CheckFrameColor(dark,"on deactivation "+theme);
            SendMessage(form.Handle,0x86,(IntPtr)1,IntPtr.Zero);
            CheckFrameColor(dark,"on reactivation "+theme);
        }

        static IntPtr Coordinates(Point p){return (IntPtr)((p.X&0xffff)|(p.Y<<16));}
        static int Hit(int x,int y)
        {
            var p=form.PointToScreen(new Point(x,y));
            return (int)SendMessage(form.Handle,0x84,IntPtr.Zero,Coordinates(p));
        }
        // Use native hit tests on the offscreen test window, without moving the user's mouse.
        static IntPtr CaptionAt(Point screen)
        {
            var parent=web.Handle;
            for(int i=0;i<10;i++){
                var local=screen;
                if(!ScreenToClient(parent,ref local))break;
                IntPtr child=ChildWindowFromPointEx(parent,local,1); // Skip hidden children
                if(child==IntPtr.Zero || child==parent)break;
                if((int)SendMessage(child,0x84,IntPtr.Zero,Coordinates(screen))==2)return child;
                parent=child;
            }
            return IntPtr.Zero;
        }
        static async Task<Point> Center(string selector)
        {
            string raw=await Js("(()=>{const r=document.querySelector("+json.Serialize(selector)+").getBoundingClientRect();"+
                "return [r.x+r.width/2,r.y+r.height/2].map(n=>Math.round(n*devicePixelRatio))})()");
            var pos=json.Deserialize<int[]>(raw);
            return web.PointToScreen(new Point(pos[0],pos[1]));
        }
        // Send pointer input only to the off-screen WebView. Use CSS pixels here, not screen coordinates.
        static Task EditorMouse(string type,int x,int y)
        {
            return Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",json.Serialize(new{
                type,x,y,button="left",buttons=type=="mouseReleased"?0:1,clickCount=type=="mouseMoved"?0:1}));
        }
        static async Task CheckEditor(string field,string value)
        {
            await Fill(field,value);
            var selector="dialog input[name="+field+"]";
            var point=json.Deserialize<int[]>(await Js(@"(()=>{
                const input=document.querySelector("+json.Serialize(selector)+@");
                input.focus();
                const r=input.getBoundingClientRect(), d=input.closest('dialog').getBoundingClientRect();
                return [r.right-15,r.top+r.height/2,d.left-24].map(Math.round);
            })()"));
            int x=point[0],y=point[1],outside=point[2];
            await EditorMouse("mousePressed",x,y);
            await EditorMouse("mouseMoved",x-24,y);
            await EditorMouse("mouseMoved",outside,y);
            await EditorMouse("mouseReleased",outside,y);
            await Task.Delay(150);
            Check(form.Visible && await Js("!!document.querySelector('dialog[open] .submit-form')")=="true",
                "releasing a "+field+" selection on the backdrop does not dismiss the dialog");
            string draft="document.querySelector("+json.Serialize(selector)+")?.value==="+json.Serialize(value);
            Check(await Js(draft+@" && (()=>{const el=document.querySelector("+json.Serialize(selector)+@");
                return el.selectionStart===0 && el.selectionEnd===el.value.length && el.closest('dialog').open})()")=="true",
                "drag-selecting "+field+" beyond the dialog keeps the text selected and the editor open");
            await EditorMouse("mousePressed",outside,y);
            await EditorMouse("mouseReleased",outside,y);
            await Task.Delay(100);
            Check(await Js(draft)=="true","clicking the backdrop preserves the "+field+" draft");
            foreach(var type in new[]{"keyDown","keyUp"})
                await Core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",json.Serialize(new{
                    type,key="Escape",code="Escape",windowsVirtualKeyCode=27,nativeVirtualKeyCode=27}));
            await Task.Delay(100);
            Check(await Js(draft+" && !!document.querySelector('dialog[open] .modal-head [aria-label=关闭]')")=="true",
                "Escape leaves the "+field+" draft open for explicit dismissal");
        }
        sealed class DragProbe : NativeWindow
        {
            public bool Requested;
            protected override void WndProc(ref Message message)
            {
                // Stop before Windows enters its interactive mouse loop.
                if((message.Msg==0xa1 && message.WParam==(IntPtr)2) ||
                    (message.Msg==0x112 && (message.WParam.ToInt64()&0xfff0)==0xf010)){
                    Requested=true;
                    message.Result=IntPtr.Zero;
                    return;
                }
                base.WndProc(ref message);
            }
        }
        static async Task CheckWindowCursors(string container,string phase)
        {
            Check(await Js(@"(()=>{
                const buttons=[...document.querySelectorAll("+json.Serialize(container+" .window-buttons button")+@")];
                return buttons.length===3 && buttons.every(button=>
                    [button,...button.querySelectorAll('*')].every(el=>getComputedStyle(el).cursor==='pointer'));
            })()")=="true","window buttons and their icons use the hand cursor "+phase);
        }
        static async Task CheckFrame()
        {
            int w=form.ClientSize.Width,h=form.ClientSize.Height;
            Check(form.FormBorderStyle==FormBorderStyle.None && form.Size==form.ClientSize &&
                form.Padding.Left>0 && web.Bounds==form.DisplayRectangle,
                "borderless board reserves a native resize margin around WebView2");
            // GDI clips reads outside the monitor. Keep the window transparent
            // while inspecting it, and don't force a repaint after WM_NCACTIVATE.
            var initial=form.Location;
            form.Opacity=0;
            try {
                form.Location=Screen.FromHandle(form.Handle).WorkingArea.Location;
                await Task.Delay(200);
                CheckFrameColor(true,"before activation change");
                CheckActivationColors(true);
                await Click("[aria-label=浅色模式]");
                CheckActivationColors(false);
                await Click("[aria-label=深色模式]");
                CheckFrameColor(true,"after returning to dark mode");
            }finally{form.Location=initial;form.Opacity=1;}
            Check(Hit(1,h/2)==10 && Hit(w-2,h/2)==11 && Hit(w/2,1)==12 && Hit(w/2,h-2)==15 &&
                Hit(1,1)==13 && Hit(w-2,1)==14 && Hit(1,h-2)==16 && Hit(w-2,h-2)==17 && Hit(w/2,h/2)==1,
                "Win32 hit testing recognizes four edges, four corners and client area");
            Check(Core.Settings.IsNonClientRegionSupportEnabled && await Js(@"(()=>{
                const region=el=>getComputedStyle(el).getPropertyValue('app-region')||getComputedStyle(el).webkitAppRegion;
                return ['header','.brand-lockup'].every(q=>region(document.querySelector(q))==='drag') &&
                    [...document.querySelectorAll('header button')].every(b=>region(b)==='no-drag');
            })()")=="true","native WebView2 dragging enabled on header and brand, excluding application controls");
            await CheckWindowCursors("header","in a normal window");
            var title=await Center("header h1");
            var caption=CaptionAt(title);
            Check(caption!=IntPtr.Zero && CaptionAt(await Center(".brand-lockup"))!=IntPtr.Zero &&
                CaptionAt(await Center(".refresh"))==IntPtr.Zero && CaptionAt(await Center("[data-action=submit]"))==IntPtr.Zero &&
                CaptionAt(await Center("[data-window=close]"))==IntPtr.Zero,
                "native caption regions cover both titles and leave toolbar buttons clickable");
            var probe=new DragProbe();
            probe.AssignHandle(form.Handle);
            try {
                SendMessage(caption,0xa1,(IntPtr)2,Coordinates(title)); // WM_NCLBUTTONDOWN
                for(int i=0;i<20 && !probe.Requested;i++)await Task.Delay(50);
                Check(probe.Requested,"dragging the page title requests a native window move");
            }finally{probe.ReleaseHandle();}
            var original=form.Bounds;
            var work=Screen.FromHandle(form.Handle).WorkingArea;
            // Maximize on the real monitor without covering the user's desktop.
            form.Opacity=0;
            try {
                await Click("header [data-window=maximize]");
                await WaitFor("header [data-window=restore]");
                await CheckWindowCursors("header","when maximized");
                Check(form.WindowState==FormWindowState.Maximized && form.Bounds==work && form.Padding==Padding.Empty &&
                    web.Bounds==form.ClientRectangle,"maximize respects the taskbar and removes the resize margin");
                await Click("header [data-window=restore]");
                await WaitFor("header [data-window=maximize]");
                Check(form.WindowState==FormWindowState.Normal && form.Size==original.Size && form.Padding.Left>0,
                    "restore recovers window size and grips");
                await Task.Delay(150);
                title=await Center("header h1");
                SendMessage(CaptionAt(title),0xa3,(IntPtr)2,Coordinates(title)); // WM_NCLBUTTONDBLCLK, HTCAPTION
                await WaitFor("header [data-window=restore]");
                await Task.Delay(150);
                title=await Center("header h1");
                SendMessage(CaptionAt(title),0xa3,(IntPtr)2,Coordinates(title));
                await WaitFor("header [data-window=maximize]");
                Check(form.WindowState==FormWindowState.Normal && form.Size==original.Size && form.Padding.Left>0,
                    "native caption double-click maximizes and restores without size drift");
            }finally{
                form.WindowState=FormWindowState.Normal;
                form.Bounds=original;
                form.Opacity=1;
            }
            form.Size=form.MinimumSize;
            await Wait("innerWidth===Math.round("+web.Width+"/devicePixelRatio) || Math.abs(innerWidth*devicePixelRatio-"+web.Width+")<2");
            Check(await Js(@"(()=>{
                const buttons=[...document.querySelectorAll('header h1,header button')].map(x=>x.getBoundingClientRect()).filter(r=>r.width);
                return buttons.every((r,i)=>r.left>=0 && r.right<=innerWidth && (!i || r.left>=buttons[i-1].right));
            })()")=="true","minimum size keeps the title, experiment controls and window buttons separate");
            await Click("[data-action=submit]");
            await WaitFor("dialog[open]");
            await CheckWindowCursors("dialog[open]","with a dialog open");
            await Js("(()=>{const d=document.querySelector('dialog');d.scrollTop=d.scrollHeight})()");
            Check(await Js(@"(()=>{
                const rect=el=>el.getBoundingClientRect(), d=document.querySelector('dialog');
                const controls=[...d.querySelectorAll('[data-window]')];
                return controls.length===3 && controls.every(b=>{
                    const r=rect(b), base=rect(document.querySelector('header [data-window='+b.dataset.window+']'));
                    return Math.abs(r.left-base.left)<1 && Math.abs(r.top-base.top)<1 && r.bottom<=rect(d).top &&
                        document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)?.closest('button')===b;
                }) && rect(d.querySelector('button[type=submit]')).bottom<=rect(d).bottom;
            })()")=="true","scrolling a compact submit dialog keeps all window buttons in place and clickable");
            Check(await Js(@"(()=>{
                const button=document.querySelector('dialog .modal-head [aria-label=关闭]'),r=button.getBoundingClientRect();
                return document.elementFromPoint(r.x+r.width/2,r.y+r.height/2)?.closest('button')===button &&
                    document.querySelectorAll('.submit-form .modal-actions button').length===1;
            })()")=="true","the explicit close button stays reachable when a short window scrolls to submit");
            Check(CaptionAt(await Center("dialog .window-strip"))!=IntPtr.Zero &&
                CaptionAt(await Center("dialog [data-window=minimize]"))==IntPtr.Zero &&
                CaptionAt(await Center("dialog [data-window=maximize]"))==IntPtr.Zero &&
                CaptionAt(await Center("dialog [data-window=close]"))==IntPtr.Zero,
                "modal title strip has native drag and button regions");
            await Click("dialog .modal-head button");
            form.Bounds=original;
            await Task.Delay(150);
        }

        static T BoardField<T>(string name)
        {
            return (T)typeof(Board).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form);
        }
        static async Task WaitVisible(bool visible)
        {
            for(int i=0;i<80 && form.Visible!=visible;i++)await Task.Delay(50);
            if(form.IsDisposed || form.Visible!=visible)throw new Exception("Unexpected window visibility: "+form.Visible);
        }
        static async Task Relaunch(bool usage)
        {
            using(var child=Process.Start(new ProcessStartInfo(typeof(Board).Assembly.Location,"--demo ui"+(usage?" --usage":"")){
                CreateNoWindow=true,UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden})){
                if(!await Task.Run(()=>child.WaitForExit(8000))){
                    child.Kill();throw new Exception("Duplicate desktop process remained open.");
                }
                if(child.ExitCode!=0)throw new Exception("Desktop relaunch failed.");
            }
            await WaitVisible(true);
        }

        static async Task CheckTray()
        {
            var tick=BoardField<Timer>("tick");
            var core=Core;
            await Click("[data-action=submit]");
            await Fill("name","托盘恢复测试");
            await Click("dialog [data-window=close]");
            await WaitVisible(false);
            var tray=BoardField<NotifyIcon>("tray");
            Check(tray!=null && tray.Visible && tray.Icon!=null && !web.Visible && tick.Enabled && tick.Interval==6000 &&
                  tray.ContextMenuStrip.Items[0].Text=="打开看板" && tray.ContextMenuStrip.Items[2].Text=="退出看板",
                  "closing from a dialog hides the board with a tray menu and a low-rate background timer");
            tray.ContextMenuStrip.Items[0].PerformClick();
            await WaitVisible(true);
            await Wait("document.querySelector('dialog input[name=name]')?.value==='托盘恢复测试'");
            Check(core==Core && web.Visible && !tray.Visible && tick.Interval==3000,
                  "tray menu restores the same WebView2 and preserves draft inputs");
            await Click(".modal-head button");
            SendMessage(form.Handle,0x112,(IntPtr)0xf060,IntPtr.Zero);
            await WaitVisible(false);
            Check(tray.Visible && tray==BoardField<NotifyIcon>("tray"),"native system close reuses the tray icon");
            await Relaunch(false);
            Check(!tray.Visible && web.Visible && core==Core,"desktop shortcut restores the existing window without another WebView2");
            await Click("header [data-window=close]");
            await WaitVisible(false);
            await Relaunch(true);
            await WaitFor("[data-page=usage] [data-date]");
            Check(!tray.Visible && web.Visible,"My Usage shortcut wakes the same board and opens the calendar");
            await Click("[data-nav=queue]");

            // Make a real, isolated manual job ready while visible. Its release in the background
            // updates the tooltip without sending a test balloon to the interactive desktop.
            var job=Cli("submit --manual --name tray-test").task;
            try {
                Cli("resume");
                await WaitFor("[data-status=ready]");
                await Click("header [data-window=close]");
                await WaitVisible(false);
                Check(tray.Text.Contains("已轮到你") && Cli("get "+job.id).task.status=="ready",
                      "closing a ready task leaves it active and marks the tray");
                Cli("cancel "+job.id);
                for(int i=0;i<90 && !tray.Text.Contains("后台运行");i++)await Task.Delay(100);
                Check(!form.Visible && tray.Text.Contains("后台运行"),"hidden board keeps polling the queue");
                typeof(NotifyIcon).GetMethod("OnMouseClick",BindingFlags.Instance|BindingFlags.NonPublic)
                    .Invoke(tray,new object[]{new MouseEventArgs(MouseButtons.Left,1,0,0,0)});
                await WaitVisible(true);
                await Wait("!document.querySelector('[data-job]')");
                Check(!tray.Visible && web.Visible,"left-clicking the tray icon restores and refreshes the queue");
            }finally{Cli("pause");}
            var original=form.Bounds;
            form.Opacity=0;
            try {
                await Click("header [data-window=maximize]");
                await WaitFor("header [data-window=restore]");
                await Click("header [data-window=close]");
                await WaitVisible(false);
                tray.ContextMenuStrip.Items[0].PerformClick();
                await WaitVisible(true);
                Check(form.WindowState==FormWindowState.Maximized && web.Visible && !tray.Visible,
                      "a maximized window retains its size when restored from the tray");
            }finally{
                form.WindowState=FormWindowState.Normal;
                form.Bounds=original;
                form.Opacity=1;
            }
            for(int i=0;i<12;i++){
                form.Close();
                if(form.Visible || !tray.Visible)throw new Exception("Did not enter tray");
                tray.ContextMenuStrip.Items[0].PerformClick();
                if(!form.Visible || tray.Visible)throw new Exception("Did not restore");
                await Task.Delay(55);
            }
            Check(tray==BoardField<NotifyIcon>("tray") && core==Core && tick.Enabled && tick.Interval==3000,
                "twelve tray cycles reuse one icon, timer and browser");
        }
    }
}
