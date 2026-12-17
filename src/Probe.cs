using System;
using System.Diagnostics;
using System.Threading;

namespace LabQueue
{
    internal static class Probe
    {
        public static Reply Run(int seconds,int threshold,string csv=null)
        {
            if(seconds<6 || seconds>1800 || threshold<1 || threshold>100)
                return Reply.Fail("invalid","观察时长须为 6 至 1800 秒，阈值须为 1 至 100。");
            if(csv!=null && (!String.Equals(System.IO.Path.GetExtension(csv),".csv",StringComparison.OrdinalIgnoreCase) ||
               System.IO.File.Exists(csv) || !System.IO.Directory.Exists(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(csv)))))
                return Reply.Fail("invalid","请在已有目录中指定新的 .csv 文件，已有文件不会被覆盖。");
            var history=csv==null?null:new GpuHistory();
            var window=new ActivityWindow(seconds,threshold);
            var timer=Stopwatch.StartNew();
            Card gpu;
            System.Collections.Generic.List<Outside> candidates;
            using(var counters=new EngineCounters())
            {
                DateTime? started=null;
                do
                {
                    gpu=Gpu.Read(null);
                    if(gpu.error!=null) return Reply.Fail("gpu_error",gpu.error);
                    var usage=counters.Collect(gpu);
                    var now=DateTime.UtcNow;
                    if(started==null) started=now;
                    candidates=window.Monitor(gpu,usage,now);
                    if(history!=null)history.Add(gpu);
                    if((now-started.Value).TotalSeconds>=seconds || timer.Elapsed.TotalSeconds>seconds+15) break;
                    Thread.Sleep(3000);
                }while(true);
            }
            string message="独立只读检测，不核对正式队列的进程树。";
            if(history!=null){
                var rows=history.Since(DateTime.MinValue);
                GpuHistory.Write(csv,rows,false);
                message+="已导出 "+rows.Length+" 条整卡采样。";
            }
            return new Reply {gpu=gpu,mode="probe",message=message,monitorCandidates=candidates};
        }
    }
}
