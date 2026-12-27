using System;
using System.IO;
using System.IO.Pipes;
using System.Diagnostics;
using System.Globalization;
using System.Collections.Generic;
using System.Text;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Web.Script.Serialization;

[assembly: System.Reflection.AssemblyTitle(LabQueue.Common.ProductName)]
[assembly: System.Reflection.AssemblyProduct(LabQueue.Common.ProductName)]

namespace LabQueue
{
    internal sealed class Problem : Exception
    {
        public readonly string Code;
        public Problem(string code, string message) : base(message) { Code = code; }
    }

    // These types define the public JSON contract. Never serialize a Record in a public reply.
    public sealed class TaskInfo
    {
        public string id, name, user, status, submittedAt, startedAt, endedAt, reason;
        public string kind="command", readyUntil, program;
        public int? terminalPid,commandRevision;
        public bool pauseOnTurn,hasGpuControl,canExtend,canEditCommand,pauseExpired;
        public string pauseUntil,runSince,pauseCause;
        public bool commandRunning;
        [ScriptIgnore] public bool NeedsAttention {get{return status=="held" || (status=="paused" && pauseCause!=null);}}
        public int pauseMinutes,renewWindowMinutes,remainingSeconds,extensionCount,attempt;
        public long previousRunMs;
        public bool? showTerminal;
        public ClaimActivity claimActivity;
        public MailSelection notify;
        public string readyDelivery,finishDelivery;
        public string[] pushIds;
        public bool mine,personal;
        public int? personalPosition;
        public int? position, exitCode, pid, timeLimitMinutes;
        [ScriptIgnore] public bool Active { get { return Waiting || InSlot; } }
        [ScriptIgnore] public bool Waiting {get {return status=="queued" || status=="held";}}
        [ScriptIgnore] public bool InSlot {get {return status=="running" || status=="ready" || status=="paused";}}
        [ScriptIgnore] public bool Manual {get {return kind=="manual";}}
    }
    public sealed class Outside
    {
        public int pid;
        public string user, program, attribution, instance, candidateReason, gpuType;
        internal string ownerSid;
        public int sessionId;
        public double? averagePercent, processAveragePercent;
        public int observedSeconds;
    }
    public sealed class Card
    {
        public string name, uuid, sampledAt, error, pciBusId, utilizationSource;
        public int usedMiB, totalMiB, utilization;
        // Stable public reading for the dashboard. Never substitute the driver for a missing engine counter.
        public int? gpuUtilization {get{return utilizationSource=="windows" && utilization>=0 && utilization<=100?(int?)utilization:null;}}
        public int? nvidiaUtilization;
        public double? utilizationSeconds,averagePercent;
        public int? temperature, powerWatts;
        public int? memoryBusyPercent, smClockMHz, memoryClockMHz, powerLimitWatts;
        public string performanceState;
        public bool? powerLimited, thermalLimited;
        public int windowSeconds, thresholdPercent, observing;
        internal const string MissingCounters="部分计算进程缺少计数器，暂不判断。";
        public string counterWarning;
        public List<Outside> unmeasured = new List<Outside>();
        public List<Outside> outside = new List<Outside>();
        // Keep graphics separate until usage accounting finishes. Do not
        // credit idle desktop redraws to the heatmap or to another PID's alert.
        internal readonly List<Outside> graphics=new List<Outside>();
        internal readonly List<Outside> monitoring=new List<Outside>();

