using System;
using System.Collections.Generic;

namespace LabQueue
{
    // Public, owner-only snapshot. Incomplete windows never report partial means.
    public sealed class ClaimActivity
    {
        public int observedSeconds;
        public bool available;
        public double? cpuPercent, gpuPercent, ioKBps;
    }

    // One window per live claim. Times are monotonic 100 ns ticks, CPU is the
    // sum of user and kernel time (one fully busy logical processor = 100%).
    internal sealed class ClaimWindow
    {
        const long Second=TimeSpan.TicksPerSecond, Window=60*Second;
        sealed class Interval
        {
            public long from,to,cpu,bytes;
            public double gpu;
        }
        readonly Queue<Interval> frames=new Queue<Interval>();
        long previous,cpu,bytes;
        string device;
        public ClaimActivity Current { get; private set; }

        public bool Complete { get; private set; }

        public ClaimWindow(){Reset();}
        public void Reset()
        {
            frames.Clear();
            device=null;
            Complete=false;
            Current=new ClaimActivity();
        }
        public void Add(string uuid,long now,long cpuTicks,long ioBytes,double gpuPercent)
        {
            if(String.IsNullOrEmpty(uuid) || cpuTicks<0 || ioBytes<0 || gpuPercent<0 ||
               Double.IsNaN(gpuPercent) || Double.IsInfinity(gpuPercent)){Reset();return;}
            if(device!=uuid || now<=previous || now-previous>15*Second || cpuTicks<cpu || ioBytes<bytes)
                Reset();
            if(device!=null)
                frames.Enqueue(new Interval{from=previous,to=now,cpu=cpuTicks-cpu,bytes=ioBytes-bytes,gpu=gpuPercent});
            previous=now;cpu=cpuTicks;bytes=ioBytes;device=uuid;
            var start=now-Window;
            while(frames.Count>0 && frames.Peek().to<=start)frames.Dequeue();
            var result=new ClaimActivity{available=true};
            Complete=false;
            if(frames.Count>0)
                result.observedSeconds=(int)(Math.Min(Window,now-frames.Peek().from)/Second);
            if(result.observedSeconds==60)
            {
                // Only the oldest interval can straddle the rolling cutoff.
                double work=0,traffic=0,busy=0;
                foreach(var f in frames)
                {
                    long ticks=f.to-Math.Max(start,f.from);
                    double fraction=(double)ticks/(f.to-f.from);
                    work+=f.cpu*fraction;
                    traffic+=f.bytes*fraction;
                    busy+=f.gpu*ticks;
                }
                // Compare before rounding. 1 KB = 1000 bytes. No per-sample veto.
                double meanCpu=work*100/Window,meanGpu=busy/Window,meanIO=traffic/60/1000;

                Complete=meanCpu<5 && meanGpu<5 && meanIO<100;
                result.cpuPercent=Math.Round(meanCpu,3);
                result.gpuPercent=Math.Round(meanGpu,3);
                result.ioKBps=Math.Round(meanIO,3);
            }
            Current=result;
        }
    }
}
