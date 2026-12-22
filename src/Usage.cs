using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;

namespace LabQueue
{
    public sealed class UsageDay
    {
        public string date;
        public double activeSeconds,queueSeconds;
    }
    public sealed class UsageReport
    {
        public string today,started,warning,timezone="Asia/Shanghai";
        public List<UsageDay> days=new List<UsageDay>();
    }
    // Private to the scheduler. The public report is always a copy for the pipe caller.
    public sealed class UsageFile
    {
        public int version=1;
        public string started;
        public Dictionary<string,Dictionary<string,UsageDay>> accounts=
            new Dictionary<string,Dictionary<string,UsageDay>>();
    }

    internal sealed class UsageLedger
    {
        const string Format="yyyy-MM-dd";
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        // All clients share the same calendar, including RDP clients in other time zones.
        public static DateTime Local(DateTime utc) {return DateTime.SpecifyKind(utc.AddHours(8),DateTimeKind.Unspecified);}
        public static string Key(DateTime day) {return day.ToString(Format,Inv);}
        public static DateTime Day(string key) {return DateTime.ParseExact(key,Format,Inv);}
        readonly string path;
        readonly UsageFile file;
        DateTime lastGpu,lastQueue,lastWrite;
        string warning;
        bool dirty,readError;
        internal bool Healthy {get{return warning==null && !readError;}}

        public UsageLedger(string dir,DateTime now)
        {
            lastQueue=lastWrite=now;
            path=dir==null?null:Path.Combine(dir,"usage.json");
            if(path!=null && File.Exists(path))
            {
                try
                {
                    var loaded=Common.Parse<UsageFile>(File.ReadAllText(path,Common.Utf8));
                    if(loaded==null || loaded.version!=1 || loaded.accounts==null) throw new InvalidDataException();
                    Day(loaded.started);
                    foreach(var a in loaded.accounts.Values)
                        foreach(var pair in a)
                        {
                            Day(pair.Key);
                            var d=pair.Value;
                            if(d.date!=pair.Key || d.activeSeconds<0 || d.queueSeconds<0 ||
                               d.activeSeconds>86400 || d.queueSeconds>86400) throw new InvalidDataException();
                        }
                    file=loaded;
                    return;
                }
                catch
                {
                    // Preserve a damaged file for the administrator and keep dispatch operational.
                    readError=true;
                    warning="用量文件读取失败，暂时只显示本次运行的记录。请管理员检查 usage.json。";
                }
            }
            file=new UsageFile{started=Key(Local(now))};
            dirty=true;
            Flush(now,true);
        }
        void Credit(string sid,DateTime start,DateTime end,bool gpu)
        {
            if(end<=start || String.IsNullOrEmpty(sid)) return;
            Dictionary<string,UsageDay> days;
            if(!file.accounts.TryGetValue(sid,out days))
                file.accounts[sid]=days=new Dictionary<string,UsageDay>();
            DateTime from=Local(start),until=Local(end);
            while(from<until)
            {
                DateTime stop=from.Date.AddDays(1);
                if(stop>until) stop=until;
                string key=Key(from);
                UsageDay d;
                if(!days.TryGetValue(key,out d)) days[key]=d=new UsageDay{date=key};
                double seconds=(stop-from).TotalSeconds;
                if(gpu) d.activeSeconds=Math.Min(86400,d.activeSeconds+seconds);
                else d.queueSeconds=Math.Min(86400,d.queueSeconds+seconds);
                from=stop;dirty=true;
            }
        }

        // Called before removing managed, recognized or below-threshold processes.
        // Require a verified process token and positive engine time.
        public void Observe(Card raw,EngineSample engines,DateTime now,string onlySid=null)
        {
            var previous=lastGpu;
            lastGpu=raw.error==null?now:default(DateTime);
            if(engines==null || raw.error!=null || previous==default(DateTime) ||
               now<=previous || (now-previous).TotalSeconds>15) return;
            var seen=new HashSet<string>();
            foreach(var p in raw.outside)
            {
                EngineLoad busy;
                if(p.ownerSid==null || p.attribution!="token" || (onlySid!=null && p.ownerSid!=onlySid) ||
                   !engines.processes.TryGetValue(p.pid,out busy) || !(busy.Peak>0) || !seen.Add(p.ownerSid)) continue;
                Credit(p.ownerSid,previous,now,true);
            }
        }
        public void Account(Record running,DateTime now)
        {
            if(now<=lastQueue) return;
            var previous=lastQueue;
            lastQueue=now;
            if(running==null)return;
            bool paused=running.status=="paused";
            if(!paused && (running.status!="running" || running.RunSince==null))return;
            DateTime start=Common.Date(paused?running.pauseStartedAt:running.RunSince);
            DateTime limit=paused?Common.Date(running.pauseUntil):running.minutes==0?DateTime.MaxValue:
                start.AddMinutes(running.minutes).AddTicks(running.limitStartTicks-running.runTicks);
            if(start<previous)start=previous;
            if(now>limit)now=limit;
            if(now>start)Credit(running.sid,start,now,false);
        }
        public UsageReport Snapshot(string sid,DateTime now,int year=0,bool calendarView=false)
        {
            var result=new UsageReport{today=Key(Local(now)),started=file.started,warning=warning};
            Dictionary<string,UsageDay> days;
            if(!file.accounts.TryGetValue(sid,out days)) return result;
            string floor=(Local(now).Year-4).ToString("0000",Inv)+"-01-01";
            string prefix=year.ToString("0000",Inv)+"-";
            // A desktop calendar needs its visible period plus the current seven-day summary.
            string recent=calendarView?Key(Local(now).Date.AddDays(year==0?-364:-6)):null;
            foreach(var item in days.Values)
            {
                if(String.CompareOrdinal(item.date,floor)<0)continue;
                bool match=year==0?!calendarView:item.date.StartsWith(prefix,StringComparison.Ordinal);
                if(!match && (!calendarView || String.CompareOrdinal(item.date,recent)<0))continue;
                result.days.Add(new UsageDay {date=item.date,activeSeconds=Math.Round(item.activeSeconds,3),
                                             queueSeconds=Math.Round(item.queueSeconds,3)});
            }
            result.days.Sort((a,b)=>String.CompareOrdinal(a.date,b.date));
            return result;
        }
        public void Flush(DateTime now,bool force=false)
        {
            if(!dirty || path==null || readError || (!force && (now-lastWrite).TotalSeconds<30)) return;
            lastWrite=now;
            try
            {
                string floor=(Local(now).Year-4).ToString("0000",Inv)+"-01-01";
                foreach(var days in file.accounts.Values)
                    foreach(var key in days.Keys.Where(k=>String.CompareOrdinal(k,floor)<0).ToArray()) days.Remove(key);
                var bytes=Common.Utf8.GetBytes(Common.Json(file));
                string tmp=path+".tmp";
                using(var f=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None))
                {f.Write(bytes,0,bytes.Length);f.Flush(true);}
                if(File.Exists(path)) File.Replace(tmp,path,null);else File.Move(tmp,path);
                dirty=false;warning=null;
            }
            catch {warning="用量尚未保存，正在重试。请管理员检查磁盘和目录权限。";}
        }
    }
}
