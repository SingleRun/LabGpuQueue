using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.ServiceProcess;
using System.Windows.Forms;

namespace LabQueue
{
    // Fixed entry points. Keep stdin, stdout, exit codes and the registered service PID intact.
    internal static class Launcher
    {
        [STAThread]
        static int Main(string[] args)
        {
            string root=AppDomain.CurrentDomain.BaseDirectory;
            var store=new ReleaseStore(root,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"LabGpuQueue"));
            try{
#if BOARD_ENTRY
                string dir=store.Folder(store.Current().desktop);
                string line="ui";
                foreach(var a in args){
                    if(a=="ui")continue;
                    if(a!="--usage" && a!="--demo" && a!="--restore")throw new ArgumentException("不支持的看板参数。");
                    line+=" "+a;
                }
                using(Process.Start(new ProcessStartInfo(Path.Combine(dir,ReleaseStore.Product+".exe"),line)
                    {UseShellExecute=false,WorkingDirectory=dir})){}
                return 0;
#else
                if(args.Length==1 && args[0]=="service"){
                    ServiceBase.Run(new Supervisor(store));return 0;
                }
                var path=store.Folder(store.Current().service);
                // Use the payload's application base so worker, CLI and native dependency discovery agree.
                var domain=AppDomain.CreateDomain("gpuq-client",null,new AppDomainSetup{ApplicationBase=path});
                return domain.ExecuteAssembly(Path.Combine(path,"gpuq.exe"),args);
#endif
            }catch(Exception e){
#if BOARD_ENTRY
                MessageBox.Show(e.Message,ReleaseStore.Product,MessageBoxButtons.OK,MessageBoxIcon.Error);
#else
                Console.Error.WriteLine(e.Message);
#endif
                return 4;
            }
        }
    }
}
