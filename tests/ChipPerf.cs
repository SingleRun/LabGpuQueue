using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace LabQueue
{
    internal partial class BoardSync
    {
        // Same app, card and 3-digit power/2-digit temperature changes in both arms.
        // Only the dynamic arm crosses a palette boundary at each update.
        static readonly PerformanceCounterCategory processes=new PerformanceCounterCategory("Process");
        static double GpuMilliseconds(HashSet<int> ids)
        {
            try {
                var times=new PerformanceCounterCategory("GPU Engine").ReadCategory()["Running Time"];
                long ticks=0;
                bool found=false;
                foreach(InstanceData entry in times.Values){
                    var fields=entry.InstanceName.Split('_');
                    int pid;
                    if(fields.Length<3 || fields[0]!="pid" || !Int32.TryParse(fields[1],out pid) || !ids.Contains(pid))continue;
                    found=true;ticks+=entry.Sample.RawValue;
                }
                return found?ticks/10000.0:Double.NaN;
            }catch{return Double.NaN;}
        }
        static async Task<double[]> ChipMetrics()
        {
            var result=json.Deserialize<Dictionary<string,object>>(await Core.CallDevToolsProtocolMethodAsync("Performance.getMetrics","{}"));
            var metrics=new Dictionary<string,double>();
            foreach(Dictionary<string,object> entry in (System.Collections.IEnumerable)result["metrics"])
                metrics[(string)entry["name"]]=Convert.ToDouble(entry["value"]);
            var ids=new HashSet<int>(Core.Environment.GetProcessInfos().Select(p=>p.ProcessId));
            var snapshot=processes.ReadCategory();
            // Include WebView2 utility processes that may be absent from GetProcessInfos.
            for(int i=0;i<5;i++)
                foreach(InstanceData p in snapshot["ID Process"].Values){
                    if(!p.InstanceName.StartsWith("msedgewebview2",StringComparison.OrdinalIgnoreCase))continue;
                    int parent=(int)snapshot["Creating Process ID"][p.InstanceName].Sample.RawValue;
                    if(ids.Contains(parent))ids.Add((int)p.Sample.RawValue);
                }
            double cpu=0;
            int seen=0;
            foreach(InstanceData p in snapshot["ID Process"].Values){
                if(!ids.Contains((int)p.Sample.RawValue))continue;
                cpu+=snapshot["% Processor Time"][p.InstanceName].Sample.RawValue/10000.0;
                seen++;
            }
            if(seen<2)throw new Exception("WebView2 process counters unavailable");
            return new[]{cpu,1000*metrics["TaskDuration"],1000*metrics["ScriptDuration"],
                1000*metrics["LayoutDuration"],1000*metrics["RecalcStyleDuration"],GpuMilliseconds(ids)};
        }
        static async Task<double[]> ChipSeries(Reply r,bool changing,int count)
        {
            var before=await ChipMetrics();
            for(int i=0;i<count;i++){
                int k=i%3;
                int watts=changing?new[]{108,300,420}[k]:108+k;
                r.gpu.powerWatts=watts;
                r.gpu.temperature=changing?new[]{36,70,85}[k]:36+k;
                Core.PostWebMessageAsJson(json.Serialize(new{type="snapshot",data=r}));
                // Wait for the expected React commit and a paint opportunity, even under load.
                var expression=@"new Promise((done,fail)=>{
                    const end=performance.now()+2000;
                    requestAnimationFrame(function check(){
                      const power=document.querySelector('.metrics>div:last-child strong').firstChild.textContent;
                      if(power==='"+watts+@"')return done(+document.querySelector('.chip').dataset.step);
                      if(performance.now()>end)return fail('stale display');
                      requestAnimationFrame(check)
                    })
                })";
                string value=await Core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",json.Serialize(new{expression,awaitPromise=true,returnByValue=true,timeout=4000}));
                var reply=json.Deserialize<Dictionary<string,object>>(value);
                var result=(Dictionary<string,object>)reply["result"];
                int expected=changing?new[]{1,15,30}[k]:1;
                if(!result.ContainsKey("value") || Convert.ToInt32(result["value"])!=expected)
                    throw new Exception("Wrong GPU frame or timeout: "+value);
            }
            await Task.Delay(120);
            var after=await ChipMetrics();
            return after.Select((n,i)=>(n-before[i])/count).ToArray();
        }
        static async Task<int[]> RetainedChipDom()
        {
            // Diagnostics only. Compare identical colors and pages after temporary nodes are reclaimed.
            await Core.CallDevToolsProtocolMethodAsync("HeapProfiler.collectGarbage","{}");
            var d=json.Deserialize<Dictionary<string,object>>(await Core.CallDevToolsProtocolMethodAsync("Memory.getDOMCounters","{}"));
            return new[]{Convert.ToInt32(d["nodes"]),Convert.ToInt32(d["jsEventListeners"])};
        }
        static async Task MeasureChip(Reply r)
        {
            // The regular board doesn't send a multi-year usage report on the queue page.
            var previous=r.usage;r.usage=null;
            await Core.CallDevToolsProtocolMethodAsync("Performance.enable","{}");
            await ChipSeries(r,true,24);
            var before=await RetainedChipDom();
            var stable=new List<double[]>();var dynamicColor=new List<double[]>();
            for(int round=0;round<6;round++){
                foreach(bool changing in new[]{round%2==0,round%2!=0}){
                    var ms=await ChipSeries(r,changing,60);
                    (changing?dynamicColor:stable).Add(ms);
                    Console.WriteLine("Chip {0} {1}: {2}",round,changing?"dynamic":"stable",
                        String.Join(" ",ms.Select(v=>v.ToString("F4"))));
                }
            }
            Console.WriteLine("Chip means per update (ms): WebView2 CPU / renderer tasks / JS / layout / style / summed GPU engines");
            foreach(var arm in new[]{stable,dynamicColor}){
                var avg=Enumerable.Range(0,6).Select(i=>arm.Average(v=>v[i]).ToString("F4"));
                Console.WriteLine("Chip {0}, n=360: {1}",arm==stable?"stable":"dynamic",String.Join(" ",avg));
            }
            var after=await RetainedChipDom();
            Console.WriteLine("Retained DOM nodes/listeners: {0}/{1} -> {2}/{3}",before[0],before[1],after[0],after[1]);
            Check(after[0]<=before[0]+3 && after[1]<=before[1],"720 GPU updates keep retained nodes and listeners stable");
            await Core.CallDevToolsProtocolMethodAsync("Performance.disable","{}");
            r.usage=previous;
        }
    }
}
