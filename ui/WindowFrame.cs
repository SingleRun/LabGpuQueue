using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LabQueue
{
    public sealed partial class Board
    {
        // Preserve native window management, but let the app paint the entire rectangle.
        const int WS_THICKFRAME=0x40000, WS_SYSMENU=0x80000, WS_MINIMIZEBOX=0x20000, WS_MAXIMIZEBOX=0x10000;
        const int WM_GETMINMAXINFO=0x24, WM_NCCALCSIZE=0x83, WM_NCHITTEST=0x84, WM_NCPAINT=0x85, WM_NCACTIVATE=0x86;
        const int WM_STYLECHANGING=0x7c, GWL_STYLE=-16;
        const int WM_SYSCOMMAND=0x112, WM_NCLBUTTONDOWN=0xa1, HTCAPTION=2, HTCLIENT=1;
        const int HTLEFT=10, HTRIGHT=11, HTTOP=12, HTTOPLEFT=13, HTTOPRIGHT=14, HTBOTTOM=15, HTBOTTOMLEFT=16, HTBOTTOMRIGHT=17;
        const int SC_MINIMIZE=0xf020, SC_MAXIMIZE=0xf030, SC_RESTORE=0xf120, SC_CLOSE=0xf060;
        [StructLayout(LayoutKind.Sequential)]
        struct MinMaxInfo
        {
            public Point reserved,maxSize,maxPosition,minTrack,maxTrack;
        }
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int bytes);

        int grip,sidebarPixels;
        bool maximized,nativeDrag=true;
        Color sidebarColor=Color.FromArgb(25,29,39);
        Color separatorColor=Color.FromArgb(48,56,72);

        protected override CreateParams CreateParams
        {
            get {
                var cp=base.CreateParams;
                cp.Style|=WS_SYSMENU|WS_MINIMIZEBOX|WS_MAXIMIZEBOX;
                // WinForms uses CreateParams again to calculate the restored size.
                // Only the native HWND needs WS_THICKFRAME, our client fills the window.
                if(!IsHandleCreated)cp.Style|=WS_THICKFRAME;
                return cp;
            }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // On Windows 11 let DWM clip the corners without a contrasting system outline.
            // Earlier Windows versions ignore these attributes.
            int round=2,noOutline=unchecked((int)0xfffffffe);
            DwmSetWindowAttribute(Handle,33,ref round,sizeof(int));
            DwmSetWindowAttribute(Handle,34,ref noOutline,sizeof(int));
        }
        void InitializeFrame(float scale,Rectangle work)
        {
            grip=Math.Max(4,(int)Math.Round(5*scale));
            Padding=new Padding(grip);
            Size=new Size(Math.Min((int)(1230*scale)+2*grip,work.Width-48),
                          Math.Min((int)(805*scale)+2*grip,work.Height-90));
            MinimumSize=new Size(Math.Min((int)Math.Ceiling(810*scale)+2*grip,Width),
                                 Math.Min((int)Math.Ceiling(535*scale)+2*grip,Height));
        }
        // WebView2 has its own child HWND. Leave the actual perimeter with Win32 so
        // all eight resize directions work even if the page is busy or a dialog is open.
        int HitTest(Point p)
        {
            if(WindowState!=FormWindowState.Normal)return HTCLIENT;
            bool left=p.X<grip,right=p.X>=ClientSize.Width-grip;
            bool top=p.Y<grip,bottom=p.Y>=ClientSize.Height-grip;
            if(!left && !right && !top && !bottom)return HTCLIENT;
            int corner=grip*3;
            bool nearLeft=p.X<corner,nearRight=p.X>=ClientSize.Width-corner;
            if(p.Y<corner)return nearLeft?HTTOPLEFT:nearRight?HTTOPRIGHT:HTTOP;
            if(p.Y>=ClientSize.Height-corner)return nearLeft?HTBOTTOMLEFT:nearRight?HTBOTTOMRIGHT:HTBOTTOM;
            return left?HTLEFT:HTRIGHT;
        }
        protected override void WndProc(ref Message m)
        {
            switch(m.Msg){
                case WM_STYLECHANGING:
                    base.WndProc(ref m);
                    if(m.WParam==(IntPtr)GWL_STYLE && m.LParam!=IntPtr.Zero){
                        // Preserve native resizing when WinForms reapplies its styles.
                        const int styleNew=sizeof(int); // STYLESTRUCT.styleNew follows styleOld
                        Marshal.WriteInt32(m.LParam,styleNew,Marshal.ReadInt32(m.LParam,styleNew)|WS_THICKFRAME);
                    }
                    return;
                case WM_NCCALCSIZE:case WM_NCPAINT:
                    m.Result=IntPtr.Zero;return;
                case WM_NCACTIVATE:
                    // Retain native activation, but tell DefWindowProc to skip repainting
                    // WS_THICKFRAME over the themed resize margin when focus changes.
                    m.LParam=(IntPtr)(-1);
                    base.WndProc(ref m);
                    return;
                case WM_NCHITTEST:
                    long xy=m.LParam.ToInt64();
                    var p=new Point(unchecked((short)xy),unchecked((short)(xy>>16)));
                    m.Result=(IntPtr)HitTest(PointToClient(p));return;
                case WM_GETMINMAXINFO:
                    base.WndProc(ref m);
                    if(m.LParam==IntPtr.Zero)return;
                    var screen=Screen.FromHandle(m.HWnd);
                    var work=screen.WorkingArea;
                    var info=(MinMaxInfo)Marshal.PtrToStructure(m.LParam,typeof(MinMaxInfo));
                    info.maxPosition=new Point(work.X-screen.Bounds.X,work.Y-screen.Bounds.Y);
                    info.maxSize=new Point(work.Width,work.Height);
                    Marshal.StructureToPtr(info,m.LParam,false);
                    return;
            }
            base.WndProc(ref m);
        }
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            if(sidebarPixels<=0 || Padding.Left==0)return;
            int split=Padding.Left+sidebarPixels;
            using(var brush=new SolidBrush(sidebarColor))e.Graphics.FillRectangle(brush,0,0,split,ClientSize.Height);
            using(var pen=new Pen(separatorColor))e.Graphics.DrawLine(pen,split-1,0,split-1,ClientSize.Height);
        }
        void FrameColors(string theme,int sidebar)
        {
            if(theme!="dark" && theme!="light")return;
            bool dark=theme=="dark";
            sidebarPixels=Math.Max(0,Math.Min(sidebar,ClientSize.Width));
            BackColor=dark?Color.FromArgb(18,21,29):Color.FromArgb(247,248,251);
            sidebarColor=dark?Color.FromArgb(25,29,39):Color.FromArgb(240,243,248);
            separatorColor=dark?Color.FromArgb(48,56,72):Color.FromArgb(230,233,240);
            Invalidate();
        }
        void SendFrameState()
        {
            Post(new{type="window",maximized,nativeDrag});
        }
        void UpdateFrame()
        {
            if(closed || WindowState==FormWindowState.Minimized)return;
            bool zoom=WindowState==FormWindowState.Maximized;
            if(maximized==zoom)return;
            maximized=zoom;
            Padding=zoom?Padding.Empty:new Padding(grip);
            if(started)SendFrameState();
        }
        void WindowCommand(string kind)
        {
            int command;
            switch(kind){
                case "minimize":command=SC_MINIMIZE;break;
                case "maximize":command=SC_MAXIMIZE;break;
                case "restore":command=SC_RESTORE;break;
                case "close":command=SC_CLOSE;break;
                case "drag":
                    if(nativeDrag || (Control.MouseButtons & MouseButtons.Left)==0)return;
                    var point=Cursor.Position;
                    ReleaseCapture();
                    PostMessage(Handle,WM_NCLBUTTONDOWN,(IntPtr)HTCAPTION,(IntPtr)((point.X&0xffff)|(point.Y<<16)));
                    return;
                default:return;
            }
            // Post rather than closing or entering a system move loop in a WebView2 callback.
            PostMessage(Handle,WM_SYSCOMMAND,(IntPtr)command,IntPtr.Zero);
        }
    }
}
