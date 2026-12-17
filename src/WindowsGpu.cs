using System;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LabQueue
{
    // Match the NVIDIA device by PCI address, never by its position in the list of
    // Windows adapters. RDP, virtual displays and integrated GPUs also have LUIDs.
    internal sealed class WindowsGpu
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Adapter { public uint handle,low,high,sources,precise; }
        [StructLayout(LayoutKind.Sequential)]
        struct Adapters { public uint count; public IntPtr items; }
        [StructLayout(LayoutKind.Sequential)]
        struct AdapterQuery { public uint handle,type; public IntPtr data; public uint size; }
        [StructLayout(LayoutKind.Sequential)]
        struct Address { public uint bus,device,function; }
        // Windows SDK d3dkmthk.h, x64 D3DKMT_QUERYSTATISTICS. Only the adapter's
        // NodeCount and each node's GlobalInformation.RunningTime are needed.
        [StructLayout(LayoutKind.Explicit,Size=0x328)]
        struct Statistics
        {
            [FieldOffset(0)] public uint type;
            [FieldOffset(4)] public uint low;
            [FieldOffset(8)] public uint high;
            [FieldOffset(24)] public long running;
            [FieldOffset(28)] public uint nodes;
            [FieldOffset(0x320)] public uint node;
        }
        [DllImport("gdi32.dll")] static extern int D3DKMTEnumAdapters2(ref Adapters list);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
        [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
        [DllImport("gdi32.dll")] static extern int D3DKMTQueryStatistics(ref Statistics stats);

        readonly uint low,high;
        public readonly string prefix;
        public readonly string pci;
        WindowsGpu(string pci,Adapter adapter)
        {
            this.pci=pci;low=adapter.low;high=adapter.high;
            prefix=String.Format(CultureInfo.InvariantCulture,"luid_0x{0:X8}_0x{1:X8}_phys_",high,low);
        }
        public static WindowsGpu Find(string pci)
        {
            if(String.IsNullOrEmpty(pci) || IntPtr.Size!=8)return null;
            // D3DKMT_ADAPTERADDRESS has no PCI domain. Do not guess on ambiguous hardware.
            var match=Regex.Match(pci,@"\A0{4,8}:([0-9a-fA-F]{2}):([0-9a-fA-F]{2})\.([0-7])\z");
            if(!match.Success)return null;
            uint bus=Convert.ToUInt32(match.Groups[1].Value,16),device=Convert.ToUInt32(match.Groups[2].Value,16),
                function=Convert.ToUInt32(match.Groups[3].Value,16);
            const int capacity=64;
            int size=Marshal.SizeOf(typeof(Adapter));
            var list=new Adapters {count=capacity};
            var query=new AdapterQuery {type=6,size=(uint)Marshal.SizeOf(typeof(Address))}; // KMTQAITYPE_ADAPTERADDRESS
            try {
                list.items=Marshal.AllocHGlobal(size*capacity);
                query.data=Marshal.AllocHGlobal((int)query.size);
                if(D3DKMTEnumAdapters2(ref list)!=0 || list.count>capacity)return null;
                WindowsGpu result=null;
                try {
                    for(int i=0;i<list.count;i++){
                        var a=(Adapter)Marshal.PtrToStructure(IntPtr.Add(list.items,i*size),typeof(Adapter));
                        query.handle=a.handle;
                        if(D3DKMTQueryAdapterInfo(ref query)!=0)continue;
                        var address=(Address)Marshal.PtrToStructure(query.data,typeof(Address));
                        if(address.bus!=bus || address.device!=device || address.function!=function)continue;
                        if(result!=null)return null;
                        result=new WindowsGpu(pci,a);
                    }
                    return result;
                }finally{
                    for(int i=0;i<list.count;i++){
                        uint h=unchecked((uint)Marshal.ReadInt32(list.items,i*size));
                        if(h!=0)D3DKMTCloseAdapter(ref h);
                    }
                }
            }catch(EntryPointNotFoundException){return null;}
            catch(DllNotFoundException){return null;}
            finally{
                if(list.items!=IntPtr.Zero)Marshal.FreeHGlobal(list.items);
                if(query.data!=IntPtr.Zero)Marshal.FreeHGlobal(query.data);
            }
        }

        // A visible board can sample the global scheduler counters without launching
        // another nvidia-smi process or enumerating other users' processes every second.
        long[] previous;
        long last;
        public int? ReadLive()
        {
            try {
                var stats=new Statistics{low=low,high=high};
                if(previous==null){
                    if(D3DKMTQueryStatistics(ref stats)!=0 || stats.nodes<1 || stats.nodes>256)return null;
                    previous=new long[stats.nodes];last=0;
                }
                long now=Stopwatch.GetTimestamp(),elapsed=now-last,peak=0;
                bool valid=last!=0 && elapsed>0 && elapsed<=3*Stopwatch.Frequency;
                for(int i=0;i<previous.Length;i++){
                    stats=new Statistics{type=5,low=low,high=high,node=(uint)i}; // D3DKMT_QUERYSTATISTICS_NODE
                    if(D3DKMTQueryStatistics(ref stats)!=0){previous=null;return null;}
                    if(stats.running<previous[i])valid=false;
                    peak=Math.Max(peak,stats.running-previous[i]);
                    previous[i]=stats.running;
                }
                last=now;
                if(!valid)return null;
                // WDDM GPU Engine running time is in 100 ns ticks.
                return EngineLoad.Percent(100.0*peak*Stopwatch.Frequency/(elapsed*(double)TimeSpan.TicksPerSecond));
            }catch(EntryPointNotFoundException){return null;}
            catch(DllNotFoundException){return null;}
        }
    }
}
