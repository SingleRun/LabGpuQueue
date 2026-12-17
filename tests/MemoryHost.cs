// Off-screen harness for the actual release form. No navigation or changes to the shared service.
using System;
using System.Reflection;
using System.Windows.Forms;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
class MemoryHost {
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread] static int Main(string[] args) {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var asm=Assembly.LoadFrom(args[0]);
        bool demo=args.Length<3 || args[2]!="readonly";
        var type=asm.GetType("LabQueue.Board");
        var form=(Form)Activator.CreateInstance(type,new object[]{false,demo});
        form.StartPosition=FormStartPosition.Manual;
        form.Location=new Point(-16000,-16000);
        form.ShowInTaskbar=false;
        bool busy=false;
        var timer=new Timer {Interval=400};
        timer.Tick+=async (s,e)=>{
            if(busy)return;
            if(File.Exists(args[1]+".stop")){timer.Stop();Application.Exit();return;}
            if(File.Exists(args[1]+".min")){
                if(!form.Visible){
                    var tray=(NotifyIcon)type.GetField("tray",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(form);
                    tray.ContextMenuStrip.Items[0].PerformClick();
                }
                form.WindowState=FormWindowState.Minimized;
                return;
            }
            if(File.Exists(args[1]+".tray")){
                if(form.Visible)form.Close();
                return;
            }
            if(File.Exists(args[1]+".ready"))return;
            busy=true;
            try {
                var w=form.Controls[0];
                var core=w.GetType().GetProperty("CoreWebView2").GetValue(w,null);
                if(core==null)return;
                string selector=demo?"[data-mode=demo]":"[data-mode=readonly] .trend";
                var execute=core.GetType().GetMethod("ExecuteScriptAsync",new[]{typeof(string)});
                var task=(Task<string>)execute.Invoke(core,new object[]{"!!document.querySelector('"+selector+"')"});
                if((await task)!="true")return;
                string device=await (Task<string>)execute.Invoke(core,new object[]{"document.querySelector('.hero h2').textContent"});
                File.WriteAllText(args[1]+".ready",form.ClientSize.ToString()+" "+device);
            }finally{busy=false;}
        };
        timer.Start();Application.Run(form);timer.Dispose();return 0;
    }
}
