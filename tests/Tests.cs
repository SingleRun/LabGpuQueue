using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LabQueue
{
    internal static partial class Tests
    {
        static int checks;
        static void Check(bool condition,string test)
        {
            if(!condition) throw new Exception("FAIL - "+test);
            checks++; Console.WriteLine("PASS  "+test);
        }
        static Caller User(string id,int session=1)
        {
            return new Caller { Sid="sid-"+id, Name="Lab\\"+id, Session=session };
        }
        static Request Add(string name)
        {
            return new Request {op="submit",name=name,payload="private-data",minutes=45};
        }
        static void SharedPipeAccess()
        {
            // Give full access only to SYSTEM. Unlike the demo queue, this exercises the ACL
            // that the installed service uses for a real interactive client's CreateFile call.
            var system=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
            var users=new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid,null);
            var network=new SecurityIdentifier(WellKnownSidType.NetworkSid,null);
            var name="LabGpuQueue.acl."+Guid.NewGuid().ToString("N");
            using(var server=Host.CreatePort(name,system,true))
            using(var client=Wire.Client(name)){
                var ready=server.BeginWaitForConnection(null,null);
                client.Connect(1600);
                server.EndWaitForConnection(ready);
                var rules=client.GetAccessControl().GetAccessRules(true,false,typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
                var grant=rules.Single(x=>x.IdentityReference.Equals(users) && x.AccessControlType==AccessControlType.Allow).PipeAccessRights;
                Check((grant&PipeAccessRights.ReadAttributes)!=0 &&
                    (grant&(PipeAccessRights.CreateNewInstance|PipeAccessRights.ChangePermissions|PipeAccessRights.TakeOwnership))==0 &&
                    rules.Any(x=>x.IdentityReference.Equals(network) && x.AccessControlType==AccessControlType.Deny &&
                        x.PipeAccessRights==PipeAccessRights.FullControl),"shared pipe allows local attribute reads without server creation or network clients");
                Wire.Write(client,new Request{op="status"});
                var request=Wire.Read<Request>(server);
                var caller=Native.Identify(server);
                Wire.Write(server,new Reply{user=caller.Name});
                var reply=Wire.Read<Reply>(client);
                using(var process=Process.GetCurrentProcess())
                    Check(request.op=="status" && reply.ok && !String.IsNullOrEmpty(reply.user) &&
                        caller.Sid==Common.Sid && caller.Pid==process.Id && caller.Session==process.SessionId &&
                        caller.Admin==Common.Elevated(),"interactive account connects and round-trips its authenticated SID, PID and session through the production pipe ACL");
            }
        }
        static void Fairness(string temp)
        {
            var a=User("a");var b=User("b"); var c=User("c"); var admin=User("admin");admin.Admin=true;
            string first,waiter;
            var cfg=new Options {maxMinutes=30};
            using(var queue=new Scheduler(temp,cfg))
            {
                var all=new Reply[20];
                Parallel.For(0,all.Length,i=>all[i]=queue.Handle(User("a",i+1),Add("test "+i)));
                Check(all.All(x=>x.ok) && all.Count(x=>x.task.position==1)==1 &&
                    all.Where(x=>x.task.personal).Select(x=>x.task.personalPosition.Value).OrderBy(i=>i).SequenceEqual(Enumerable.Range(1,19)),
                    "concurrent same SID across sessions gets just one public place and a single ordered private list");
                var j=all.Single(x=>!x.task.personal).task;
                foreach(var extra in all.Where(x=>x.task.personal))Op(queue,a,"cancel",extra.task.id);
                Check(j.timeLimitMinutes==30 && j.position==1,"runtime cap and position");
                first=j.id;
                Check(queue.Handle(b,new Request{op="cancel",id=first}).code=="denied","other users cannot cancel");
                Check(queue.Handle(b,new Request{op="pause"}).code=="denied","ordinary users cannot pause");
                Check(queue.Handle(b,new Request{op="fetch",id=first}).code=="denied","no job by ID alone");
                var status=queue.Handle(b,new Request{op="status",id=first});
                Check(!Common.Json(status).Contains("private-data") && !Common.Json(status).Contains("sid-a") && !status.tasks[0].mine,
                    "status never exposes command, session token or SID");
                Check(Op(queue,b,"read-command",first).code=="denied" && Op(queue,admin,"read-command",first).code=="denied" &&
                    queue.Handle(admin,new Request{op="edit-command",id=first,revision=0,payload="overwrite"}).code=="denied",
                    "other users including administrators cannot read or edit a queued command");
                var orig=Op(queue,a,"read-command",first);
                Check(orig.payload=="private-data" && orig.revision==0 && orig.task.commandRevision==0 && status.tasks[0].commandRevision==null &&
                    !Common.Json(Op(queue,a,"get",first)).Contains("private-data"),"command access requires an explicit owner request");
                Check(queue.Handle(a,new Request{op="edit-command",id=first,revision=0,payload=""}).code=="invalid" &&
                    queue.Handle(a,new Request{op="edit-command",id=first,payload="missing revision"}).code=="invalid" &&
                    queue.Handle(a,new Request{op="edit-command",id=first,revision=0,payload=new string('x',Common.MaxPayload+1)}).code=="invalid",
                    "invalid edits leave the existing payload unchanged");
                var changes=new Reply[10];
                Parallel.For(0,changes.Length,i=>changes[i]=queue.Handle(User("a",i+1),
                    new Request{op="edit-command",id=first,revision=0,payload="edit-"+i}));
                var saved=changes.Single(x=>x.ok);
                Check(changes.Count(x=>x.code=="conflict")==9 && saved.task.id==first && saved.task.position==j.position &&
                    saved.task.submittedAt==j.submittedAt && saved.task.timeLimitMinutes==j.timeLimitMinutes && saved.revision==1 && saved.task.commandRevision==1 &&
                    saved.payload==null && Op(queue,a,"read-command",first).payload=="edit-"+Array.IndexOf(changes,saved),
                    "concurrent editors preserve the original slot and only one save wins");
                var running=queue.Waiting()[0]; running.status="running"; running.startedAt=Common.Now(); queue.state.lastSid=a.Sid;
                var live=Op(queue,a,"read-command",first);
                Check(live.ok && live.payload==running.payload && live.revision==1 && live.task.commandRevision==1 &&
                    live.task.commandRunning && !live.task.canEditCommand &&
                    Op(queue,b,"read-command",first).code=="denied" && Op(queue,admin,"read-command",first).code=="denied" &&
                    Op(queue,admin,"get",first).task.commandRevision==null,
                    "only the owner may inspect a running command and its revision");
                Check(queue.Handle(a,new Request{op="edit-command",id=first,revision=1,payload="late"}).code=="invalid_state" &&
                    running.payload==live.payload,"dispatch between reading and saving prevents a late edit");
                Check(queue.Handle(a,Add("a2")).ok,"one running and one waiting allowed");
                Check(queue.Handle(a,Add("a3")).task.personalPosition==2,"additional waiter stays private while running");
                waiter=queue.Handle(b,Add("b1")).task.id;queue.Handle(c,Add("c1"));
                Check(String.Join(",",queue.Waiting().Select(x=>x.name))=="b1,c1","skip immediate repeat with other users waiting");
                Check(queue.Handle(a,new Request {op="get",id=waiter}).task.position==1,"reported position reflects dispatch order");
                var changed=queue.Handle(b,new Request{op="edit-command",id=waiter,revision=0,payload="revised"});
                Check(changed.ok && changed.task.position==1 && String.Join(",",queue.Waiting().Select(x=>x.name))=="b1,c1",
                    "editing leaves multi-user fairness and order untouched");
                Check(queue.Handle(admin,new Request {op="pause"}).paused,"admin pauses new dispatches");
                Check(queue.Handle(admin,new Request {op="cancel",id=queue.Waiting().Last().id}).ok,"admin cancellation");
                Check(queue.state.jobs.Last().payload==null,"finished payload purged");
                File.Copy(Path.Combine(temp,"queue.json"),Path.Combine(temp,"snapshot.json"));
            }
            File.Copy(Path.Combine(temp,"snapshot.json"),Path.Combine(temp,"queue.json"),true);
            using(var queue=new Scheduler(temp,cfg))
            {
                Check(queue.state.paused && queue.Waiting().Count==1 && Op(queue,a,"status").personalQueue.count==2 && queue.Waiting()[0].id==waiter,"restart preserves pause and waiting order");
                var interrupted=Op(queue,a,"get",first).task;
                Check(interrupted.status=="paused" && interrupted.pauseCause=="interrupted" && !interrupted.commandRunning &&
                    interrupted.remainingSeconds>1195 && interrupted.canEditCommand && Op(queue,a,"read-command",first).payload!=null,
                    "restart reserves the interrupted task and retains its command without replay");
                Check(Op(queue,b,"read-command",waiter).revision==1 && Op(queue,b,"read-command",waiter).payload=="revised",
                    "the command version and replacement survive a scheduler restart");
                Check(queue.Handle(b,new Request {op="cancel",id=waiter}).ok,"owner can cancel");
                Check(Op(queue,b,"read-command",waiter).code=="invalid_state" && Op(queue,b,"get",waiter).task.commandRevision==null &&
                    queue.Handle(b,new Request{op="edit-command",id=waiter,revision=1,payload="late"}).code=="invalid_state",
                    "finished commands stay purged and cannot be edited");
                Check(queue.Handle(admin,new Request {op="resume"}).ok,"admin can resume");
                Check(queue.Handle(a,new Request {op="get",id="does-not-exist"}).code=="not_found","invalid id handling");
                Check(queue.Handle(a,new Request {op="submit",name=new string('a',81),payload="x"}).code=="invalid","title length limit");
            }
        }
        static Card Sample(int pid,string who="acct")
        {
            var g=Gpu.Simulation();
            g.outside.Add(new Outside{pid=pid,user=who,attribution="token",program="python.exe"});
            return g;
        }
        static EngineSample Load(params int[] pairs)
        {
            var sample=new EngineSample();
            for(int i=0;i<pairs.Length;i+=2)sample.Add(pairs[i],0,pairs[i+1]);
            return sample;
        }
        static void Metrics(string temp)
        {
            var xml=@"<?xml version='1.0'?><!DOCTYPE nvidia_smi_log SYSTEM 'nvsmi_device_v12.dtd'><nvidia_smi_log>
                <gpu><product_name>RTX</product_name><uuid>GPU-test</uuid><utilization><gpu_util>94 %</gpu_util></utilization>
                <processes><process_info><pid>999998</pid><type>C+G</type></process_info>
                <process_info><pid>999997</pid><type>G</type></process_info>
                <process_info><pid>999996</pid><type>C</type></process_info></processes></gpu></nvidia_smi_log>";
            var g=Gpu.Parse(xml,null);
            Check(g.temperature==null && g.powerWatts==null,"unavailable telemetry is never displayed as zero");
            var live=Gpu.Parse(xml.Replace("<processes>","<temperature><gpu_temp>47 C</gpu_temp></temperature><gpu_power_readings><instant_power_draw>129.58 W</instant_power_draw></gpu_power_readings><processes>"),null);
            Check(live.temperature==47 && live.powerWatts==130,"temperature and power from the existing GPU sample");
            Check(g.outside.Count==1 && g.outside[0].pid==999996 && g.outside[0].gpuType=="C" && g.utilization==94 &&
                g.graphics.Select(p=>p.gpuType).SequenceEqual(new[]{"C+G","G"}) &&
                !Common.Json(g).Contains("999998"),"C+G and G are private claim options, not automatic public activity");
            var unavailable=Gpu.Parse(xml.Replace("94 %","N/A"),null);
            Check(unavailable.nvidiaUtilization==null && unavailable.utilization==-1 && g.nvidiaUtilization==94 &&
                g.utilizationSource=="nvidia","driver fallback is labeled and missing readings remain unknown");
            var perf=Gpu.Parse(xml.Replace("</utilization>",@"<memory_util>0 %</memory_util></utilization>
                <clocks><sm_clock>2475 MHz</sm_clock><mem_clock>10251 MHz</mem_clock></clocks><performance_state>P2</performance_state>
                <gpu_power_readings><current_power_limit>350.00 W</current_power_limit></gpu_power_readings>
                <clocks_event_reasons><clocks_event_reason_hw_thermal_slowdown>Not Active</clocks_event_reason_hw_thermal_slowdown>
                <clocks_event_reason_sw_thermal_slowdown>Active</clocks_event_reason_sw_thermal_slowdown>
                <clocks_event_reason_sw_power_cap>Not Active</clocks_event_reason_sw_power_cap></clocks_event_reasons>"),null);
            Check(perf.memoryBusyPercent==0 && perf.smClockMHz==2475 && perf.memoryClockMHz==10251 && perf.performanceState=="P2" &&
                perf.powerLimitWatts==350 && perf.thermalLimited==true && perf.powerLimited==false,"parse memory busy time, clocks, P-state and throttle flags");
            Check(g.memoryBusyPercent==null && g.thermalLimited==null && g.powerLimited==null && g.performanceState==null &&
                g.powerLimitWatts==null,"absent counters remain unknown");
            var bad=Gpu.Parse(xml.Replace("</utilization>",@"<memory_util>104 %</memory_util></utilization>
                <performance_state>=foo</performance_state><clocks><sm_clock>N/A</sm_clock></clocks>
                <clocks_throttle_reasons><clocks_throttle_reason_sw_power_cap>Active</clocks_throttle_reason_sw_power_cap></clocks_throttle_reasons>"),null);
            Check(bad.memoryBusyPercent==null && bad.performanceState==null && bad.smClockMHz==null && bad.powerLimited==true,
                "reject invalid fields and read older NVIDIA clock reasons");
            var readings=new GpuHistory();
            var when=DateTime.UtcNow;
            perf.sampledAt=when.ToString("o");
            perf.outside[0].user="sensitive";
            readings.Add(perf);readings.Add(perf);readings.Add(null);readings.Add(Gpu.Simulation());
            perf.sampledAt=when.AddSeconds(3).ToString("o");
            perf.utilizationSource="windows";perf.utilization=77;perf.utilizationSeconds=3.12;perf.performanceState="=unsafe";
            readings.Add(perf);
            var rows=readings.Since(when);
            Check(rows.Length==2 && rows[0].Contains(",,,94,0,") && rows[1].Contains(",77,3.12,94,0,") &&
                !rows[1].Contains("sensitive") && !rows[1].Contains("unsafe") && !rows[0].Contains("999996"),
                "CSV deduplicates service snapshots, ignores demo, isolates Windows and driver, excludes users and process data");
            var trend=new GpuTrend();
            trend.Add(Gpu.Simulation());trend.Add(null);
            Check(trend.Since(DateTime.MinValue).Length==0,"trend ignores simulated cards and missing snapshots");
            var real=new Card{uuid="GPU-A",sampledAt=when.ToString("o"),utilization=94,utilizationSource="nvidia",
                nvidiaUtilization=94,usedMiB=500,totalMiB=2000,memoryBusyPercent=0};
            real.outside.Add(new Outside{pid=55555,user="sensitive"});
            trend.Add(real);trend.Add(real);
            real.sampledAt=when.AddSeconds(6).ToString("o");real.utilization=0;real.utilizationSource="windows";
            real.utilizationSeconds=6.1;trend.Add(real);
            var points=trend.Since(when);
            Check(points.Length==2 && points[0].gpuUtilization==null && points[1].gpuUtilization==0 &&
                points[0].memoryPercent==25 && points[1].memoryBusyPercent==0 && points[1].nvidiaUtilization==94 &&
                !Common.Json(points).Contains("sensitive") && !Common.Json(points).Contains("pid"),
                "tray and MCP trend separate idle from missing, deduplicate timestamps and retain only scalar values");
            var report=McpMonitor.Report(Common.Parse<Reply>(Common.Json(new Reply{gpu=real,trend=points,mode="service"})),
                new[]{"memoryPercent","gpuUtilization"},5,when.AddSeconds(7));
            var selected=(Dictionary<string,object>[])report["samples"];
            Check(selected.Length==1 && (int)selected[0]["gpuUtilization"]==0 && (double)selected[0]["memoryPercent"]==25 &&
                !selected[0].ContainsKey("nvidiaUtilization") && (double)selected[0]["utilizationSeconds"]==6.1,
                "MCP projection filters by time and metric across the scheduler wire format");
            trend.Add(new Card{error="lost",sampledAt=when.AddSeconds(12).ToString("o")});
            Check(trend.Since(when).Last().memoryPercent==null,"failed background sampling creates an explicit gap");
            for(int i=13;i<=100;i++){real.sampledAt=when.AddSeconds(i).ToString("o");trend.Add(real);}
            Check(trend.Since(when).Length==61 && trend.Since(when).First().time==when.AddSeconds(40),
                "trend keeps one minute even with frequent refreshes");
            real.uuid="GPU-B";real.sampledAt=when.ToString("o");trend.Add(real);
            Check(trend.Since(when).Single().uuid=="GPU-B","switching cards discards previous tray and MCP data");
            var csv=Path.Combine(temp,"性能.csv");
            GpuHistory.Write(csv,rows,false);
            Check(File.ReadAllBytes(csv).Take(3).SequenceEqual(new byte[]{239,187,191}) &&
                File.ReadAllLines(csv).All(line=>line.Split(',').Length==15) && rows[0].EndsWith(",P2,0,1"),"CSV has a UTF-8 BOM, fixed columns and tri-state clock flags");
            bool refused=false;
            try{GpuHistory.Write(csv,rows,false);}catch(IOException){refused=true;}
            Check(refused && File.ReadAllLines(csv).Length==3,"probe refuses to overwrite a file");
            try{GpuHistory.Write(csv,new string[0],true);throw new Exception("expected no data");}catch(Problem){}
            Check(File.ReadAllLines(csv).Length==3,"empty exports do not truncate the destination");
            Check(readings.Since(when.AddSeconds(1)).Length==1,"export range uses original sample time");
            for(int i=4;i<3620;i++){perf.sampledAt=when.AddSeconds(i).ToString("o");readings.Add(perf);}
            Check(readings.Since(when).Length==3600,"desktop history retains a bounded number of samples");
            perf.sampledAt=when.AddHours(3).ToString("o");readings.Add(perf);
            Check(readings.Since(when).Length==1,"stale samples expire after one hour");
            perf.uuid="GPU-different";perf.sampledAt=when.ToString("o");readings.Add(perf);
            Check(readings.Since(when).Length==1 && readings.Since(when)[0].StartsWith(perf.sampledAt),"never mix cards in one export");
            var sample=new KernelSample{id=7,name="  =test(\"a\",12)\n",device="RTX 4090",ns=1200,
                sm=75.5,read=12.3,write=34.5,gbps=46.8,tensor=0};
            var summary=GpuHistory.KernelRows(new[]{sample});
            Check(summary[0].StartsWith("7,\"'=test(\"\"a\"\",12)\",\"RTX 4090\",1200,75.5,") &&
                summary[0].EndsWith(",46.8,0,"),"kernel summary escapes formulas and quoted names, keeps unknown FP32 blank");
            GpuHistory.Write(csv,summary,true,true);
            Check(File.ReadAllLines(csv)[0].Contains("sm_active_pct,dram_read_gb_s") && File.ReadAllLines(csv)[1]==summary[0],
                "separate kernel CSV contains measured SM activity and bandwidth");
            sample.sm=105;
            bool invalid=false;
            try{GpuHistory.KernelRows(new[]{sample});}catch(Problem){invalid=true;}
            Check(invalid,"reject out-of-range kernel reports before opening the export dialog");
            var mapped=Gpu.Parse(xml.Replace("<processes>","<pci><pci_bus_id>00000000:01:00.0</pci_bus_id></pci><processes>"),null);
            Check(mapped.pciBusId=="00000000:01:00.0" && WindowsGpu.Find("00000001:01:00.0")==null,
                "preserve the selected NVIDIA PCI address and reject ambiguous domains");
            int pid,node;
            const string prefix="luid_0x00000000_0x0000F406_phys_";
            Check(EngineCounters.Identify("pid_42_luid_0x00000000_0x0000f406_phys_0_eng_10_engtype_Copy",prefix,out pid,out node) &&
                pid==42 && node==10 && !EngineCounters.Identify("pid_42_luid_0x00000000_0x000106D3_phys_0_eng_10_engtype_Copy",prefix,out pid,out node),
                "filter integrated and virtual GPUs even when the same PID uses both");
            var t=DateTime.UtcNow; var avg=new ActivityWindow(60,10);
            var preview=new ActivityWindow(60,10);
            preview.Filter(Sample(17),Load(17,100),t);
            foreach(int sec in new[]{9,21,36})preview.Filter(g=Sample(17),Load(17,sec==9?97:100),t.AddSeconds(sec));
            var partialMean=g.monitoring.Single();
            Check(partialMean.averagePercent==99.25 && partialMean.observedSeconds==36 &&
                !partialMean.processAveragePercent.HasValue && !g.outside.Any(),
                "36-second weighted preview shows 99.25 percent without early qualification");
            preview.Filter(g=Sample(17),null,t.AddSeconds(39));
            Check(!g.monitoring.Single().averagePercent.HasValue,"missing counters discard the preview");
            preview.Filter(g=Sample(17),Load(17,0),t.AddMilliseconds(42250));
            preview.Filter(g=Sample(17),Load(17,100),t.AddMilliseconds(43000));
            Check(g.monitoring.Single().averagePercent==18.75,"preview weights fractional intervals after a counter reset");
            var observed=new ActivityWindow(6,10);
            var warm=Sample(7);
            Check(observed.Monitor(warm,null,t).Single().candidateReason=="no_counter" && !warm.outside.Any(),
                "unmeasured compute PID stays a candidate, not a warning");
            warm=Sample(7);
            Check(observed.Monitor(warm,Load(7,80),t.AddSeconds(3)).Single().candidateReason=="warming_up" &&
                warm.observing==1 && warm.outside.Count==0,"partial rolling windows keep the candidate label");
            warm=Sample(7);warm.outside.Add(Sample(8,"low").outside[0]);warm.outside.Add(Sample(9,"missing").outside[0]);
            var pending=observed.Monitor(warm,Load(7,80,8,4),t.AddSeconds(6));
            Check(pending.Count==2 && pending[0].candidateReason=="warming_up" && pending[0].averagePercent==null &&
                pending[1].candidateReason=="no_counter" && warm.outside.Single().pid==7 && warm.outside[0].candidateReason==null,
                "confirmed, low-activity and missing-counter PIDs coexist without duplicate classifications");
            for(int i=0;i<20;i++)
            {
                g=Sample(11);avg.Filter(g,Load(11,70),t.AddSeconds(i*3));
                if(g.outside.Count!=0) throw new Exception("premature alert");
            }
            Check(g.observing==1 && g.averagePercent==null,"full observation window required at startup");
            g=Sample(22);avg.Filter(g,Load(22,30),t.AddSeconds(60));
            Check(!g.outside.Any() && g.observing==1,"a new PID never inherits the previous process load");
            g=Sample(23,"other");avg.Filter(g,Load(23,99),t.AddSeconds(63));
            Check(g.outside.Count==0,"one spike and unrelated account do not trigger warning");
            g=Sample(24);avg.Filter(g,null,t.AddSeconds(66));
            Check(g.outside.Count==0 && g.unmeasured.Count==1,"missing process counters never imply outside use");
            var timeline=new ActivityWindow(6,10);
            timeline.Filter(Sample(20),null,t);
            g=Sample(20);timeline.Filter(g,Load(20,10),t.AddSeconds(2));
            g=Sample(20);timeline.Filter(g,Load(20,40),t.AddSeconds(6));
            Check(g.outside.Single().averagePercent==30,"time-weighted average with unequal intervals");
            g=Sample(20);timeline.Filter(g,Load(20,0),t.AddSeconds(12));
            Check(g.outside.Count==0 && g.averagePercent==0,"old samples expire and a measured idle GPU is zero");
            var concurrent=new ActivityWindow(6,10);
            var baseline=Sample(20);baseline.outside.Add(Sample(21).outside[0]);concurrent.Filter(baseline,null,t);
            var engines=Load(20,38,21,12,99,10);
            engines.Add(20,1,40);engines.Add(21,2,51);
            g=Sample(20);g.outside.Add(Sample(21).outside[0]);
            concurrent.Filter(g,engines,t.AddSeconds(6));
            Check(g.averagePercent==60 && g.outside.Count==2 && g.outside[0].averagePercent==40 && g.outside[1].averagePercent==51,
                "add processes on one engine, never add concurrent engines or charge desktop load to a user");
            concurrent.Forget(g.outside[1]);
            g=Sample(20);
            concurrent.Filter(g,Load(20,38,99,22),t.AddSeconds(9));
            Check(g.averagePercent==60 && g.outside.Single().averagePercent==38,
                "claim preserves other PID and whole-card history");
            var alternating=new ActivityWindow(6,10);
            alternating.Filter(Sample(20),null,t);
            alternating.Filter(Sample(20),Load(20,100),t.AddSeconds(3));
            g=Sample(20);var other=new EngineSample();other.Add(20,1,100);
            alternating.Filter(g,other,t.AddSeconds(6));
            Check(g.averagePercent==50 && g.outside.Single().averagePercent==50,
                "choose the busiest engine over the whole window, not a different peak per interval");
            var delayed=new ActivityWindow(6,10);
            delayed.Filter(Sample(20),null,t);
            delayed.Filter(Sample(20),Load(20,0),t.AddSeconds(4));
            g=Sample(20);delayed.Filter(g,Load(20,297),t.AddSeconds(6));
            Check(g.averagePercent==99 && g.outside.Single().averagePercent==99 && EngineLoad.Percent(297)==100,
                "batched engine reports preserve busy time in the average, with bounded live display");
            g=Sample(20);g.uuid="GPU-changed";delayed.Filter(g,Load(20,83),t.AddSeconds(7));
            Check(g.averagePercent==null && !g.outside.Any(),"device changes reset the account and card windows together");
            using(var q=new Scheduler(Path.Combine(temp,"monitor"),new Options{windowSeconds=6,thresholdPercent=10}))
            {
                var status=q.Handle(User("a"),new Request{op="status"});
                Check(status.block!=null,"device unavailable before first sample");
                var gpu=Sample(5);
                q.Observe(gpu,Load(5,75));
                gpu.outside.Add(new Outside {user="test",pid=42,averagePercent=75});
                status=q.Handle(User("a"),new Request{op="status"});
                Check(status.block==null && !status.paused && status.gpu.outside.Count==1,"outside warnings never pause the queue");
                q.Observe(new Card{uuid="GPU-Z",sampledAt=Common.Now(),utilizationSource="windows",utilization=24,
                    outside=new List<Outside>{new Outside{pid=55,user="a",instance="first",ownerSid="sid-a"},
                        new Outside{pid=66,user="b",instance="other",ownerSid="sid-b"}}},Load(55,12,66,12));
                status=q.Handle(User("a"),new Request{op="status",activeOnly=true,includeTrend=true});
                Check(status.trend.Single().gpuUtilization==24 && status.gpu.observing==2 && status.monitorCandidates.Select(p=>p.pid).SequenceEqual(new[]{55,66}) &&
                    !status.candidates.Any() && !status.gpu.outside.Any() &&
                    q.Handle(User("c"),new Request{op="status"}).monitorCandidates.Count==2,
                    "shared warming rows match the machine count without granting claim rights");
                var peer=User("c");
                for(int elapsedSec=0;elapsedSec<=60;elapsedSec+=3)
                {
                    var card=Gpu.Simulation();
                    card.outside.Add(new Outside{pid=55,user="a",instance="first",ownerSid="sid-a",gpuType="C"});
                    card.graphics.Add(new Outside{pid=66,user="b",instance="mixed",ownerSid="sid-b",gpuType="C+G"});
                    card.graphics.Add(new Outside{pid=77,user="b",instance="idle",ownerSid="sid-b",gpuType="G"});
                    q.ObserveAt(card,Load(55,3,66,70,77,0),elapsedSec*TimeSpan.TicksPerSecond);
                    if(elapsedSec==27){
                        var shared=Op(q,peer,"status");
                        Check(shared.gpu.observing==2 && shared.monitorCandidates.Count==2 &&
                            shared.monitorCandidates.All(p=>p.observedSeconds==27 && p.pid!=77) &&
                            !shared.candidates.Any() && !shared.gpu.outside.Any(),
                            "peer sees sampling progress for compute and busy mixed PIDs, excluding idle graphics");
                    }
                }
                var final=Op(q,peer,"status");
                Check(final.gpu.observing==0 && final.monitorCandidates.Single().pid==55 &&
                    final.gpu.outside.Single().pid==66 && !final.candidates.Any() &&
                    Op(q,User("b"),"status").candidates.Single().pid==66,
                    "promotion replaces the candidate once and only the verified owner can claim");
                q.Observe(Gpu.Simulation());
                Check(!Op(q,peer,"status").monitorCandidates.Any(),"disappearing processes leave no stale candidates");
            }
        }
        static Request Manual(string title)
        {
            return new Request{op="submit",kind="manual",name=title};
        }
        static Reply Op(Scheduler q,Caller who,string op,string id=null)
        {
            return q.Handle(who,new Request{op=op,id=id});
        }
        static void Adjust(string root)
        {
            var a=User("a");var b=User("b");var c=User("c");
            string dir=Path.Combine(root,"adjust");
            var conf=new Options{manualGraceMinutes=4};
            string first,second;
            using(var q=new Scheduler(dir,conf))
            {
                q.state.lastSid=a.Sid;
                first=q.Handle(a,Manual("a")).task.id;
                var bj=q.Handle(b,Add("b")).task;
                second=bj.id;
                Check(bj.position==2,"a later arrival cannot displace an existing public place");
                Check(Op(q,a,"move-last",second).code=="denied" && Op(q,c,"hold",second).code=="denied","only the owner can defer or hold a task");
                var moved=Op(q,b,"move-last",second);
                Check(moved.task.position==2 && moved.task.submittedAt==bj.submittedAt && q.Waiting().Last().id==second &&
                      q.Waiting().Last().payload=="private-data","moving to back beats automatic rotation and keeps ID, date and ciphertext");
                q.Handle(c,Manual("c"));
                Check(Op(q,c,"move-last",q.Waiting().Single(j=>j.sid==c.Sid).id).task.position==3,"owner can move to end with several waiters");
                Check(Op(q,b,"hold",second).task.status=="held" && q.Waiting().Count==2,"held task does not participate in dispatch");
                var replacement=q.Handle(b,Manual("b2")).task;
                Check(replacement.position==3,"a frozen experiment does not block a new public position");
                Check(Op(q,b,"move-last",second).task.personalPosition==1,"a held task stays private when moved");
                Op(q,b,"cancel",replacement.id);
            }
            using(var q=new Scheduler(dir,conf))
            {
                Check(Op(q,b,"get",second).task.status=="held" && Op(q,b,"unhold",second).task.position==3,"resume after restart returns to tail");
                q.Observe(Gpu.Simulation());q.Tick();
                var j=Op(q,a,"get",first).task;
                Check(j.status=="ready" && j.Active && j.pid==null && (Common.Date(j.readyUntil)-DateTime.UtcNow).TotalMinutes>3.9,
                    "manual dispatch reserves one slot with configurable deadline and no process");
                Check(Op(q,b,"start",first).code=="denied" && Op(q,a,"move-last",first).code=="invalid_state","only the owner can confirm a ready task");
                q.Tick();
                Check(q.Running.id==first && q.Waiting().Count==2,"pending manual start blocks other dispatches");
                Check(Op(q,a,"start",first).task.timeLimitMinutes==60 && q.Running.status=="running","unbound confirmation has a finite default");
                Check(Op(q,b,"finish",first).code=="denied" && Op(q,a,"finish",first).task.status=="released","only the owner releases with finish");
                q.Tick();
                var ready=q.Running;
                ready.readyUntil=DateTime.UtcNow.AddSeconds(-1).ToString("o");
                Check(Op(q,c,"start",ready.id).code=="invalid_state","expired reservations cannot be confirmed");
                Op(q,b,"hold",second);q.Tick();
                Check(ready.status=="paused" && ready.pauseCause=="timed_out" && ready.readyUntil==null && q.Running==ready,
                    "unconfirmed reservation starts the recovery countdown without dispatching a held job");
            }
        }
        static void PauseTests(string root)
        {
            var owner=User("pause-owner");var other=User("next-owner");var admin=User("manager");admin.Admin=true;
            string dir=Path.Combine(root,"pause"),file=Path.Combine(dir,"config.json");
            Directory.CreateDirectory(dir);
            File.WriteAllText(file,"{\"thresholdPercent\":17,\"extra\":true}",Common.Utf8);
            var config=Common.Parse<Options>(File.ReadAllText(file));
            string first,second,deadline;
            using(var q=new Scheduler(dir,config))
            {
                q.Observe(Gpu.Simulation());
                var j=q.Handle(owner,Add("pause me")).task;
                first=j.id;second=q.Handle(other,Manual("next")).task.id;
                var policy=new Request{op="set-pause-policy",pauseMinutes=30,renewWindowMinutes=8,
                    previousPauseMinutes=20,previousRenewWindowMinutes=5};
                Check(Op(q,owner,"status").pauseMinutes==20 && config.renewWindowMinutes==5 &&
                    q.Handle(owner,policy).code=="denied","old config receives defaults and non-admin policy writes fail");
                foreach(int[] pair in new[]{new[]{0,1},new[]{1441,5},new[]{3,4},new[]{10,0}})
                    Check(q.Handle(admin,new Request{op="set-pause-policy",pauseMinutes=pair[0],renewWindowMinutes=pair[1]}).code=="invalid",
                        "invalid timer pair rejected "+String.Join("/",pair));
                var armed=Op(q,owner,"pause-task",first).task;
                Check(armed.status=="queued" && armed.pauseOnTurn && armed.position==1 && !armed.hasGpuControl &&
                    armed.pauseUntil==null && Op(q,other,"get",first).task.pauseOnTurn,
                    "armed pause keeps queue order, is visible and starts no clock");
                Check(Op(q,admin,"resume-task",first).code=="denied" && Op(q,other,"freeze",first).code=="denied",
                    "even the administrator cannot operate another owner's reservation");
                using(var locked=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                    Check(q.Handle(admin,policy).code=="storage_error" && config.pauseMinutes==20 && config.renewWindowMinutes==5 &&
                        !Directory.EnumerateFiles(dir,"config.json.*.tmp").Any(),"failed config replace preserves live settings and leaves no partial file");
                Check(q.Handle(admin,policy).ok && q.Handle(admin,policy).code=="conflict" &&
                    File.ReadAllText(file).Contains("\"extra\":true") && Common.Parse<Options>(File.ReadAllText(file)).thresholdPercent==17,
                    "persist policy as a pair, preserve unrelated config, reject stale administrator");
                q.Tick();
                var slot=Op(q,owner,"get",first).task;
                Check(slot.status=="paused" && slot.remainingSeconds>1795 && slot.remainingSeconds<=1800 &&
                    slot.renewWindowMinutes==8 && !slot.canExtend && slot.attempt==0 && slot.pid==null && slot.InSlot &&
                    Op(q,other,"get",second).task.position==1,"armed job gets a slot using the policy at dispatch without running");
                bool failedSave;
                using(var locked=new FileStream(Path.Combine(dir,"queue.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
                    failedSave=Op(q,owner,"resume-task",first).code=="storage_error";
                Check(failedSave && q.Running.status=="paused" && q.Running.pauseUntil==slot.pauseUntil &&
                    q.Running.attempt==0 && q.Running.payload=="private-data","an unavailable queue file does not lose the reservation or launch the command");
                q.Tick();
                var body=MailCenter.Content(q.Running,new MailTicket{deadline=slot.pauseUntil},true);
                Check(body.Contains("GPU 名额保留至") && body.Contains("最后 8 分钟") && body.Contains("未自动执行"),
                    "turn reminder describes a reservation without implying the command started");
                Check(Op(q,owner,"extend",first).code=="too_early" && Op(q,owner,"pause-task",first).code=="invalid_state",
                    "no early renewal or timer reset");
                Check(Op(q,admin,"extend",first).code=="denied" &&
                    !Op(q,other,"get",first).task.canEditCommand && Op(q,owner,"get",first).task.canEditCommand,
                    "a retained command remains private to the owner");
                Check(q.Handle(admin,new Request{op="set-pause-policy",pauseMinutes=2,renewWindowMinutes=1,
                    previousPauseMinutes=30,previousRenewWindowMinutes=8}).ok && Op(q,owner,"get",first).task.pauseMinutes==30,
                    "policy changes never shorten an existing turn");
                q.Running.pauseUntil=DateTime.UtcNow.AddMinutes(7).ToString("o");
                var before=Common.Date(q.Running.pauseUntil);
                var races=new Reply[12];
                Parallel.For(0,races.Length,k=>races[k]=Op(q,owner,"extend",first));
                Check(races.Count(r=>r.ok)==1 && Common.Date(q.Running.pauseUntil)==before.AddMinutes(30) &&
                    q.Running.extensionCount==1,"simultaneous extensions add a single whole interval from the old deadline");
                q.Running.pauseUntil=DateTime.UtcNow.AddSeconds(45).ToString("o");
                Check(Op(q,owner,"extend",first).task.extensionCount==2 && Op(q,owner,"extend",first).code=="too_early",
                    "manual renewals may repeat only when the window opens again");
                deadline=q.Running.pauseUntil;
                Check(q.Handle(owner,new Request{op="edit-command",id=first,payload="changed while paused",revision=0}).ok &&
                    Op(q,owner,"read-command",first).payload=="changed while paused","owner edits a retained command without running it");
            }
            config=Common.Parse<Options>(File.ReadAllText(file));
            using(var q=new Scheduler(dir,config))
            {
                q.Observe(Gpu.Simulation());
                Check(config.pauseMinutes==2 && config.renewWindowMinutes==1 && q.Running.id==first &&
                    q.Running.pauseUntil==deadline && q.Running.pauseMinutes==30 && q.Running.extensionCount==2,
                    "restart recovers the global policy and the original per-turn policy independently");
                var debug=new Outside{pid=991,instance="debug",ownerSid=owner.Sid,program="debug.exe"};
                var outsider=new Outside{pid=992,instance="external",ownerSid=other.Sid,program="other.exe"};
                for(int i=0;i<=60;i+=3){
                    var sample=WithProcess(debug);sample.outside.Add(outsider);
                    q.ObserveAt(sample,Load(991,80,992,65),i*TimeSpan.TicksPerSecond);
                    if(i==3)Check(Op(q,other,"status").monitorCandidates.Single()==outsider,
                        "debugger is not marked as an outside candidate while the owner holds the slot");
                }
                var info=Op(q,owner,"status");
                Check(info.gpu.outside.Single()==outsider && info.candidates.Count==0 &&
                    Op(q,other,"status").candidates.Single()==outsider &&
                    q.Handle(owner,new Request{op="adopt",pid=debug.pid,instance=debug.instance}).code=="invalid_state",
                    "debugging is authorized during a pause, other users remain visible and duplicate claims are refused");
                var spare=q.Handle(owner,Manual("already waiting")).task;
                q.Running.pauseUntil=DateTime.UtcNow.AddSeconds(-1).ToString("o");
                Check(Op(q,owner,"extend",first).code=="invalid_state","deadline wins over a late extension before the next tick");
                q.Tick();
                Check(Op(q,other,"status").gpu.outside.Contains(debug),"outside computing is visible again immediately after expiry");
                var frozen=Op(q,owner,"get",first).task;
                Check(q.Running.id==second && frozen.status=="held" && frozen.pauseExpired && frozen.position==null &&
                    frozen.endedAt==null && frozen.exitCode==null && Op(q,owner,"read-command",first).payload=="changed while paused",
                    "expiry dispatches the next SID and freezes the original ID and command without a finish event");
                Check(Op(q,owner,"status").personalQueue.paused && Op(q,owner,"get",spare.id).task.personalPosition==1 &&
                    q.Waiting().All(x=>x.sid!=owner.Sid),"expiry suspends subsequent jobs for this account only");
                Op(q,owner,"cancel",spare.id);
                var last=q.Handle(admin,Manual("ahead")).task;
                q.Handle(owner,new Request{op="personal-queue",queuePaused=false});
                Check(Op(q,admin,"unfreeze",first).code=="not_found" && Op(q,owner,"unfreeze",first).task.position==2 &&
                    q.Waiting()[0].id==last.id && !q.Waiting()[1].pauseOnTurn,"only owner may thaw at the current tail");
                Op(q,owner,"freeze",first);
                bool failedPause;
                using(var locked=new FileStream(Path.Combine(dir,"queue.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
                    failedPause=Op(q,other,"pause-task",second).code=="storage_error";
                Check(failedPause && q.Running.status=="ready" && q.Running.readyUntil!=null && q.Running.pauseUntil==null,
                    "failed pause keeps the original slot active");
                q.Tick();
                var reserved=Op(q,other,"pause-task",second).task;
                Check(reserved.remainingSeconds<=120 && reserved.remainingSeconds>117 && reserved.readyUntil==null,
                    "manual ready grace is replaced by the configured pause timer");
                q.Running.pauseUntil=DateTime.UtcNow.AddSeconds(33).ToString("o");
                Check(Op(q,other,"resume-task",second).task.status=="running","manual resume confirms start");
                q.Running.startedAt=DateTime.UtcNow.AddSeconds(-24).ToString("o");
                var paused=Op(q,other,"pause-task",second).task;
                Check(paused.remainingSeconds<=33 && paused.previousRunMs>=24000 &&
                    paused.canExtend && !Op(q,admin,"get",second).task.canExtend,
                    "repeated pause does not replenish remaining time, runtime accumulates, renewal is owner-only");
                Op(q,other,"resume-task",second);
                q.Running.minutes=1;q.Running.segmentAt=DateTime.UtcNow.AddSeconds(-37).ToString("o");
                q.Tick();
                var timeout=Op(q,other,"get",second).task;
                Check(timeout.status=="paused" && timeout.pauseCause=="timed_out" && timeout.previousRunMs>=61000 &&
                    timeout.remainingSeconds>117 && timeout.pauseMinutes==2 && timeout.renewWindowMinutes==1 && !timeout.commandRunning,
                    "run limit applies across segments and starts a full administrator-configured recovery countdown");
                Op(q,other,"resume-task",second);q.Tick();
                Check(q.Running.status=="running" && q.Running.pauseCause==null && q.Running.runTicks>TimeSpan.TicksPerMinute,
                    "manual recovery restores a usable runtime budget and preserves accumulated time");
                Op(q,other,"finish",second);q.Tick();
                Op(q,admin,"pause-task",last.id);
                q.Running.pauseUntil=DateTime.UtcNow.AddSeconds(-2).ToString("o");
            }
            using(var q=new Scheduler(dir,config))
                Check(q.Running==null && q.state.jobs.Count(x=>x.status=="held")==2,
                    "overdue reservations freeze on restart even when the GPU is idle");
        }

        static Card WithProcess(Outside p)
        {
            var card=Gpu.Simulation();card.outside.Add(p);return card;
        }
        static Card Warm(Scheduler q,Outside p,int percent=10)
        {
            Card card=null;
            for(int t=0;t<=60;t+=3)
            {
                card=Gpu.Simulation();
                if(p.gpuType=="G" || p.gpuType=="C+G")card.graphics.Add(p);
                else card.outside.Add(p);
                q.ObserveAt(card,Load(p.pid,percent),t*TimeSpan.TicksPerSecond);
            }
            return card;
        }
        static Request Adopt(Outside p,string id=null)
        {
            return new Request{op="adopt",pid=p.pid,instance=p.instance,id=id,name=id==null?"Notebook":null};
        }
        static ClaimWindow FixedWindow(long cpuTicks,double gpu,long bytes)
        {
            var window=new ClaimWindow();
            for(int n=0;n<=6;n++)window.Add("one",n*10*TimeSpan.TicksPerSecond,cpuTicks*n/6,bytes*n/6,gpu);
            return window;
        }
        static void IdleMeans()
        {
            const long sec=TimeSpan.TicksPerSecond;
            var w=new ClaimWindow();
            w.Add("one",0,0,0,0);
            w.Add("one",2*sec,2*sec,5500000,100);
            foreach(int n in new[]{12,23,35,47,59})w.Add("one",n*sec,2*sec,5500000,0);
            Check(w.Current.observedSeconds==59 && w.Current.gpuPercent==null && !w.Complete,
                "no release before 60 seconds of complete data");
            w.Add("one",60*sec,2*sec,5500000,0);
            Check(w.Complete && w.Current.cpuPercent==3.333 && w.Current.gpuPercent==3.333 && w.Current.ioKBps==91.667,
                "one busy burst does not veto time-weighted means over irregular intervals");
            w.Add("one",61*sec,2*sec,5500000,0);
            Check(w.Complete && w.Current.cpuPercent==1.667 && w.Current.gpuPercent==1.667 && w.Current.ioKBps==45.833,
                "rolling window prorates the oldest partial interval for all three metrics");
            w.Add("one",64*sec,2*sec,5500000,0);
            Check(w.Complete && w.Current.cpuPercent==0 && w.Current.gpuPercent==0 && w.Current.ioKBps==0,
                "expired burst leaves all means at measured zero");
            Check(!FixedWindow(3*sec,0,0).Complete && !FixedWindow(0,5,0).Complete &&
                !FixedWindow(0,0,6000000).Complete,"equality with any single threshold keeps the claim");
            Check(FixedWindow(3*sec-1,4.99999,5999999).Complete,"compare unrounded values, CPU relative to one core and decimal KB");
            Check(FixedWindow(120*sec,0,0).Current.cpuPercent==200,"two busy logical processors count as 200 percent");
            w.Add("one",80*sec,2*sec,5500000,0);
            Check(!w.Complete && w.Current.observedSeconds==0,"monitor interruptions discard stale history");
            w.Add("one",83*sec,1,1,0);
            Check(!w.Complete && w.Current.observedSeconds==0,"counter rollback starts a new baseline");
            w.Add("two",86*sec,1,1,0);
            Check(!w.Complete && w.Current.observedSeconds==0,"changing devices starts a new window");
            w.Reset();
            Check(!w.Current.available && !w.Complete,"missing counters are not zero activity");
        }
        static void Recognition(string root)
        {
            var me=User("me");me.Sid=Common.Sid;
            var other=User("other");other.Admin=true;
            using(var probe=new Scheduler(Path.Combine(root,"eligibility"),new Options{thresholdPercent=20,windowSeconds=6}))
            {
                var hot=new Outside{pid=11,instance="one",ownerSid=me.Sid,user="me",gpuType="C"};
                var cool=new Outside{pid=12,instance="two",ownerSid=me.Sid,user="me",gpuType="C"};
                Action<int,double> observe=(t,value)=>{
                    var sample=WithProcess(hot);sample.outside.Add(cool);
                    var loads=Load(12,1);loads.Add(11,0,value);
                    probe.ObserveAt(sample,loads,t*TimeSpan.TicksPerSecond);
                };
                foreach(int t in new[]{0,12,25,39,50,59})observe(t,t==12?100:0);
                Check(!Op(probe,me,"status").candidates.Any() && !Op(probe,me,"status").gpu.outside.Any(),"59 seconds cannot qualify even with a shorter alert window");
                observe(60,0);
                Check(Op(probe,me,"status").candidates.Single().pid==11 && hot.processAveragePercent==20 && Op(probe,me,"status").gpu.outside.Single().pid==11 &&
                    probe.Handle(me,Adopt(cool)).code=="not_candidate","weighted burst qualifies only its own PID at the configured threshold");
                observe(61,0);
                Check(!Op(probe,me,"status").candidates.Any() && !Op(probe,me,"status").gpu.outside.Any(),"rolling cutoff removes the expired part of a burst");
                Warm(probe,hot,30);hot.instance="new";observe(63,100);
                Check(!hot.processAveragePercent.HasValue,"PID reuse discards previous load");
                Warm(probe,hot,30);var partial=Load(11,100);partial.incomplete.Add(11);
                probe.ObserveAt(WithProcess(hot),partial,63*TimeSpan.TicksPerSecond);observe(66,100);
                Check(!hot.processAveragePercent.HasValue,"partial samples invalidate prior eligibility");
                Warm(probe,hot,30);var changed=WithProcess(hot);changed.uuid="another";
                probe.ObserveAt(changed,Load(11,100),63*TimeSpan.TicksPerSecond);
                Check(!hot.processAveragePercent.HasValue,"a different GPU starts a new qualification window");
            }
            string dir=Path.Combine(root,"adopt");
            var cfg=new Options();
            using(var child=Process.Start(new ProcessStartInfo(Common.Exe,"job-child") {UseShellExecute=false,CreateNoWindow=true}))
            try
            {
                var p=Native.DescribeProcess(child.Id,null);
                Check(p.ownerSid==me.Sid && p.instance!=null && p.attribution=="token","sample includes verified owner and Windows process creation time");
                Check(!Common.Json(p).Contains(me.Sid),"internal owner SID is not serialized");
                Check(Native.Watch(p.pid,other.Sid,p.instance)==null && Native.Watch(p.pid,me.Sid,"wrong")==null,
                    "native watch rejects another SID and reused PID");
                using(var q=new Scheduler(Path.Combine(root,"idle-claim"),cfg))
                {
                    var card=Gpu.Simulation();
                    p.gpuType="C+G";card.graphics.Add(p);
                    q.Observe(card,Load(p.pid,0));
                    Warm(q,p,9);
                    Check(!Op(q,me,"status").candidates.Any() && q.Handle(me,Adopt(p)).code=="not_candidate",
                        "a low-load mixed process cannot bypass eligibility by direct request");
                    Warm(q,p);
                    Check(Op(q,me,"status").candidates.Single().gpuType=="C+G" &&
                        !Op(q,other,"status").candidates.Any() && Op(q,other,"status").gpu.outside.Single().pid==p.pid && !Op(q,me,"status").monitorCandidates.Any(),
                        "mixed process at the exact 60-second threshold is claimable by its verified owner only");
                    var j=q.Handle(me,Adopt(p)).task;
                    var next=q.Handle(other,Manual("next")).task;
                    q.Observe(Gpu.Simulation(),Load(p.pid,0));
                    Check(Op(q,me,"get",j.id).task.claimActivity.available && Op(q,other,"get",j.id).task.claimActivity==null,
                        "live Windows CPU and IO counters are available only to the owner");
                    var bad=Load(p.pid,0);bad.incomplete.Add(p.pid);
                    q.Observe(Gpu.Simulation(),bad);
                    Check(!q.Running.claim.Current.available,"partial GPU counter resets progress");
                    q.Observe(Gpu.Simulation(),Load(p.pid+1,0));
                    Check(!q.Running.claim.Current.available,"another process does not supply a missing GPU counter");
                    q.Running.claim=FixedWindow(0,5,0);q.Tick();
                    Check(q.Running.id==j.id,"busy claim remains running despite a waiting user");
                    q.Running.claim=FixedWindow(0,0,0);q.Tick();
                    var done=Op(q,me,"get",j.id).task;
                    Check(done.status=="released" && done.reason.Contains("60") && done.exitCode==null && done.claimActivity==null &&
                        !child.HasExited && q.Running.id==next.id && q.Running.status=="ready",
                        "idle release preserves the external program and dispatches the next user without a countdown");
                    p.gpuType="G";Warm(q,p,0);
                    Check(!Op(q,me,"status").gpu.outside.Any(),"idle graphics generates no warning");
                    Check(q.Handle(me,Adopt(p)).code=="not_candidate","idle graphics cannot be claimed");
                    Warm(q,p);
                    Check(Op(q,other,"status").gpu.outside.Single().pid==p.pid,"eligible PID is also visible to others as outside");
                    var pending=q.Handle(me,Adopt(p)).task;
                    Check(pending.status=="queued" && pending.claimActivity==null,"graphics PID can queue without accumulating pre-claim idle time");
                    Op(q,other,"cancel",next.id);q.Tick();
                    Check(q.Running.id==pending.id && !q.Running.claim.Current.available && !q.Running.claim.Complete,
                        "reclaiming the same PID always starts a fresh window");
                    p.gpuType="C";
                }
                string id;
                using(var q=new Scheduler(dir,cfg))
                {
                    var card=Warm(q,p);
                    Check(Op(q,me,"status").candidates.Count==1 && Op(q,other,"status").candidates.Count==0 &&
                        card.outside.Single().pid==p.pid,"alerts are shared and claim rights are private");
                    Check(q.Handle(other,Adopt(p)).code=="not_candidate","administrator cannot claim another account's GPU process");
                    var bad=Adopt(p);bad.instance="old";
                    Check(q.Handle(me,bad).code=="not_candidate","stale selection fails without creating a reservation");
                    card.sampledAt=DateTime.UtcNow.AddMinutes(-3).ToString("o");
                    Check(q.Handle(me,Adopt(p)).code=="gpu_error","stale samples cannot authorize claims");
                    card.sampledAt=Common.Now();
                    var j=q.Handle(me,Adopt(p)).task;id=j.id;
                    Check(j.status=="running" && j.pid==p.pid && j.Manual && j.terminalPid==null,"idle queue adopts a live process without launching a worker");
                    Check(Op(q,me,"status").gpu.outside.Count==0 && Op(q,me,"status").candidates.Count==0,"adoption immediately clears its warning and candidate");
                    Warm(q,p);
                    Check(Op(q,me,"status").candidates.Count==0,"bound process remains excluded on subsequent samples");
                }
                using(var q=new Scheduler(dir,cfg))
                {
                    Check(!child.HasExited && q.Running.id==id,"service restart reattaches to the same external process without killing it");
                    q.Observe(Gpu.Simulation());
                    Check(Op(q,me,"pause-task",id).task.status=="paused" && !child.HasExited && q.Running.claim==null,
                        "pausing an adopted process suppresses idle release without killing the application");
                    Check(Op(q,me,"resume-task",id).task.pid==p.pid && q.Running.claim!=null && !child.HasExited,
                        "resume revalidates the external instance and starts a fresh idle sample");
                    Check(Op(q,other,"cancel",id).ok && !child.HasExited,"cancelling a claim never terminates the external process");
                    var card=Warm(q,p);
                    Op(q,other,"pause");
                    var deferred=q.Handle(me,Adopt(p)).task;
                    Check(deferred.status=="queued" && Op(q,me,"status").candidates.Count==0,
                        "administrative pause queues a claim and prevents duplicate candidate selection");
                    q.Observe(Gpu.Simulation());
                    Check(Op(q,me,"get",deferred.id).task.status=="queued","missing GPU sample does not cancel a live pending process");
                    Op(q,me,"cancel",deferred.id);Op(q,other,"resume");
                    card=Warm(q,p);
                    var front=q.Handle(other,Manual("first")).task;
                    Check(Op(q,other,"status").gpu.outside.Single().pid==p.pid,"eligible PID is also visible to others as outside");
                    var pending=q.Handle(me,Adopt(p)).task;
                    Check(pending.position==2 && q.Running==null && Op(q,me,"status").gpu.outside.Count==1,
                          "a busy queue accepts a claim in order and leaves outside warnings visible");
                    var extra=q.Handle(me,Manual("again")).task;
                    Check(extra.personalPosition==1 && !extra.position.HasValue,"a pending claim keeps further submissions private");
                    Op(q,me,"cancel",extra.id);
                    q.Tick();Check(q.Running.id==front.id,"a claim cannot overtake another user's reservation");
                    Op(q,other,"finish",front.id);q.Tick();
                    Check(q.Running.id==pending.id && q.Running.pid==p.pid && Op(q,me,"status").gpu.outside.Count==0,"automatic adoption when the claimant's turn arrives");
                    Op(q,me,"finish",pending.id);
                    Check(!child.HasExited && q.Running==null,"manual release leaves a Notebook kernel alive");
                    Warm(q,p);
                    var unbound=q.Handle(me,Manual("confirm and attach")).task;
                    q.Tick();Op(q,me,"start",unbound.id);
                    var confirmed=q.Handle(me,Adopt(p,unbound.id));
                    Check(confirmed.ok && !confirmed.task.timeLimitMinutes.HasValue,"later process binding restores the original unlimited runtime");
                    Op(q,me,"finish",unbound.id);Warm(q,p);
                    var manual=q.Handle(me,Manual("attach")).task;
                    q.Tick();
                    var bind=q.Handle(me,Adopt(p,manual.id));
                    Check(bind.ok && bind.task.id==manual.id && bind.task.status=="running" && q.Waiting().Count==0,
                        "binding to a reservation reuses its ID without taking another slot");
                    var queuedDir=Path.Combine(root,"waiting-exit");
                    using(var pendingQueue=new Scheduler(queuedDir,cfg))
                    {
                        Warm(pendingQueue,p);Op(pendingQueue,other,"pause");
                        var waiting=pendingQueue.Handle(me,Adopt(p)).task;
                        child.Kill();child.WaitForExit();q.Tick();
                        pendingQueue.Observe(Gpu.Simulation());
                        Check(Op(pendingQueue,me,"get",waiting.id).task.status=="released" && pendingQueue.Waiting().Count==0,
                            "exit during a long wait releases the waiting quota even while dispatch is paused");
                    }
                    Check(q.Running==null && Op(q,me,"get",manual.id).task.status=="released","process exit automatically releases the slot");
                    Warm(q,p);
                    Check(q.Handle(me,Adopt(p)).code=="process_changed","dead GPU process cannot be claimed");
                }
            }
            finally {if(!child.HasExited) {child.Kill();child.WaitForExit();}}
        }
        static void UsageTests(string root)
        {
            var a=User("a");var b=User("b");b.Admin=true;
            var start=new DateTime(2025,12,31,15,59,58,DateTimeKind.Utc);
            var end=start.AddSeconds(5);
            var path=Path.Combine(root,"usage");
            Directory.CreateDirectory(path);
            var ledger=new UsageLedger(path,start);
            var card=Gpu.Simulation();
            card.outside.Add(new Outside{pid=101,attribution="token",ownerSid=a.Sid});
            card.outside.Add(new Outside{pid=102,attribution="token",ownerSid=a.Sid});
            card.outside.Add(new Outside{pid=103,attribution="token",ownerSid=b.Sid});
            card.outside.Add(new Outside{pid=104,attribution="session",ownerSid=b.Sid});
            card.outside.Add(new Outside{pid=105,attribution="token",ownerSid="no-counter"});
            var usage=Load(101,50,102,60,103,0,104,100);
            ledger.Observe(card,null,start);
            ledger.Observe(card,usage,end);
            var r=ledger.Snapshot(a.Sid,end);
            Check(r.today=="2026-01-01" && r.started=="2025-12-31" && r.timezone=="Asia/Shanghai","server uses the same UTC+8 calendar across RDP time zones");
            Check(r.days.Count==2 && r.days[0].activeSeconds==2 && r.days[1].activeSeconds==3,
                "midnight and New Year split with multiple same-user GPU PIDs counted only once");
            Check(ledger.Snapshot(b.Sid,end).days.Count==0 && ledger.Snapshot("no-counter",end).days.Count==0,
                "idle, missing counters and guessed session owners never accrue active seconds");
            var running=new Record{sid=a.Sid,startedAt=start.AddSeconds(1).ToString("o"),status="running"};
            ledger.Account(running,end);ledger.Account(running,end);
            var d=ledger.Snapshot(a.Sid,end);
            Check(d.days[0].queueSeconds==1 && d.days[1].queueSeconds==3 && d.days.Sum(x=>x.activeSeconds)==5,
                "queue occupancy uses its own clock and repeated snapshots cannot double-count");
            running.status="ready";ledger.Account(running,end.AddSeconds(5));running.status="held";ledger.Account(running,end.AddSeconds(10));
            ledger.Account(null,end.AddSeconds(15));
            Check(ledger.Snapshot(a.Sid,end).days.Sum(x=>x.queueSeconds)==4,"ready, held and empty slots do not accrue queue time");
            usage.Add(103,0,8);
            ledger.Observe(card,usage,end.AddSeconds(45));
            Check(ledger.Snapshot(b.Sid,end).days.Count==0,"long sampling gap never credited to live GPU activity");
            ledger.Observe(card,usage,end.AddSeconds(48));
            Check(ledger.Snapshot(b.Sid,end).days.Single().activeSeconds==3,"other users are measured independently below the alert threshold");
            ledger.Observe(card,null,end.AddSeconds(51));
            Check(ledger.Snapshot(a.Sid,end).days.Sum(x=>x.activeSeconds)==8,"counter loss cannot extend active time");
            var reserved=new UsageLedger(null,start);
            var hold=new Record{sid=a.Sid,status="paused",pauseStartedAt=start.AddSeconds(1).ToString("o"),pauseUntil=end.ToString("o")};
            reserved.Account(hold,start.AddSeconds(3));reserved.Account(hold,end.AddSeconds(20));
            var charged=reserved.Snapshot(a.Sid,end).days;
            Check(charged.Sum(x=>x.queueSeconds)==4 && charged.Sum(x=>x.activeSeconds)==0,
                "paused time counts as reserved queue time only, capped at the deadline");
            var isolated=new UsageLedger(null,start);isolated.Observe(card,null,start,a.Sid);isolated.Observe(card,usage,end,a.Sid);
            Check(isolated.Snapshot(b.Sid,end).days.Count==0 && isolated.Snapshot(a.Sid,end).days.Count==2,"read-only monitor collects only the current SID");
            ledger.Flush(end,true);
            var loaded=new UsageLedger(path,end.AddHours(3));
            Check(loaded.Snapshot(a.Sid,end,2025).days.Single().date=="2025-12-31" &&
                loaded.Snapshot(a.Sid,end,2026).days.Single().activeSeconds==6,"per-year reports survive an atomic ledger save and restart");
            Check(loaded.Snapshot(a.Sid,end.AddDays(365),0,true).days.Count==0 &&
                loaded.Snapshot(a.Sid,end.AddDays(364),0,true).days.Count==1,
                "rolling desktop view requests exactly 365 calendar days");
            Check(loaded.Snapshot(a.Sid,end,2025,true).days.Count==2 && loaded.Snapshot(a.Sid,end.AddDays(7),2025,true).days.Count==1,
                "annual desktop view keeps the current seven day summary separate");
            var snapshot=loaded.Snapshot(a.Sid,end);snapshot.days[0].activeSeconds=800;
            Check(loaded.Snapshot(a.Sid,end).days[0].activeSeconds==2,"editing a reply cannot mutate the ledger");
            var capped=new Record{status="running",startedAt=end.ToString("o"),sid=b.Sid,minutes=1};
            loaded.Account(capped,end.AddHours(3).AddSeconds(1));
            Check(loaded.Snapshot(b.Sid,end).days[0].queueSeconds==0,"a restart does not charge downtime or expired manual slots");
            var broken=Path.Combine(root,"broken");
            Directory.CreateDirectory(broken);
            File.WriteAllText(Path.Combine(broken,"usage.json"),"broken");
            var fallback=new UsageLedger(broken,end);
            fallback.Flush(end,true);
            Check(fallback.Snapshot(a.Sid,end).warning!=null && File.ReadAllText(Path.Combine(broken,"usage.json"))=="broken",
                "damaged usage data is preserved for recovery without blocking the queue");

            var sync=Path.Combine(root,"account-sync");
            using(var q=new Scheduler(sync,new Options()))
            {
                q.Observe(Gpu.Simulation());
                var own=q.Handle(a,Manual("manual"));
                q.Tick();
                Check(Op(q,a,"usage").usage.days.Count==0,"scheduler excludes unconfirmed manual reservations");
                Op(q,a,"start",own.task.id);Thread.Sleep(65);
                var mine=q.Handle(a,new Request{op="status",includeUsage=true});
                Check(mine.usage.days.Sum(x=>x.queueSeconds)>0 && Op(q,a,"status").usage==null,
                    "board requests live usage without expanding default status responses");
                var other=q.Handle(b,new Request{op="usage",id=own.task.id,name=a.Name});
                Check(other.usage.days.Count==0 && other.task==null && !Common.Json(other).Contains(a.Sid),
                    "even an administrator cannot query a different caller's usage through ID or username");
                Check(q.Handle(a,new Request{op="usage",year=1995}).code=="invalid","out-of-retention year rejected");
                Op(q,a,"finish",own.task.id);
                Check(q.Handle(a,new Request{op="status",activeOnly=true}).tasks.Count==0 &&
                    Op(q,a,"status").tasks.Single().id==own.task.id,"desktop active-only status leaves full CLI history intact");
                for(int i=0;i<155;i++)
                    q.state.jobs.Add(new Record{sid=b.Sid,endedAt=Common.Now(),status="cancelled",id=i.ToString()});
            }
            using(var q=new Scheduler(sync,new Options()))
                Check(q.state.jobs.Count==150 && Op(q,a,"usage").usage.days.Sum(x=>x.queueSeconds)>0,
                    "usage persists independently of the 150-row history window");
            // Calendar layout, hit targets and bins are checked in React and the real WebView2 integration suite.
        }
        static void Arguments()
        {
            var expected=new[]{"D:\\wow dir\\train.exe","c\\","ab\"test","", "x y", "中文", "a\\\\\"x","--json","--", @"D:\tmp path\"};
            var got=Native.Split(String.Join(" ",expected.Select(Native.Quote)));
            Check(expected.SequenceEqual(got),"Windows quoting round-trip");
            var spec=new Spec{cwd="D:\\中文",file="train.exe",args=expected,env=new Dictionary<string,string>{{"PRIVATE","abc!"}}};
            var secret=Common.Seal(spec);
            Check(!secret.Contains("abc!") && Common.Open(secret).args.SequenceEqual(expected),"DPAPI payload round-trip");
        }
        static void CommandHistoryTests(string temp)
        {
            string file=Path.Combine(temp,"history","commands.dat");
            var history=new CommandHistory(file);
            Check(history.Read().Length==0 && !File.Exists(file),"empty history does not create a profile");
            string line="\"D:\\Program Files\\Python\\python.exe\"  训练.py --name \"run one\"";
            history.Remember(line);history.Remember("whoami.exe");history.Remember(line);
            history.Remember("   ");history.Remember("first\nsecond");history.Remember(new string('x',32001));
            Check(new CommandHistory(file).Read().SequenceEqual(new[]{line,"whoami.exe"}),
                "private history persists original quotes and spacing, promotes duplicates and rejects unsafe input");
            Check(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("whoami.exe"),
                "personal command history uses an encrypted file");
            history.RememberBatch(new[]{"cmd1","whoami.exe","cmd2","cmd1","bad\nline"});
            Check(history.Read().SequenceEqual(new[]{"cmd1","cmd2","whoami.exe",line}),
                "a batch history write keeps the newest occurrence of each single-line command");
            for(int i=0;i<CommandHistory.Capacity+3;i++)history.Remember("test "+i);
            var recent=history.Read();
            Check(recent.Length==CommandHistory.Capacity && recent.First()=="test 52" && recent.Last()=="test 3",
                "history keeps exactly the newest fifty unique commands");
            history.Clear();
            Check(!File.Exists(file) && !history.Read().Any(),"clearing history removes only its private store");
            Parallel.For(0,8,i=>new CommandHistory(file).Remember("writer "+i));
            Check(history.Read().Distinct().Count()==8 && !Directory.GetFiles(Path.GetDirectoryName(file),"*.tmp").Any(),
                "concurrent desktop and agent writers preserve all accepted commands without temporary files");
        }
        static void ProcessTree()
        {
            Common.Demo=true;
            Environment.SetEnvironmentVariable("GPUQ_TEST_ID",Guid.NewGuid().ToString("N").Substring(0,16));
            var j=new Record{sid=Common.Sid,id=Guid.NewGuid().ToString("N").Substring(0,16)};
            string file=Path.Combine(Path.GetTempPath(),"gpuq-child-"+j.id);
            try
            {
                using(var run=Experiment.Start(j))
                {
                    Check(run.Contains(run.Pid),"job membership includes worker");
                    Check(!run.Contains(Process.GetCurrentProcess().Id),"unrelated PID stays outside the job");
                    for(int n=0;n<80 && !File.Exists(file);n++) Thread.Sleep(50);
                    Thread.Sleep(80);
                    int child=Int32.Parse(File.ReadAllText(file));
                    Check(run.Contains(child),"managed descendant is excluded from outside GPU alerts");
                }
            }
            finally {Common.Demo=false;if(File.Exists(file)) File.Delete(file);}
        }
        static int Main(string[] args)
        {
            if(args.Length==3 && args[0]=="--demo" && args[1]=="terminal") return 0;
            if(args.Length==1 && args[0]=="job-child") {Thread.Sleep(20000);return 0;}
            if(args.Length==3 && args[0]=="--demo" && args[1]=="worker")
            {
                using(var p=Process.Start(new ProcessStartInfo(Common.Exe,"job-child") {UseShellExecute=false,CreateNoWindow=true}))
                {
                    File.WriteAllText(Path.Combine(Path.GetTempPath(),"gpuq-child-"+args[2]),p.Id.ToString());
                    p.WaitForExit();
                }
                return 0;
            }
            string temp=Path.Combine(Path.GetTempPath(),"gpuq-unit-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try
            {
                SharedPipeAccess();Fairness(temp);PersonalQueueTests(temp); PushTests(temp); Metrics(temp); Arguments(); CommandHistoryTests(temp); Adjust(temp); PauseTests(temp); IdleMeans(); Recognition(temp); UsageTests(temp); MailTests(temp); ProcessTree();
                UpdateTests(temp);
                Console.WriteLine("{0} checks passed.",checks);return 0;
            }
            catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
            finally {Directory.Delete(temp,true);}
        }
    }
}
