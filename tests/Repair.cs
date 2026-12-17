using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;

namespace LabQueue
{
    // A demo-only run of the fixed supervisor with the real, signed old and new releases.
    // The caller creates a fresh test-* directory and an empty queue just for this test.
    internal static class RepairTest
    {
        static int Main()
        {
            string id=Environment.GetEnvironmentVariable("GPUQ_TEST_ID")??"";
            if(!Regex.IsMatch(id,@"\A[0-9a-f]{16}\z") || WindowsIdentity.GetCurrent().IsSystem)return 2;
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LabGpuQueue","test-"+id);
            var store=new ReleaseStore(Path.Combine(root,"app"),Path.Combine(root,"preview"));
            try{
                string previous=store.Current().service;
                var old=store.VerifyFolder(previous);
                var plan=store.Plan();
                var target=store.VerifyFolder(plan.target);
                if(previous!="1.3.0" || plan.phase!="waiting" || plan.previous.service!=old.version ||
                    plan.previous.desktop!=old.version || plan.desktopOnly || target.version!=BuildVersion.Value)return 3;
                using(var host=new Supervisor(store)){
                    host.TestStart();
                    try{
                        var timer=Stopwatch.StartNew();
                        while(timer.Elapsed.TotalSeconds<32 && ReleaseStore.Pending(store.Plan()))Thread.Sleep(200);
                        var current=store.Current();
                        if(current.service!=target.version || current.desktop!=target.version ||
                            store.Plan().phase!="completed")throw new Exception("Unexpected repair state: "+store.Plan().phase);
                        using(var status=Process.Start(new ProcessStartInfo(Path.Combine(store.Root,"gpuq.exe"),"--demo updates --json"){
                            CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true
                        })){
                            string reply=status.StandardOutput.ReadToEnd();
                            status.WaitForExit();
                            if(status.ExitCode!=0 || !reply.Contains("\"ok\":true") ||
                                !reply.Contains("\"service\":\""+target.version+"\""))throw new Exception("Stable client failed after repair.");
                        }
                        Console.WriteLine("PASS  signed v"+previous+" -> v"+target.version+" via installer plan and fixed demo supervisor");
                    }finally{host.TestStop();}
                }
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
    }
}
