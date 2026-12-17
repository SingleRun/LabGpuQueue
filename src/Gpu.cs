using System;
using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LabQueue
{
    internal static class Gpu
    {
        static int Metric(XmlNode parent,string path)
        {
            var node=parent.SelectSingleNode(path);
            int result;
            return node!=null && Int32.TryParse(node.InnerText.Trim().Split(' ')[0],out result) ? result : -1;
        }
        static int? Reading(XmlNode node,params string[] paths)
        {
            foreach(string path in paths)
            {
                double value;
                if(Double.TryParse(Value(node,path).Split(' ')[0],NumberStyles.Float,CultureInfo.InvariantCulture,out value)
                    && value>=0 && value<=Int32.MaxValue) return (int)Math.Round(value);
            }
            return null;
        }
        static bool? Reason(XmlNode node,string name)
        {
            string text=Value(node,"clocks_event_reasons/clocks_event_reason_"+name);
            if(text=="")text=Value(node,"clocks_throttle_reasons/clocks_throttle_reason_"+name);
            if(text=="Active")return true;
            if(text=="Not Active")return false;
            return null;
        }
        static string Value(XmlNode node, string path)
        {
            var e=node.SelectSingleNode(path);
            return e==null ? "" : e.InnerText.Trim();
        }
        public static Card Parse(string data,string uuid)
        {
            var doc=new XmlDocument { XmlResolver=null };
            using (var reader=XmlReader.Create(new StringReader(data),new XmlReaderSettings {
                DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=8*1024*1024
            })) doc.Load(reader);
            foreach(XmlNode node in doc.SelectNodes("/nvidia_smi_log/gpu"))
            {
                string id=Value(node,"uuid");
                if(!id.StartsWith("GPU-",StringComparison.Ordinal) ||
                    (!String.IsNullOrEmpty(uuid) && !id.Equals(uuid,StringComparison.OrdinalIgnoreCase))) continue;
                var card=new Card { uuid=id,name=Value(node,"product_name"),sampledAt=Common.Now(),
                    temperature=Reading(node,"temperature/gpu_temp"),
                    memoryBusyPercent=Reading(node,"utilization/memory_util"),
                    smClockMHz=Reading(node,"clocks/sm_clock"),memoryClockMHz=Reading(node,"clocks/mem_clock"),
                    performanceState=Value(node,"performance_state"),
                    powerLimitWatts=Reading(node,"gpu_power_readings/current_power_limit","power_readings/power_limit"),
                    powerLimited=Reason(node,"sw_power_cap"),
                    thermalLimited=Reason(node,"hw_thermal_slowdown") | Reason(node,"sw_thermal_slowdown"),
                    powerWatts=Reading(node,"gpu_power_readings/instant_power_draw","gpu_power_readings/average_power_draw","power_readings/power_draw"),
                    usedMiB=Metric(node,"fb_memory_usage/used"),totalMiB=Metric(node,"fb_memory_usage/total"),
                    pciBusId=Value(node,"pci/pci_bus_id"),utilization=Reading(node,"utilization/gpu_util")??-1 };
                if(card.memoryBusyPercent>100)card.memoryBusyPercent=null;
                if(!System.Text.RegularExpressions.Regex.IsMatch(card.performanceState,@"\AP(?:[0-9]|1[0-5])\z"))
                    card.performanceState=null;
                if(card.utilization<0 || card.utilization>100)card.utilization=-1;
                else {card.nvidiaUtilization=card.utilization;card.utilizationSource="nvidia";}
                var seen=new System.Collections.Generic.HashSet<int>();
                foreach(XmlNode p in node.SelectNodes("processes/process_info"))
                {
                    string type=Value(p,"type");
                    int pid;
                    if((type!="C" && type!="C+G" && type!="G") ||
                       !Int32.TryParse(Value(p,"pid"),out pid) || pid<=0 || !seen.Add(pid))continue;
                    var item=Native.DescribeProcess(pid,Value(p,"process_name"));
                    item.gpuType=type;
                    if(type=="C")card.outside.Add(item);
                    else card.graphics.Add(item);
                }
                return card;
            }
            throw new InvalidDataException("未找到指定的 NVIDIA GPU。");
        }
        public static Card Read(string uuid)
        {
            try
            {
                string exe=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
                var options=new ProcessStartInfo(exe,"-q -x") { UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Environment.SystemDirectory };
                using(var p=Process.Start(options))
                {
                    Task<string> xml=p.StandardOutput.ReadToEndAsync();
                    Task<string> err=p.StandardError.ReadToEndAsync();
                    if(!p.WaitForExit(7000)) { try {p.Kill();} catch {} throw new TimeoutException("nvidia-smi 查询超时。"); }
                    if(p.ExitCode!=0) throw new IOException("nvidia-smi 退出码 "+p.ExitCode+" "+Common.Clean(err.Result,100));
                    return Parse(xml.Result,uuid);
                }
            }
            catch(Exception ex) {return new Card { error=Common.Clean(ex.Message,200),sampledAt=Common.Now(),utilization=-1 };}
        }
        public static Card Simulation()
        {
            return new Card {uuid="SIMULATED",name="模拟设备 · CUDA 不可见",sampledAt=Common.Now(),utilization=0,usedMiB=0,totalMiB=0};
        }
    }
}
