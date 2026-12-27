// Exercise the shipping UI, isolated preview scheduler and real pipe. No CUDA or shared service.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace LabQueue
{
    static class Stress
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
        static readonly Stopwatch Wall=Stopwatch.StartNew();
        static readonly PerformanceCounterCategory Counters=new PerformanceCounterCategory("Process");
        static readonly HashSet<int> BrowserIds=new HashSet<int>();
        static Board form;
        static WebView2 web;
        static Process scheduler;
        static CoreWebView2 Core {get{return web.CoreWebView2;}}
        static double prevTime,prevCpu;
        static long prevScript;
        static string Day(DateTime date){return date.ToString("yyyy-MM-dd");}
        static void Seed(string dir)
        {
            Directory.CreateDirectory(dir);
            var state=new QueueState {paused=true};
            var now=DateTime.UtcNow;
            string sid=WindowsIdentity.GetCurrent().User.Value;
            for(int i=0;i<150;i++)
            {
                var start=now.AddHours(-i-1);
                state.jobs.Add(new Record {id=(i+1).ToString("x16"),user="LAB\\tester",sid=sid,status="succeeded",
                    submittedAt=start.AddMinutes(-30).ToString("o"),startedAt=start.ToString("o"),endedAt=start.AddMinutes(45).ToString("o"),
                    exitCode=0,name="实验室离屏测试 · "+i});
            }
            state.jobs.Add(new Record {id="aaaaaaaaaaaaaaaa",user="LAB\\other",sid="preview-only",status="queued",
                kind="manual",name="等待中的手动任务",submittedAt=now.ToString("o")});
            for(int i=0;i<40;i++)
                state.jobs.Add(new Record {id=(i+151).ToString("x16"),user="LAB\\tester",sid=sid,status="queued",
                    personal=true,kind="manual",name="个人任务 "+i,submittedAt=now.ToString("o")});
            File.WriteAllText(Path.Combine(dir,"queue.json"),Json.Serialize(state));
            var days=new Dictionary<string,UsageDay>();
            var today=now.AddHours(8).Date;
            var startDay=new DateTime(today.Year-4,1,1);
            for(var d=startDay;d<=today;d=d.AddDays(1))
                days[Day(d)]=new UsageDay{date=Day(d),activeSeconds=1000*d.Day,queueSeconds=1200*d.Day};
            var file=new UsageFile {started=Day(startDay)};
            file.accounts[sid]=days;
            File.WriteAllText(Path.Combine(dir,"usage.json"),Json.Serialize(file));
            Console.WriteLine("Seeded "+days.Count+" days, 150 completed jobs, 40 personal submissions and one paused dispatcher.");
        }
        static async Task Wait(string test)
        {
            var elapsed=Stopwatch.StartNew();
            do {
                if(Core!=null && await Core.ExecuteScriptAsync("!!("+test+")")=="true")return;
                await Task.Delay(15);
            }while(elapsed.Elapsed.TotalSeconds<15);
            throw new Exception("Missing "+test+" "+(Core==null?"":await Core.ExecuteScriptAsync("document.body.innerText.slice(0,400)")));
        }
        static async Task Click(string selector)
        {
            if(await Core.ExecuteScriptAsync("(()=>{const c=document.querySelector("+Json.Serialize(selector)+");if(!c||c.disabled)return false;c.click();return true})()")!="true")
                throw new Exception("Cannot click "+selector);
        }
        static async Task Cycle(int cycle)
        {
            await Click("[data-nav=usage]");
            await Wait("document.querySelectorAll('[data-date]').length===365");
            await Click("[data-date]:nth-child("+(10+cycle%320)+")");
            await Click("[data-nav=history]");
            await Wait("document.querySelectorAll('[data-job]').length===20&&document.querySelector('.jobs .count').textContent==='150'");
            await Click("[aria-label=下一页]");
            await Wait("document.querySelector('.pagination').textContent.includes('21–40')");
            await Click("[data-menu]");
            await Click(".menu button");
            await Wait("document.querySelector('dialog pre')?.textContent.includes('暂无日志')");
            await Click(".modal-head button");
            await Click("[data-nav=outside]");
            await Click("[data-nav=agent]");
            await Click("[data-agent-tab='1']");
            await Wait("document.querySelector('.push-target')");
            await Click("[data-agent-tab='2']");
            await Click(".record-title .primary");
            await Wait("document.querySelector('.push-editor .push-members label')");
            await Click(".modal-head button");
            await Click("[data-nav=queue]");
            await Wait("document.querySelectorAll('[data-personal]').length===4");
            await Click("[data-action=expand-personal]");
            await Wait("document.querySelectorAll('[data-personal]').length===39");
            await Click("[data-action=batch-submit]");
            await Click(".add-experiment");
            await Click(".modal-head button");
            await Click("[data-action=submit]");
            await Click(".modes button:nth-child(2)");
            await Click(".modes button:nth-child(3)");
            await Click(".modal-head button");
            await Click(".refresh");
            await Wait("document.querySelector('[data-page=queue] [data-status=queued]')&&!document.querySelector('dialog,.menu')");
        }
        static async Task<Dictionary<string,object>> Protocol(string method)
        {
            return Json.Deserialize<Dictionary<string,object>>(await Core.CallDevToolsProtocolMethodAsync(method,"{}"));
        }
        static double MiB(double n){return Math.Round(n/1048576,2);}
        static async Task Sample(string phase,int cycles,bool collect)
        {
            await Task.Delay(450);
            // DevTools and managed collections are diagnostic only. Never call them in production.
            if(collect){
                await Protocol("HeapProfiler.collectGarbage");
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                await Task.Delay(300);
            }
            var dom=await Protocol("Memory.getDOMCounters");
            var heap=await Protocol("Runtime.getHeapUsage");
            var metrics=await Protocol("Performance.getMetrics");
            long script=0;
            foreach(Dictionary<string,object> item in (System.Collections.IEnumerable)metrics["metrics"])
                if((string)item["name"]=="ScriptDuration")script=(long)(Convert.ToDouble(item["value"])*1000);
            foreach(var info in Core.Environment.GetProcessInfos())BrowserIds.Add(info.ProcessId);
            var managed=GC.GetTotalMemory(false);
            var d=Counters.ReadCategory();
            int self,count=0,handles=0;
            using(var current=Process.GetCurrentProcess())self=current.Id;
            long rss=0,commit=0,host=0,service=0;
            double cpu=0;
            foreach(InstanceData item in d["ID Process"].Values)
            {
                int pid=(int)item.Sample.RawValue;
                if(pid!=self && pid!=scheduler.Id && !BrowserIds.Contains(pid))continue;
                string n=item.InstanceName;
                long ram=d["Working Set - Private"][n].Sample.RawValue;
                if(pid==scheduler.Id){service=ram;continue;}
                if(pid==self)host=ram;else count++;
                rss+=ram;commit+=d["Private Bytes"][n].Sample.RawValue;
                handles+=(int)d["Handle Count"][n].Sample.RawValue;
                cpu+=d["% Processor Time"][n].Sample.RawValue/10000000.0;
            }
            if(count==0)throw new Exception("WebView2 processes not measured");
            double time=Wall.Elapsed.TotalSeconds;
            Console.WriteLine(Json.Serialize(new {phase,cycles,collect,seconds=Math.Round(time,2),browserProcesses=count,
                privateMiB=MiB(rss),commitMiB=MiB(commit),hostMiB=MiB(host),schedulerMiB=MiB(service),
                jsMiB=MiB(Convert.ToDouble(heap["usedSize"])),managedMiB=MiB(managed),
                documents=dom["documents"],nodes=dom["nodes"],listeners=dom["jsEventListeners"],handles,
                scriptMs=script-prevScript,cpuCorePct=Math.Round((cpu-prevCpu)*100.0/(time-prevTime),2)}));
            prevScript=script;prevTime=time;prevCpu=cpu;
        }
        static async Task Run(int rounds,int perRound,int idle)
        {
            await Wait("document.querySelector('[data-mode=demo] [data-status=queued]')");
            await Protocol("Performance.enable");
            for(int i=0;i<4;i++)await Cycle(i);
            await Sample("warm",0,true);
            int total=0;
            for(int i=1;i<=rounds;i++){
                for(int n=0;n<perRound;n++)await Cycle(++total);
                await Sample("natural",total,false);
                await Sample("retained",total,true);
            }
            await Task.Delay(3000);
            await Sample("idle-start",total,false);
            for(int t=0;t<idle;t+=30){
                await Task.Delay(Math.Min(idle-t,30)*1000);
                await Sample(t+30>=idle?"idle-end":"idle",total,false);
            }
            await Sample("idle-retained",total,true);
            form.WindowState=FormWindowState.Minimized;
            await Task.Delay(7500);
            await Sample("minimized",total,false);
            form.WindowState=FormWindowState.Normal;
            await Task.Delay(2500);
            await Sample("restored",total,true);
        }
        [STAThread]
        static int Main(string[] args)
        {
            string id=Environment.GetEnvironmentVariable("GPUQ_TEST_ID");
            if(!System.Text.RegularExpressions.Regex.IsMatch(id??"","^[0-9a-f]{16}$"))return 3;
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LabGpuQueue","test-"+id);
            if(!String.Equals(Path.GetFullPath(root),Path.GetDirectoryName(Application.ExecutablePath),StringComparison.OrdinalIgnoreCase))return 4;
            SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            Seed(Path.Combine(root,"preview"));
            int result=1;
            using(scheduler=Process.Start(new ProcessStartInfo(Path.Combine(root,"gpuq.exe"),"--demo serve"){CreateNoWindow=true,UseShellExecute=false}))
            try {
                using(form=new Board(false,true){StartPosition=FormStartPosition.Manual,Location=new Point(-16000,-16000),ShowInTaskbar=false}){
                    web=(WebView2)form.Controls[0];
                    form.Shown+=async (s,e)=>{
                        try {await Run(int.Parse(args[0]),int.Parse(args[1]),int.Parse(args[2]));result=0;}
                        catch(Exception ex){Console.Error.WriteLine(ex);}
                        finally {Application.Exit();}
                    };
                    Application.Run(form);
                }
                System.Threading.Thread.Sleep(5000);
                int left=0;
                foreach(int pid in BrowserIds){
                    try{using(var p=Process.GetProcessById(pid))if(!p.HasExited && p.ProcessName=="msedgewebview2")left++;}
                    catch(ArgumentException){}
                }
                Console.WriteLine("Browser processes 5 s after window close: "+left);
                if(left>0)result=2;
            }
            finally{if(!scheduler.HasExited){scheduler.Kill();scheduler.WaitForExit();}}
            return result;
        }
    }
}
