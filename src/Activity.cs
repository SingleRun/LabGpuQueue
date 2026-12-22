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
        public readonly HashSet<int> incomplete=new HashSet<int>();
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
                if(adapter==null){card.counterWarning="无法匹配 Windows 显卡，暂不判断进程占用。";return null;}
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
                    if(!Identify(key,adapter.prefix,out pid,out engine))continue;
                    if(!last.Contains(key)){sample.incomplete.Add(pid);continue;}
                    var a=last[key].Sample;var b=instance.Sample;
                    long dt=b.TimeStamp100nSec-a.TimeStamp100nSec;
                    if(dt<=0 || dt>15*TimeSpan.TicksPerSecond || b.RawValue<a.RawValue)
                    {sample.incomplete.Add(pid);continue;}
                    // Drivers can report several intervals at once. Keep the raw delta
                    // until the full window has been integrated, including zero samples.
                    seconds=(double)dt/TimeSpan.TicksPerSecond;
                    sample.Add(pid,engine,100.0*(b.RawValue-a.RawValue)/dt);
                }
                foreach(InstanceData old in last.Values)
                {
                    int pid,engine;
                    if(!now.Contains(old.InstanceName) && Identify(old.InstanceName,adapter.prefix,out pid,out engine))
                        sample.incomplete.Add(pid);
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
                card.counterWarning="无法读取 Windows GPU 引擎统计，暂不判断进程占用。";
                return null;
            }
        }
        public void Dispose(){previous=null;category=null;adapter=null;}
    }

    internal sealed class ActivityWindow
    {
        sealed class Interval
        {
            public long from,to;
            public EngineLoad total;
            public Dictionary<string,EngineLoad> loads=new Dictionary<string,EngineLoad>();
        }
        readonly int window,threshold,processWindow;
        readonly List<Interval> frames=new List<Interval>();
        Dictionary<string,long> starts=new Dictionary<string,long>();
        long? previous;
        string device;
        public ActivityWindow(int windowSeconds,int thresholdPercent,int? processSeconds=null)
        {
            if(windowSeconds<6 || windowSeconds>1800 || thresholdPercent<1 || thresholdPercent>100)
                throw new ArgumentOutOfRangeException("GPU 观察窗口应为 6 至 1800 秒，阈值应为 1 至 100。");
            window=windowSeconds;threshold=thresholdPercent;processWindow=processSeconds??window;
        }
        static string Key(Outside p){return (p.ownerSid??p.user)+"/"+p.sessionId+"/"+p.pid+"/"+p.instance;}
        public void Forget(Outside item){starts.Remove(Key(item));}
        double Average(long now,long duration,string key)
        {
            var totals=new EngineLoad();
            long start=now-duration;
            foreach(var frame in frames)
            {
                if(frame.to<=start)continue;
                EngineLoad load=frame.total;
                if(key!=null && !frame.loads.TryGetValue(key,out load))continue;
                totals.Add(load,frame.to-Math.Max(start,frame.from));
            }
            return Math.Min(100,totals.Peak/duration);
        }
        public List<Outside> Monitor(Card card,EngineSample usage,DateTime now)
        {
            Filter(card,usage,now);
            return card.monitoring;
        }
        public void Filter(Card card,EngineSample usage,DateTime now){FilterAt(card,usage,now.Ticks);}
        public void FilterAt(Card card,EngineSample usage,long now)
        {
            const long second=TimeSpan.TicksPerSecond;
            card.windowSeconds=window;card.thresholdPercent=threshold;card.averagePercent=null;
            var detected=card.outside.Concat(card.graphics).ToList();
            card.graphics.Clear();card.outside=new List<Outside>();
            card.monitoring.Clear();card.observing=0;
            bool valid=card.error==null && usage!=null && !String.IsNullOrEmpty(card.uuid);
            if(!valid || device!=card.uuid || !previous.HasValue || now<=previous.Value || now-previous.Value>15*second)
            {
                frames.Clear();starts.Clear();
            }
            else
            {
                frames.Add(new Interval{from=previous.Value,to=now,total=usage.total});
                long cutoff=now-Math.Max(window,processWindow)*second;
                frames.RemoveAll(f=>f.to<=cutoff);
                if(now-frames[0].from>=window*second)card.averagePercent=Math.Round(Average(now,window*second,null),1);
            }
            previous=now;device=card.uuid;
            var next=new Dictionary<string,long>();
            foreach(var p in detected)
            {
                bool compute=p.gpuType!="G" && p.gpuType!="C+G";
                p.observedSeconds=0;p.averagePercent=p.processAveragePercent=null;
                string key=Key(p);
                EngineLoad load;
                if(!valid || usage.incomplete.Contains(p.pid) || !usage.processes.TryGetValue(p.pid,out load) ||
                    Double.IsNaN(load.Peak) || Double.IsInfinity(load.Peak))
                {
                    p.candidateReason="no_counter";
                    if(compute){card.unmeasured.Add(p);card.monitoring.Add(p);}
                    // A subsequent valid counter delta starts at this observation.
                    if(card.error==null)next[key]=now;
                    continue;
                }
                long start;
                if(!starts.TryGetValue(key,out start))start=now;
                next[key]=start;
                if(start<now)frames[frames.Count-1].loads[key]=load;
                p.observedSeconds=(int)Math.Min(processWindow,(now-start)/second);
                if(p.observedSeconds<processWindow)
                {
                    // Only measured intervals contribute to the preview. Qualification still needs a full window.
                    if(now>start)p.averagePercent=Math.Round(Average(now,now-start,key),2);
                    p.candidateReason="warming_up";
                    // Avoid listing idle desktop windows while allowing active mixed/graphics workloads.
                    if(compute || load.Peak>=threshold)card.monitoring.Add(p);
                    continue;
                }
                double mean=Average(now,processWindow*second,key);
                p.processAveragePercent=mean;p.averagePercent=Math.Round(mean,2);
                p.candidateReason=mean>=threshold?null:"below_threshold";
                if(mean>=threshold)card.outside.Add(p);
                else if(compute)card.monitoring.Add(p);
            }
            starts=next;
            card.observing=card.monitoring.Count(p=>p.candidateReason=="warming_up");
            if(card.unmeasured.Count>0 && card.counterWarning==null)card.counterWarning=Card.MissingCounters;
        }
    }
}
