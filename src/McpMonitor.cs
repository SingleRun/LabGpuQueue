using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace LabQueue
{
    // The service already samples for all clients. Only an explicitly requested, standalone read
    // starts a temporary collector, scoped to this stdio connection and stopped on idle or EOF.
    internal sealed class McpMonitor : IDisposable
    {
        readonly object gate=new object();
        Timer timer;
        LocalMonitor local;
        GpuTrend history;
        Reply latest;
        DateTime lastRequest;
        bool closed;

        void Reset()
        {
            if(timer!=null)timer.Dispose();
            if(local!=null)local.Dispose();
            timer=null;local=null;latest=null;history=null;
        }
        void Collect()
        {
            latest=local.Read();
            history.Add(latest.gpu);
        }
        void Tick(object source)
        {
            lock(gate){
                if(closed || source!=local)return;
                if((DateTime.UtcNow-lastRequest).TotalSeconds>=75){Reset();return;}
                try {
                    if(!Common.ReadOnly()){Reset();return;}
                    Collect();
                }catch(Exception ex){latest=Reply.Fail("gpu_error",Common.Clean(ex.Message,200));}
                timer.Change(3000,Timeout.Infinite);
            }
        }
        public Reply Status(bool activeOnly,bool includeTrend,bool includeReleases=false)
        {
            if(!Common.ReadOnly()){
                lock(gate)Reset();
                return Wire.Call(new Request{op="status",activeOnly=activeOnly,includeTrend=includeTrend,
                    client="mcp",clientVersion=BuildVersion.Value,includeReleases=includeReleases});
            }
            lock(gate){
                lastRequest=DateTime.UtcNow;
                if(local==null){
                    local=new LocalMonitor();history=new GpuTrend();
                    try {
                        Collect();
                        timer=new Timer(Tick,local,3000,Timeout.Infinite);
                    }catch{Reset();throw;}
                }
                latest.trend=includeTrend?history.Since(DateTime.UtcNow.AddSeconds(-60)):null;
                return latest;
            }
        }
        public void Dispose(){lock(gate){closed=true;Reset();}}

        internal static readonly string[] Metrics={"gpuUtilization","memoryPercent","memoryBusyPercent",
            "nvidiaUtilization","temperature","powerWatts","powerLimitWatts","smClockMHz","memoryClockMHz"};
        static Map Project(TrendPoint p,string[] metrics)
        {
            var values=new Map{{"sampledAt",p.sampledAt}};
            foreach(var metric in metrics){
                switch(metric){
                    case "gpuUtilization":values[metric]=p.gpuUtilization;values["utilizationSeconds"]=p.utilizationSeconds;break;
                    case "memoryPercent":values[metric]=p.memoryPercent.HasValue?(double?)Math.Round(p.memoryPercent.Value,2):null;break;
                    case "memoryBusyPercent":values[metric]=p.memoryBusyPercent;break;
                    case "nvidiaUtilization":values[metric]=p.nvidiaUtilization;break;
                    case "temperature":values[metric]=p.temperature;break;
                    case "powerWatts":values[metric]=p.powerWatts;break;
                    case "powerLimitWatts":values[metric]=p.powerLimitWatts;break;
                    case "smClockMHz":values[metric]=p.smClockMHz;break;
                    case "memoryClockMHz":values[metric]=p.memoryClockMHz;break;
                }
            }
            return values;
        }
        internal static Map Report(Reply reply,string[] metrics,int seconds,DateTime now)
        {
            if(!reply.ok)throw new Problem(reply.code,reply.message);
            var gpu=reply.gpu;
            if(gpu==null || gpu.error!=null)throw new Problem("gpu_error",gpu==null?"正在检测 GPU。":gpu.error);
            if(reply.trend==null)throw new Problem("unsupported","当前调度服务尚不支持趋势，请同步更新服务。");
            var since=now.AddSeconds(-seconds);
            var rows=reply.trend.Where(p=>p.uuid==gpu.uuid && Common.Date(p.sampledAt)>=since)
                .Select(p=>Project(p,metrics)).ToArray();
            return new Map{{"ok",true},{"mode",reply.mode},{"device",gpu.name},{"uuid",gpu.uuid},
                {"sampledAt",gpu.sampledAt},{"seconds",seconds},{"metrics",metrics},{"samples",rows},
                {"windowSeconds",gpu.windowSeconds},{"processWindowSeconds",60},{"thresholdPercent",gpu.thresholdPercent},
                {"averagePercent",gpu.averagePercent},{"counterWarning",gpu.counterWarning},
                {"sustained",gpu.outside},{"monitorCandidates",reply.monitorCandidates??new List<Outside>()}};
        }
    }
}
