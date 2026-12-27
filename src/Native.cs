using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LabQueue
{
    internal sealed class Caller
    {
        public string Sid, Name;
        public int Session, Pid;
        public bool Admin;
    }

    internal static class Native
    {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out int session);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode, SetLastError=true)]
        static extern IntPtr OpenSCManager(string machine,string db,int access);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode, SetLastError=true)]
        static extern IntPtr OpenService(IntPtr manager,string name,int access);
        [DllImport("advapi32.dll", SetLastError=true)]
        static extern bool QueryServiceStatusEx(IntPtr service,int what,[Out] int[] status,int len,out int needed);
        [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr handle);
        [DllImport("kernel32.dll",SetLastError=true)] internal static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",SetLastError=true)] internal static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
        [DllImport("advapi32.dll",SetLastError=true)] static extern bool OpenProcessToken(IntPtr process,int access,out IntPtr token);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool QueryFullProcessImageName(IntPtr process,int flags,StringBuilder path,ref int size);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern IntPtr CommandLineToArgvW(string cmd, out int count);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);
        [DllImport("user32.dll")] internal static extern bool SetProcessDPIAware();

        public static string[] Split(string command)
        {
            if (String.IsNullOrWhiteSpace(command)) throw new Problem("invalid","请填写实验命令。");
            int count;
            var mem=CommandLineToArgvW("arg0 "+command.Trim(),out count);
            if(mem==IntPtr.Zero) throw new Win32Exception();
            try
            {
                var parts=new string[count-1];
                for(int i=1;i<count;i++) parts[i-1]=Marshal.PtrToStringUni(Marshal.ReadIntPtr(mem,i*IntPtr.Size));
                return parts;
            }
            finally { LocalFree(mem); }
        }

        public static string Quote(string arg)
        {
            var b=new StringBuilder("\"");
            int slashes=0;
            foreach(char ch in arg)
            {
                if(ch=='\\') { slashes++; continue; }
                if(ch=='"') b.Append('\\',2*slashes+1);
                else b.Append('\\',slashes);
                b.Append(ch); slashes=0;
            }
            return b.Append('\\',2*slashes).Append('"').ToString();
        }

        public static Caller Identify(NamedPipeServerStream pipe)
        {
            var c = new Caller();
            if(!GetNamedPipeClientSessionId(pipe.SafePipeHandle,out c.Session) ||
               !GetNamedPipeClientProcessId(pipe.SafePipeHandle,out c.Pid)) throw new Win32Exception();
            pipe.RunAsClient(delegate {
                using (var identity=WindowsIdentity.GetCurrent(true))
                {
                    if(identity==null || identity.IsAnonymous || identity.User==null) throw new UnauthorizedAccessException();
                    c.Sid=identity.User.Value;
                    try { c.Name=identity.Name; } catch {c.Name=c.Sid;}
                    c.Admin=new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                }
            });
            if(Common.Demo)
            {
                if(c.Sid!=Common.Sid) throw new UnauthorizedAccessException();
                c.Admin=true;
            }
            return c;
        }

        // A local account must not be able to impersonate the scheduler by binding its pipe first.
        public static void VerifyServer(NamedPipeClientStream pipe)
        {
            if (Common.Demo)
            {
                var owner=(SecurityIdentifier)pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
                if(owner.Value==Common.Sid || owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return;
                throw new Problem("untrusted","体验队列的身份验证失败。");
            }
            int pid,needed;
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid)) throw new Win32Exception();
            var scm=OpenSCManager(null,null,1);
            if(scm==IntPtr.Zero) throw new Win32Exception();
            try
            {
                var service=OpenService(scm,Common.Service,4);
                if(service==IntPtr.Zero) throw new Win32Exception();
                try
                {
                    var state=new int[9];
                    if(!QueryServiceStatusEx(service,0,state,36,out needed) || state[7]!=pid || pid<=0)
                        throw new Problem("untrusted","管道服务与已注册的 Windows 服务不符。");
                }
                finally { CloseServiceHandle(service); }
            }
            finally { CloseServiceHandle(scm); }
        }
        [DllImport("wtsapi32.dll",CharSet=CharSet.Unicode)]
        static extern bool WTSQuerySessionInformation(IntPtr server,int session,int info,out IntPtr result,out int bytes);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr ptr);
        static string SessionData(int session,int key)
        {
            IntPtr mem; int n;
            if(!WTSQuerySessionInformation(IntPtr.Zero,session,key,out mem,out n)) return "";
            try { return Marshal.PtrToStringUni(mem) ?? ""; }
            finally { WTSFreeMemory(mem); }
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetProcessTimes(IntPtr process,out long created,out long exited,out long kernel,out long user);
        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters
        {
            public ulong reads,writes,other,readBytes,writeBytes,otherBytes;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetProcessIoCounters(IntPtr process,out IoCounters counters);
        internal static bool ReadWork(IntPtr handle,out long cpu,out long bytes)
        {
            long created,exited,kernel,user;
            IoCounters io;
            cpu=bytes=0;
            if(!GetProcessTimes(handle,out created,out exited,out kernel,out user) ||
               !GetProcessIoCounters(handle,out io))return false;
            cpu=kernel+user;
            bytes=(long)(io.readBytes+io.writeBytes);
            return cpu>=0 && bytes>=0;
        }
        static string Instance(IntPtr handle)
        {
            long created,exited,kernel,user;
            return GetProcessTimes(handle,out created,out exited,out kernel,out user)?created.ToString("x16"):null;
        }

        // A sample is only a hint. Pin a live process and check its token and creation time
        // on that same handle. No terminate, suspend, or write access is requested.
        public static ProcessWatch Watch(int pid,string sid,string instance)
        {
            if(pid<=0 || String.IsNullOrEmpty(instance) || String.IsNullOrEmpty(sid)) return null;
            var h=OpenProcess(0x00101000,false,pid); // SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION
            if(h==IntPtr.Zero) return null;
            try
            {
                IntPtr token;
                if(Instance(h)!=instance || !OpenProcessToken(h,8,out token)) return null;
                try
                {
                    using(var identity=new WindowsIdentity(token))
                        if(identity.User==null || identity.User.Value!=sid) return null;
                }
                finally {CloseHandle(token);}
                var watch=new ProcessWatch(h);
                if(!watch.Alive) return null;
                h=IntPtr.Zero;
                return watch;
            }
            catch {return null;}
            finally {if(h!=IntPtr.Zero) CloseHandle(h);}
        }
        public static Outside DescribeProcess(int pid,string path)
        {
            var item=new Outside { pid=pid, user="未知账号", program="未知程序" };
            try { if(!String.IsNullOrWhiteSpace(path) && !path.StartsWith("[")) item.program=Path.GetFileName(path); } catch {}
            try
            {
                using (var p=Process.GetProcessById(pid))
                {
                    item.sessionId=p.SessionId;
                    if(item.program=="未知程序") item.program=p.ProcessName+".exe";
                }
                string account=SessionData(item.sessionId,5);
                if(account!="")
                {
                    string domain=SessionData(item.sessionId,7);
                    item.user=domain=="" ? account : domain+@"\"+account;
                    item.attribution="session";
                }
            }
            catch {}
            var h=OpenProcess(0x1000,false,pid);
            if(h==IntPtr.Zero) return item;
            try
            {
                int len=1024;
                var buf=new StringBuilder(len);
                if(QueryFullProcessImageName(h,0,buf,ref len)) item.program=Path.GetFileName(buf.ToString());
                IntPtr token;
                if(OpenProcessToken(h,8,out token))
                {
                    try
                    {
                        using(var id=new WindowsIdentity(token))
                        {
                            item.instance=Instance(h);
                            item.ownerSid=id.User.Value;
                            item.user=item.ownerSid;
                            item.attribution="token";
                            item.user=id.Name;
                        }
                    }
                    finally { CloseHandle(token); }
                }
            }
            catch {}
            finally { CloseHandle(h); }
            item.program=Common.Clean(item.program,100);
            return item;
        }
    }

    internal sealed class ProcessWatch : IDisposable
    {
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle,uint millis);
        IntPtr handle;
        public ProcessWatch(IntPtr value) {handle=value;}
        public bool Alive {get {return handle!=IntPtr.Zero && WaitForSingleObject(handle,0)==258;}}
        public bool ReadWork(out long cpu,out long bytes){return Native.ReadWork(handle,out cpu,out bytes);}
        public void Dispose() {if(handle!=IntPtr.Zero) {Native.CloseHandle(handle);handle=IntPtr.Zero;}}
    }

    // Only installed GPU, notification and console helpers are started by the service. No paths or arguments from
    // the experiment cross this boundary. The worker decrypts its job as the submitting user.
    internal sealed class Experiment : IDisposable
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct Startup
        {
            public int size;
            public string reserved,desktop,title;
            public int x,y,xSize,ySize,xChars,yChars,fill,flags;
            public short show,reservedCount;
            public IntPtr reservedPtr, input,output,error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo { public IntPtr process,thread; public int pid,tid; }
        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long perProcess,perJob;
            public uint flags;
            public UIntPtr minWorkingSet,maxWorkingSet;
            public uint activeLimit;
            public UIntPtr affinity;
            public uint priority,scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct JobLimits
        {
            public BasicLimits basic;
            public ulong readOps,writeOps,otherOps,readBytes,writeBytes,otherBytes;
            public UIntPtr processMemory,jobMemory,peakProcessMemory,peakJobMemory;
        }
        [DllImport("wtsapi32.dll",SetLastError=true)]
        static extern bool WTSQueryUserToken(int session,out IntPtr token);
        [DllImport("userenv.dll",SetLastError=true)]
        static extern bool CreateEnvironmentBlock(out IntPtr env,IntPtr token,bool inherit);
        [DllImport("userenv.dll")] static extern bool DestroyEnvironmentBlock(IntPtr env);
        [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes,string name);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetInformationJobObject(IntPtr job,int info,ref JobLimits value,int size);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
        [DllImport("advapi32.dll",SetLastError=true)]
        static extern bool GetTokenInformation(IntPtr token,int info,out IntPtr linked,int size,out int returned);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateJobObject(IntPtr handle,uint exitCode);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool QueryInformationJobObject(IntPtr job,int info,[Out] byte[] buffer,int length,IntPtr ret);
        [DllImport("kernel32.dll",SetLastError=true)] static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateProcess(IntPtr process,uint code);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetExitCodeProcess(IntPtr handle,out int exitCode);
        [DllImport("kernel32.dll",SetLastError=true)] static extern uint WaitForSingleObject(IntPtr handle,uint millis);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateProcess(string app,StringBuilder args,IntPtr pa,IntPtr ta,bool inherit,uint flags,
                                         IntPtr env,string cwd,ref Startup startup,out ProcessInfo result);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateProcessAsUser(IntPtr token,string app,StringBuilder args,IntPtr pa,IntPtr ta,bool inherit,
                                               uint flags,IntPtr env,string cwd,ref Startup startup,out ProcessInfo result);

        IntPtr job,process;
        public int Pid;
        public int? TerminalPid;
        public bool Exited { get { return WaitForSingleObject(process,0)==0; } }
        public int ExitCode { get { int code; if(!GetExitCodeProcess(process,out code)) throw new Win32Exception(); return code; } }
        public System.Collections.Generic.HashSet<int> Members()
        {
            var members=new System.Collections.Generic.HashSet<int>();
            if(job==IntPtr.Zero)return members;
            // Query the job directly, even when a child process restricts access to its handle.
            for(int slots=64;slots<=65536;slots*=2)
            {
                var buffer=new byte[8+slots*IntPtr.Size];
                bool ok=QueryInformationJobObject(job,3,buffer,buffer.Length,IntPtr.Zero);
                if(!ok && Marshal.GetLastWin32Error()!=234) break;
                int count=Math.Min(slots,BitConverter.ToInt32(buffer,4));
                for(int i=0;i<count;i++)
                    members.Add(BitConverter.ToInt32(buffer,8+i*IntPtr.Size));
                if(ok) break;
            }
            return members;
        }
        public bool Contains(int pid){return Members().Contains(pid);}
        public static Experiment Start(Record r)
        {
            if(!Common.ValidId(r.id)) throw new InvalidDataException();
            var instance=new Experiment();
            try { instance.Launch(r); return instance; }
            catch { instance.Dispose(); throw; }
        }
        [StructLayout(LayoutKind.Sequential)]
        struct SessionEntry {public int id;public IntPtr name;public int state;}
        [DllImport("wtsapi32.dll",SetLastError=true)]
        static extern bool WTSEnumerateSessions(IntPtr server,int reserved,int version,out IntPtr items,out int count);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr items);
        static int LoginSession(string sid,int preferred)
        {
            // A user logging back in can receive a new session number. Never
            // trust the session ID alone, including one reused after a reboot.
            IntPtr items;int count;
            if(Common.Demo)return preferred;
            if(!WTSEnumerateSessions(IntPtr.Zero,0,1,out items,out count))return -1;
            int fallback=-1;
            try{
                int size=Marshal.SizeOf(typeof(SessionEntry));
                for(int i=0;i<count;i++){
                    var row=(SessionEntry)Marshal.PtrToStructure(IntPtr.Add(items,size*i),typeof(SessionEntry));
                    IntPtr token;
                    if(row.id<=0 || !WTSQueryUserToken(row.id,out token))continue;
                    try{
                        using(var u=new WindowsIdentity(token)){
                            if(u.User==null || u.User.Value!=sid)continue;
                            if(row.id==preferred)return row.id;
                            if(fallback<0 || row.state==0)fallback=row.id;
                        }
                    }finally{Native.CloseHandle(token);}
                }
                return fallback;
            }finally{WTSFreeMemory(items);}
        }
        internal static Experiment StartPush(string sid,int session,string id,string key)
        {
            if(!Common.ValidId(id) || !Common.ValidId(key) || Common.Demo)throw new InvalidDataException();
            var instance=new Experiment();
            try{
                instance.Launch(new Record{id=id,sid=sid,session=LoginSession(sid,session),showTerminal=false},key);
                return instance;
            }catch{instance.Dispose();throw;}
        }
        void Launch(Record r,string pushKey=null)
        {
            IntPtr token=IntPtr.Zero,env=IntPtr.Zero;
            var p=new ProcessInfo();
            try
            {
                var start=new Startup { size=Marshal.SizeOf(typeof(Startup)) };
                var args=new StringBuilder(Native.Quote(Common.Exe)+(Common.Demo?" --demo":"")+
                    (pushKey==null?" worker "+r.id:" push-worker "+r.id+" "+pushKey));
                if(!Common.Demo)
                {
                    if(r.session<=0 || !WTSQueryUserToken(r.session,out token))
                        throw new Problem("session","提交时的 Windows 会话已注销或无法访问，请登录后重新提交。");
                    using(var original=new WindowsIdentity(token))
                    {
                        if(original.User.Value!=r.sid || original.IsSystem || original.IsAnonymous)
                            throw new Problem("session","提交者的 Windows 会话已变更，请重新提交。");
                        if(new WindowsPrincipal(original).IsInRole(WindowsBuiltInRole.Administrator))
                        {
                            IntPtr linked; int bytes;
                            if(!GetTokenInformation(token,19,out linked,IntPtr.Size,out bytes))
                                throw new Problem("elevation","缺少普通用户令牌，请使用普通用户会话提交。");
                            Native.CloseHandle(token);token=linked;
                        }
                    }
                    using(var identity=new WindowsIdentity(token))
                    {
                        if(identity.User.Value!=r.sid || identity.IsSystem || identity.IsAnonymous)
                            throw new Problem("session","提交者的 Windows 会话已变更，请重新提交。");
                        if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                            throw new Problem("elevation","此会话仅提供提升的令牌，请使用普通用户会话提交。");
                    }
                    if(!CreateEnvironmentBlock(out env,token,false)) throw new Win32Exception();
                    start.desktop=@"winsta0\default";
                }
                else if(r.sid!=Common.Sid) throw new UnauthorizedAccessException();

                job=CreateJobObject(IntPtr.Zero,null);
                if(job==IntPtr.Zero) throw new Win32Exception();
                var limits=new JobLimits();
                limits.basic.flags=0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if(!SetInformationJobObject(job,9,ref limits,Marshal.SizeOf(typeof(JobLimits)))) throw new Win32Exception();
                const uint flags=0x08000000|0x400|0x04; // no window, Unicode, suspended
                bool ok=Common.Demo
                    ? CreateProcess(Common.Exe,args,IntPtr.Zero,IntPtr.Zero,false,flags,env,Common.AppDir,ref start,out p)
                    : CreateProcessAsUser(token,Common.Exe,args,IntPtr.Zero,IntPtr.Zero,false,flags,env,Common.AppDir,ref start,out p);
                if(!ok) throw new Win32Exception();
                process=p.process; Pid=p.pid;
                if(!AssignProcessToJobObject(job,process))
                {
                    var error=new Win32Exception();
                    TerminateProcess(process,125);
                    throw error;
                }

                if(r.showTerminal)
                {
                    // The reader is a sibling outside the experiment job. Closing its console
                    // cannot signal the worker, and waiting for a key never holds the GPU.
                    var view=new ProcessInfo();
                    var viewer=new Startup { size=Marshal.SizeOf(typeof(Startup)), desktop=start.desktop,
                        title=Common.ProductName+" · 实验输出 · "+r.id, flags=1, show=5 };
                    if(Common.TestId!="" && Environment.GetEnvironmentVariable("GPUQ_TEST_SHOW_CONSOLE")!="1") viewer.show=0;
                    var viewArgs=new StringBuilder(Native.Quote(Common.Exe)+(Common.Demo?" --demo":"")+" terminal "+r.id);
                    const uint consoleFlags=0x10|0x400; // CREATE_NEW_CONSOLE | CREATE_UNICODE_ENVIRONMENT
                    ok=Common.Demo
                        ? CreateProcess(Common.Exe,viewArgs,IntPtr.Zero,IntPtr.Zero,false,consoleFlags,env,Common.AppDir,ref viewer,out view)
                        : CreateProcessAsUser(token,Common.Exe,viewArgs,IntPtr.Zero,IntPtr.Zero,false,consoleFlags,env,Common.AppDir,ref viewer,out view);
                    if(!ok) throw new Win32Exception();
                    TerminalPid=view.pid;
                    Native.CloseHandle(view.thread); Native.CloseHandle(view.process);
                }
                if(ResumeThread(p.thread)==0xffffffff) throw new Win32Exception();
            }
            finally
            {
                if(p.thread!=IntPtr.Zero) Native.CloseHandle(p.thread);
                if(token!=IntPtr.Zero) Native.CloseHandle(token);
                if(env!=IntPtr.Zero) DestroyEnvironmentBlock(env);
            }
        }
        public void Dispose()
        {
            if(job!=IntPtr.Zero)
            {
                TerminateJobObject(job,125);
                // Wait briefly for the entire tree, including children that outlived the worker.
                var data = new byte[48];
                for(int i=0;i<100;i++)
                {
                    if(!QueryInformationJobObject(job,1,data,data.Length,IntPtr.Zero) || BitConverter.ToUInt32(data,40)==0) break;
                    System.Threading.Thread.Sleep(20);
                }
                Native.CloseHandle(job); job=IntPtr.Zero;
            }
            if(process!=IntPtr.Zero) { Native.CloseHandle(process); process=IntPtr.Zero; }
        }
    }
}
