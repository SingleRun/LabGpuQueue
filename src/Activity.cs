using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace LabQueue
{
    // Busy time adds across processes on the SAME hardware engine. Independent
    // engines may run simultaneously; their percentages must never be summed.
    internal sealed class EngineLoad
    {
        readonly Dictionary<int,double> engines=new Dictionary<int,double>();
        public void Add(int engine,double amount)
        {
            if(amount==0)return;
            double value;
            engines.TryGetValue(engine,out value);
            engines[engine]=Math.Max(0,value+amount);
        }
        public void Add(EngineLoad other,double weight)
        {
            foreach(var pair in other.engines)Add(pair.Key,pair.Value*weight);
        }
        public double Peak {get{return engines.Count==0?0:engines.Values.Max();}}
        public static int Percent(double value){return (int)Math.Round(Math.Max(0,Math.Min(100,value)),MidpointRounding.AwayFromZero);}
    }
    internal sealed class EngineSample
    {
        public readonly EngineLoad total=new EngineLoad();
        public readonly Dictionary<int,EngineLoad> processes=new Dictionary<int,EngineLoad>();
        public void Add(int pid,int engine,double value)
        {
            EngineLoad process;
            if(!processes.TryGetValue(pid,out process))processes[pid]=process=new EngineLoad();
            process.Add(engine,value);
            total.Add(engine,value);
        }
    }

    internal sealed class EngineCounters : IDisposable
    {
        PerformanceCounterCategory category;
        InstanceDataCollection previous;
        WindowsGpu adapter;
        // GPU Engine instance names contain the adapter LUID, physical GPU and
        // engine ordinal. Two Copy engines on one card are still separate engines.
        internal static bool Identify(string key,string prefix,out int pid,out int engine)
        {
            pid=engine=0;
            if(String.IsNullOrEmpty(key) || key.Length<6 || String.IsNullOrEmpty(prefix))return false;
            int end=key.IndexOf('_',4);
            if(end<=4 || !key.StartsWith("pid_",StringComparison.OrdinalIgnoreCase) ||
                key.IndexOf(prefix,end+1,StringComparison.OrdinalIgnoreCase)!=end+1 ||
                !Int32.TryParse(key.Substring(4,end-4),out pid))return false;
            int begin=end+1+prefix.Length,split=key.IndexOf("_eng_",begin,StringComparison.OrdinalIgnoreCase);
            int phys,index;
            if(split<0 || !Int32.TryParse(key.Substring(begin,split-begin),out phys) || phys<0 || phys>65535)return false;
            end=key.IndexOf('_',split+5);
            if(end<0 || !Int32.TryParse(key.Substring(split+5,end-split-5),out index) || index<0 || index>65535)return false;
            engine=(phys<<16)|index;
            return true;
        }
        public EngineSample Collect(Card card)
        {
            try
            {
                if(card.error!=null){Dispose();return null;}
                if(adapter==null || adapter.pci!=card.pciBusId){
                    previous=null;
                    adapter=WindowsGpu.Find(card.pciBusId);
                }
                if(adapter==null){card.counterWarning="无法匹配 Windows 显卡，暂不判断账号占用。";return null;}
                if(category==null)category=new PerformanceCounterCategory("GPU Engine");
                var now=category.ReadCategory()["Running Time"];
                var last=previous;previous=now;
                if(now==null || last==null)return null;
                var sample=new EngineSample();
                double seconds=0;
                foreach(InstanceData instance in now.Values)
                {
                    string key=instance.InstanceName;
                    int pid,engine;
                    if(!Identify(key,adapter.prefix,out pid,out engine) || !last.Contains(key))continue;
                    var a=last[key].Sample;var b=instance.Sample;
                    long dt=b.TimeStamp100nSec-a.TimeStamp100nSec;
                    if(dt<=0 || dt>15*TimeSpan.TicksPerSecond || b.RawValue<a.RawValue)continue;
                    // Drivers can report several intervals at once. Keep the raw delta
                    // until the full window has been integrated, including zero samples.
                    seconds=(double)dt/TimeSpan.TicksPerSecond;
                    sample.Add(pid,engine,100.0*(b.RawValue-a.RawValue)/dt);
                }
                if(sample.processes.Count==0){
                    adapter=null;previous=null;
                    card.counterWarning="Windows GPU 引擎统计暂不可用。";
                    return null;
                }
                card.utilization=EngineLoad.Percent(sample.total.Peak);
                card.utilizationSource="windows";
                card.utilizationSeconds=Math.Round(seconds,2);
                return sample;
            }
            catch {
                Dispose();
                card.counterWarning="无法读取 Windows GPU 引擎统计，暂不判断账号占用。";
                return null;
            }
        }
        public void Dispose(){previous=null;category=null;adapter=null;}
    }

    internal sealed class ActivityWindow
    {
        sealed class Interval
        {
            public DateTime from,to;
            public EngineLoad total;
            public Dictionary<string,EngineLoad> usage=new Dictionary<string,EngineLoad>();
            public Dictionary<string,EngineLoad> byInstance=new Dictionary<string,EngineLoad>();
        }
        readonly int window,threshold;
        readonly List<Interval> frames=new List<Interval>();
        DateTime previous;
        string device;
        public ActivityWindow(int windowSeconds,int thresholdPercent)
        {
            if(windowSeconds<6 || windowSeconds>1800 || thresholdPercent<1 || thresholdPercent>100)
                throw new ArgumentOutOfRangeException("GPU 观察窗口应为 6 至 1800 秒，阈值应为 1 至 100。");
            window=windowSeconds;threshold=thresholdPercent;
        }
        static string Key(Outside p)
        {
            return p.attribution==null ? "session/"+p.sessionId : "user/"+p.user.ToUpperInvariant();
        }
        static string InstanceKey(Outside item){return item.pid+"/"+item.instance;}
        public void Forget(Outside item)
        {
            string key=Key(item),instance=InstanceKey(item);
            foreach(var frame in frames)
            {
                EngineLoad value;
                if(frame.byInstance.TryGetValue(instance,out value) && frame.usage.ContainsKey(key))
                {
                    frame.usage[key].Add(value,-1);
                    frame.byInstance.Remove(instance);
                }
            }
        }
        // The card and every account use identical interval boundaries and weights.
        // Choose the busiest engine AFTER integrating each engine over the window.
        double Average(DateTime start,string account)
        {
            var totals=new EngineLoad();
            foreach(var frame in frames)
            {
                EngineLoad load=frame.total;
                if(account!=null && !frame.usage.TryGetValue(account,out load))continue;
                double seconds=(frame.to-(frame.from>start ? frame.from : start)).TotalSeconds;
                totals.Add(load,seconds);
            }
            return Math.Min(100,totals.Peak/window);
        }
        // Only local read-only monitoring exposes the full list of unconfirmed compute processes.
        public List<Outside> Monitor(Card card,EngineSample usage,DateTime now)
        {
            var detected=card.outside;
            Filter(card,usage,now);
            return detected.Except(card.outside).ToList();
        }
        public void Filter(Card card,EngineSample usage,DateTime now)
        {
            card.windowSeconds=window;card.thresholdPercent=threshold;card.averagePercent=null;
            var candidates=card.outside;card.outside=new List<Outside>();
            foreach(var p in candidates){
                p.candidateReason="warming_up";p.averagePercent=null;p.observedSeconds=0;
            }
            bool changed=device!=card.uuid;device=card.uuid;
            if(changed || previous==default(DateTime) || now<=previous || (now-previous).TotalSeconds>15 || usage==null || card.error!=null)
            {
                frames.Clear();previous=now;
                card.observing=candidates.Count;
                if(usage==null && candidates.Count>0)
                {
                    card.unmeasured=candidates;
                    foreach(var p in candidates)p.candidateReason="no_counter";
                    if(card.counterWarning==null)card.counterWarning="等待 Windows GPU 计数器，暂不判断。";
                }
                return;
            }
            var frame=new Interval {from=previous,to=now,total=usage.total};
            previous=now;
            var measured=new List<Outside>();
            foreach(var p in candidates)
            {
                EngineLoad value;
                if(!usage.processes.TryGetValue(p.pid,out value)){p.candidateReason="no_counter";card.unmeasured.Add(p);continue;}
                string key=Key(p);
                if(!frame.usage.ContainsKey(key))frame.usage[key]=new EngineLoad();
                frame.usage[key].Add(value,1);
                frame.byInstance[InstanceKey(p)]=value;
                measured.Add(p);
            }
            frames.Add(frame);
            var start=now.AddSeconds(-window);
            frames.RemoveAll(f=>f.to<=start);
            if(card.unmeasured.Count>0)card.counterWarning="部分计算进程缺少计数器，暂不判断。";
            int observed=(int)Math.Min(window,(now-frames[0].from).TotalSeconds);
            if(observed>=window)card.averagePercent=Math.Round(Average(start,null),1);
            var accounts=new Dictionary<string,double>();
            foreach(var p in measured)
            {
                p.observedSeconds=observed;
                if(observed<window){card.observing++;continue;}
                string key=Key(p);
                double average;
                if(!accounts.TryGetValue(key,out average))accounts[key]=average=Average(start,key);
                p.averagePercent=Math.Round(average,1);
                p.candidateReason=average>=threshold?null:"below_threshold";
                if(average>=threshold)card.outside.Add(p);
            }
        }
    }
}