        // Keep sampling during debugging. Once the reservation ends, a sustained
        // process is visible again immediately, without waiting for a new window.
        internal Card DuringReservation(string sid)
        {
            var view=(Card)MemberwiseClone();
            view.outside=outside.FindAll(p=>p.ownerSid!=sid);
            view.unmeasured=unmeasured.FindAll(p=>p.ownerSid!=sid);
            view.observing=monitoring.FindAll(p=>p.ownerSid!=sid && p.candidateReason=="warming_up").Count;
            if(unmeasured.Count!=0 && view.unmeasured.Count==0 && counterWarning==MissingCounters)
                view.counterWarning=null;
            return view;
        }
    }
    public sealed class Reply
    {
        public bool ok = true;
        public string code, message, user, mode, block, payload, gpuUuid;
        public bool admin, paused;
        public bool? hasUnfinishedTasks;
        public int maxMinutes, manualGraceMinutes, pauseMinutes, renewWindowMinutes;
        public int defaultPauseMinutes, defaultRenewWindowMinutes;
        public List<Outside> candidates,monitorCandidates;
        public TrendPoint[] trend;
        public TaskInfo task;
        public List<TaskInfo> tasks;
        public PersonalQueueView personalQueue;
        public Card gpu;
        public PushCounts pushCounts;
        public List<PushView> pushes;
        public PushView pushView;
        public int? nextOffset;
        public List<AgentTarget> targets;
        public string cursor,currentThreadId;
        public PushPacket delivery;
        public UsageReport usage;
        public MailView mail;
        public UpdateView update;
        public string log;
        public int? revision;
        // Populated by an explicit owner-side read only. Never included in TaskInfo.
        public string cwd,commandLine;
        public string[] command;
        public static Reply Fail(string code, string message) { return new Reply { ok=false, code=code, message=message }; }
    }
    public class Submission
    {
        public PushSpec push;
        public string name,payload,kind;
        public int minutes;
        public bool showTerminal=true;
        public MailSelection notify;
    }
    public sealed class Request : Submission
    {
        public string op, id, instance;
        public Submission[] items;
        public string[] taskIds;
        public bool confirmImmediate,rearm;
        public bool? pushPaused;
        public string ticketId,deliveryKey,receipt,deliveryState;
        public int offset;
        public bool confirmDuplicate;
        public int position;
        public int? expectedPosition,personalLimit,previousPersonalLimit;
        public bool? queuePaused,continueOnFailure,expectedPersonal;
        public int pid, year, pauseMinutes, renewWindowMinutes, previousPauseMinutes, previousRenewWindowMinutes;
        public bool confirmStop;
        public bool? expectedCommandRunning;
        public string expectedPauseUntil;
        public int? expectedAttempt;
        public int? revision;
        public bool includeUsage,activeOnly,calendarView,includeTrend;
        public bool mailDetails;
        public string client,clientVersion,target,due;
        public bool desktopOnly,updateDetails,includeReleases;
        public string address,mailSecret,verification;
    }
    public sealed class Spec
    {
        public string cwd, file;
        public string[] args;
        public Dictionary<string,string> env;
    }
    internal static class Common
    {
        public const string ProductName = "实验室GPU排队";
        public const string Service = "LabGpuQueue";
        public const int MaxBytes = 1024*1024;
        public const int MaxJsonChars = 32*1024*1024;
        public const int MaxPayload = 256*1024;
        public static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        public static readonly string Sid = WindowsIdentity.GetCurrent().User.Value;
        public static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string Exe = Path.Combine(AppDir, "gpuq.exe");
        public static string InstallRoot
        {
            get{
                var d=new DirectoryInfo(AppDir);
                if(d.Name!=BuildVersion.Value || d.Parent==null || d.Parent.Name!="versions" || d.Parent.Parent==null)return null;
                return d.Parent.Parent.FullName;
            }
        }
        public static readonly string LocalDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LabGpuQueue");
        public static readonly string StateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LabGpuQueue");
        public static bool Demo;
        public static bool ReadOnly()
        {
            if(Demo)return false;
            using(var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\"+Service))
                return key==null;
        }
        public static string TestId
        {
            get
            {
                string id=Environment.GetEnvironmentVariable("GPUQ_TEST_ID");
                return Demo && ValidId(id) ? id : "";
            }
        }
        public static string DemoDir {get {return TestId=="" ? LocalDir:Path.Combine(LocalDir,"test-"+TestId);}}
        public static string Pipe { get { return Demo ? "LabGpuQueue.preview.v1." + Sid + TestId : "LabGpuQueue.v1"; } }
        public static string Now() { return DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture); }
        public static DateTime Date(string s) { return DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime(); }
        public static string Json(object obj) { return new JavaScriptSerializer { MaxJsonLength=MaxJsonChars, RecursionLimit=20 }.Serialize(obj); }
        public static T Parse<T>(string str) { return new JavaScriptSerializer { MaxJsonLength=MaxJsonChars, RecursionLimit=20 }.Deserialize<T>(str); }
        public static string Seal(Spec spec)
        {
            var b = ProtectedData.Protect(Utf8.GetBytes(Json(spec)), null, DataProtectionScope.CurrentUser);
            if (b.Length > MaxPayload*3/4) throw new Problem("too_large","命令或环境变量过长。");
            return Convert.ToBase64String(b);
        }
        public static Spec Open(string payload)
        {
            return Parse<Spec>(Utf8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(payload), null, DataProtectionScope.CurrentUser)));
        }
        public static bool ValidId(string id)
        {
            return id != null && System.Text.RegularExpressions.Regex.IsMatch(id, @"\A[a-f0-9]{16}\z");
        }
        public static string LogPath(string id)
        {
            if (!ValidId(id)) throw new Problem("bad_id","任务编号应为 16 位小写十六进制字符。");
            return Path.Combine(Demo ? DemoDir : LocalDir, Demo ? "preview-logs" : "logs", id+".log");
        }
        public static string Tail(string id, int lines)
        {
            string file = LogPath(id);
            if (!File.Exists(file)) return "";
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite|FileShare.Delete))
            {
                fs.Position = Math.Max(0, fs.Length - 128*1024);
                using (var reader = new StreamReader(fs,Encoding.UTF8))
                {
                    string s = reader.ReadToEnd().TrimEnd('\r','\n');
                    int pos=s.Length;
                    while (lines-- > 0 && pos > 0) { int i=s.LastIndexOf('\n',pos-1); if(i<0) return s; pos=i; }
                    return pos>0 ? s.Substring(pos+1) : s;
                }
            }
        }
        public static bool Elevated()
        {
            using (var id=WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        public static string Clean(string s, int max)
        {
            if (s == null) return "";
            s = System.Text.RegularExpressions.Regex.Replace(s, @"[\p{Cc}\p{Cf}]", " ").Trim();
            return s.Length<=max ? s : s.Substring(0,max);
        }
    }

    internal static class Wire
    {
        // Opening a local named pipe through CreateFile also checks FILE_READ_ATTRIBUTES.
        // Do not use GenericWrite here: that would allow clients to create pipe instances.
        internal const PipeAccessRights ClientAccess=PipeAccessRights.ReadData|PipeAccessRights.WriteData|
            PipeAccessRights.ReadAttributes|PipeAccessRights.ReadPermissions|PipeAccessRights.Synchronize;
        internal static NamedPipeClientStream Client(string name)
        {
            return new NamedPipeClientStream(".",name,ClientAccess,PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification,HandleInheritability.None);
        }
        static byte[] ReadBytes(Stream stream,int size)
        {
            byte[] buf = new byte[size];
            for (int n=0; n<size; )
            {
                int got=stream.Read(buf,n,size-n);
                if (got==0) throw new EndOfStreamException();
                n+=got;
            }
            return buf;
        }
        public static T Read<T>(Stream s)
        {
            int length = BitConverter.ToInt32(ReadBytes(s,4),0);
            if(length<=0 || length>Common.MaxBytes) throw new InvalidDataException("消息长度超限。");
            return Common.Parse<T>(Common.Utf8.GetString(ReadBytes(s,length)));
        }
        public static void Write(Stream s,object data)
        {
            byte[] bytes=Common.Utf8.GetBytes(Common.Json(data));
            if(bytes.Length>Common.MaxBytes) throw new InvalidDataException("消息长度超限。");
            s.Write(BitConverter.GetBytes(bytes.Length),0,4);
            s.Write(bytes,0,bytes.Length);
            s.Flush();
        }
        public static Reply Call(Request request)
        {
            try
            {
                if(request.push!=null || (request.items!=null && Array.Exists(request.items,x=>x!=null && x.push!=null))){
                    AgentTargets.Resolve(request.push);
                    if(request.items!=null)foreach(var row in request.items)if(row!=null)AgentTargets.Resolve(row.push);
                    // An older service must reject this whole submission instead of silently omitting its notifications.
                    if(request.op=="submit" || request.op=="submit-batch" || request.op=="adopt")request.op+="-agent";
                }
                // Identification permits the service to check our SID, but not to act as us.
                using(var pipe=Client(Common.Pipe))
                {
                    pipe.Connect(1600);
                    Native.VerifyServer(pipe);
                    using (var timeout=new System.Threading.Timer(delegate { try { pipe.Dispose(); } catch {} },null,10000,-1))
                    {
                        Write(pipe,request);
                        return Read<Reply>(pipe);
                    }
                }
            }
            catch(Problem ex) {return Reply.Fail(ex.Code,ex.Message);}
            catch(UnauthorizedAccessException)
            {
                return Reply.Fail("unavailable",Common.Demo?"体验队列拒绝了本账号的连接。":
                    "调度服务拒绝了本地连接。若已安装 v1.3.0，请由管理员运行 v1.3.1 或更高版本的 Install.cmd 修复。");
            }
            catch(Exception ex)
            {
                string hint = Common.Demo ? "请先运行 gpuq --demo serve。" : "请管理员检查 LabGpuQueue 服务，或使用 --demo 体验独立队列。";
                return Reply.Fail("unavailable","无法连接调度器。"+hint+" ("+Common.Clean(ex.Message,180)+")");
            }
        }
        public static Reply Query(string op,string id=null) { return Call(new Request { op=op,id=id }); }
    }
}
