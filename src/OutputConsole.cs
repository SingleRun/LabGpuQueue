using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace LabQueue
{
    // A separate console in the submitter's session. Never attach it to the training job.
    internal static class OutputConsole
    {
        static void Drain(ref StreamReader reader,string path,char[] buffer,bool final)
        {
            if(reader==null)
            {
                if(!File.Exists(path)) return;
                reader=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,
                    FileShare.ReadWrite|FileShare.Delete),new UTF8Encoding(false),true,8192);
            }
            // Keep polling state even if a very verbose program outpaces its console.
            for(int count=0;final || count<64;count++)
            {
                int n=reader.Read(buffer,0,buffer.Length);
                if(n==0) break;
                Console.Write(buffer,0,n);
            }
        }
        public static int Run(string id)
        {
            if(!Common.ValidId(id)) return 125;
            Console.OutputEncoding=new UTF8Encoding(false);
            string path=Common.LogPath(id);
            int viewerPid;
            using(var current=Process.GetCurrentProcess())viewerPid=current.Id;
            StreamReader reader=null;
            try
            {
                var buffer=new char[8192];
                var poll=Stopwatch.StartNew();
                bool first=true;
                int misses=0;
                while(true)
                {
                    if(first || poll.ElapsedMilliseconds>=900)
                    {
                        var r=Wire.Query("get",id);
                        poll.Restart();
                        if(!r.ok)
                        {
                            if(++misses>=3 || r.code=="not_found")
                            {
                                if(!first) Drain(ref reader,path,buffer,true);
                                Console.WriteLine("\n[GPUQ] 无法继续读取状态。"+r.message);
                                break;
                            }
                            Thread.Sleep(400);
                            continue;
                        }
                        misses=0;
                        var task=r.task;
                        if(task==null || !task.mine || task.Manual) return 125;
                        if(first)
                        {
                            Console.Title=Common.ProductName+" · 实验输出 · "+task.name+" · "+id;
                            Console.WriteLine("[GPUQ] {0}   {1}   {2}",task.name,task.user,id);
                            Console.WriteLine("[GPUQ] 实时输出 · 关闭窗口不会停止实验。取消实验请使用队列看板。");
                            Console.WriteLine("[GPUQ] 日志  "+path+"\n");
                            first=false;
                        }
                        if(!task.commandRunning || (task.terminalPid.HasValue && task.terminalPid!=viewerPid))
                        {
                            Drain(ref reader,path,buffer,true);
                            Console.WriteLine("\n[GPUQ] "+Labels.State(task.status)+
                                (task.exitCode.HasValue?"    退出码 "+task.exitCode:"")+"    "+task.reason);
                            break;
                        }
                    }
                    Drain(ref reader,path,buffer,false);
                    Thread.Sleep(120);
                }
                if(Common.TestId=="" && !Console.IsInputRedirected)
                {
                    Console.WriteLine("[GPUQ] 按任意键关闭，5 分钟后自动关闭。");
                    var timer=Stopwatch.StartNew();
                    while(timer.Elapsed.TotalMinutes<5 && !Console.KeyAvailable) Thread.Sleep(250);
                }
                return 0;
            }
            finally {if(reader!=null) reader.Dispose();}
        }
    }
}
