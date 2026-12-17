using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LabQueue
{
    // The one-minute history is deliberately scalar. Process lists and task data live only in the current reply.
    public sealed class TrendPoint
    {
        public string uuid,sampledAt;
        public int? gpuUtilization,nvidiaUtilization,memoryBusyPercent,temperature,powerWatts,powerLimitWatts,smClockMHz,memoryClockMHz;
        public double? utilizationSeconds,memoryPercent;
        internal DateTime time;
    }

    internal sealed class GpuTrend
    {
        readonly Queue<TrendPoint> samples=new Queue<TrendPoint>();
        public void Add(Card g)
        {
            DateTime at;
            if(g==null || g.uuid=="SIMULATED" || !DateTime.TryParseExact(g.sampledAt,"o",
                CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out at))return;
            at=at.ToUniversalTime();
            string uuid=g.error==null?g.uuid:samples.Count>0?samples.Peek().uuid:null;
            if(String.IsNullOrEmpty(uuid))return;
            if(samples.Count>0 && samples.Peek().uuid!=uuid)samples.Clear();
            if(samples.Count>0 && at<=samples.Last().time)return;
            var point=new TrendPoint{uuid=uuid,sampledAt=at.ToString("o",CultureInfo.InvariantCulture),time=at};
            if(g.error==null){
                point.gpuUtilization=g.gpuUtilization;
                point.utilizationSeconds=g.gpuUtilization.HasValue?g.utilizationSeconds:null;
                point.nvidiaUtilization=g.nvidiaUtilization;
                point.memoryBusyPercent=g.memoryBusyPercent;
                if(g.totalMiB>0 && g.usedMiB>=0)point.memoryPercent=Math.Min(100,100.0*g.usedMiB/g.totalMiB);
                point.temperature=g.temperature;point.powerWatts=g.powerWatts;point.powerLimitWatts=g.powerLimitWatts;
                point.smClockMHz=g.smClockMHz;point.memoryClockMHz=g.memoryClockMHz;
            }
            samples.Enqueue(point);
            while(samples.Count>61 || (at-samples.Peek().time).TotalSeconds>60)samples.Dequeue();
        }
        public TrendPoint[] Since(DateTime from){return samples.Where(p=>p.time>=from).ToArray();}
    }

    // Shared read-only sampling for the desktop and a standalone MCP connection before service installation.
    internal sealed class LocalMonitor : IDisposable
    {
        readonly EngineCounters counters=new EngineCounters();
        readonly ActivityWindow activity=new ActivityWindow(60,10);
        public Reply Read(UsageLedger ledger=null,bool includeUsage=false,int year=0)
        {
            var gpu=Gpu.Read(null);
            var usage=counters.Collect(gpu);
            var now=DateTime.UtcNow;
            if(ledger!=null)ledger.Observe(gpu,usage,now,Common.Sid);
            var candidates=activity.Monitor(gpu,usage,now);
            return new Reply{mode="readonly",user=Environment.UserName,gpu=gpu,tasks=new List<TaskInfo>(),
                block="本机只读监测，尚未安装共享调度服务。",monitorCandidates=candidates,candidates=new List<Outside>(),
                usage=includeUsage && ledger!=null?ledger.Snapshot(Common.Sid,now,year,true):null};
        }
        public void Dispose(){counters.Dispose();}
    }
}
