using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace LabQueue
{
    public sealed class KernelSample
    {
        public string name,device;
        public int id;
        public double ns;
        public double? sm,tensor,read,write,gbps,fp32;
    }

    // Only retain scalar device readings. A Card can also contain other people's process details.
    internal sealed class GpuHistory
    {
        const string Header="timestamp_utc,windows_busiest_engine_pct,windows_interval_s,nvidia_gpu_busy_pct,"+
            "vram_rw_busy_pct,vram_used_mib,vram_total_mib,sm_clock_mhz,memory_clock_mhz,temperature_c,"+
            "power_w,power_limit_w,pstate,sw_power_cap,thermal_slowdown";
        const string KernelHeader="kernel_id,kernel_name,gpu_model,duration_ns,sm_active_pct,dram_read_gb_s,"+
            "dram_write_gb_s,dram_total_gb_s,tensor_pipe_active_pct,scalar_fp32_tflops";
        sealed class Row {public DateTime at;public string line;}
        readonly Queue<Row> samples=new Queue<Row>();
        string device;
        DateTime last;

        static string Flag(bool? flag){return !flag.HasValue?"":flag.Value?"1":"0";}
        static string Cell(object v){return Convert.ToString(v,CultureInfo.InvariantCulture);}
        internal void Add(Card g)
        {
            DateTime at;
            if(g==null || g.error!=null || String.IsNullOrEmpty(g.uuid) || g.uuid=="SIMULATED" ||
                !DateTime.TryParseExact(g.sampledAt,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out at))return;
            at=at.ToUniversalTime();
            if(g.uuid!=device){samples.Clear();last=DateTime.MinValue;device=g.uuid;}
            if(at<=last)return; // A service reply can be read several times during one sample.
            last=at;
            bool windows=g.utilizationSource=="windows" && g.utilization>=0;
            string state=g.performanceState??"";
            if(!System.Text.RegularExpressions.Regex.IsMatch(state,@"\AP[0-9]{1,2}\z"))state="";
            var fields=new object[]{at.ToString("o",CultureInfo.InvariantCulture),
                windows?(int?)g.utilization:null,windows?g.utilizationSeconds:null,g.nvidiaUtilization,
                g.memoryBusyPercent,g.usedMiB>=0?(int?)g.usedMiB:null,g.totalMiB>0?(int?)g.totalMiB:null,
                g.smClockMHz,g.memoryClockMHz,g.temperature,g.powerWatts,g.powerLimitWatts,
                state,Flag(g.powerLimited),Flag(g.thermalLimited)};
            samples.Enqueue(new Row{at=at,line=String.Join(",",fields.Select(Cell))});
            while(samples.Count>3600 || (at-samples.Peek().at).TotalHours>1)samples.Dequeue();
        }

        internal string[] Since(DateTime from)
        {
            return samples.Where(r=>r.at>=from).Select(r=>r.line).ToArray();
        }
        static string CsvText(string value,int size)
        {
            string text=Common.Clean(value,size);
            // An untrusted profiler file may contain spreadsheet formulas or quoted C++ names.
            if(text.Length>0 && "=+-@＝＋－＠".IndexOf(text[0])>=0)text="'"+text;
            return "\""+text.Replace("\"","\"\"")+"\"";
        }
        internal static string[] KernelRows(KernelSample[] kernels)
        {
            if(kernels==null || kernels.Length==0 || kernels.Length>50)
                throw new Problem("invalid","请先导入有效的内核报告。");
            var result=new List<string>();
            foreach(var k in kernels){
                if(k==null || k.id<0 || k.ns<=0 || k.sm>100 || k.tensor>100 ||
                    new double?[]{k.ns,k.sm,k.read,k.write,k.gbps,k.tensor,k.fp32}.Any(v=>
                        v.HasValue && (v.Value<0 || Double.IsInfinity(v.Value) || Double.IsNaN(v.Value))))
                    throw new Problem("invalid","内核数据超出有效范围。");
                result.Add(String.Join(",",new object[]{k.id,CsvText(k.name,512),CsvText(k.device,128),
                    k.ns,k.sm,k.read,k.write,k.gbps,k.tensor,k.fp32}.Select(Cell)));
            }
            return result.ToArray();
        }
        internal static void Write(string path,string[] rows,bool overwrite,bool kernels=false)
        {
            if(rows.Length==0)throw new Problem("empty","所选时段还没有 GPU 采样，请等待下次刷新或扩大时段。");
            if(!String.Equals(Path.GetExtension(path),".csv",StringComparison.OrdinalIgnoreCase))
                throw new Problem("invalid","请使用 .csv 扩展名。");
            using(var file=new FileStream(path,overwrite?FileMode.Create:FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(file,new UTF8Encoding(true))){
                writer.WriteLine(kernels?KernelHeader:Header);
                foreach(string line in rows)writer.WriteLine(line);
            }
        }
    }
}
