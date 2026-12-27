using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.ServiceProcess;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Diagnostics;

namespace LabQueue
{
    internal sealed class Host : IDisposable
    {
        readonly Scheduler queue;
        readonly Options config;
        readonly string dir;
        readonly ManualResetEvent stop=new ManualResetEvent(false);
        readonly object portGate=new object(),logGate=new object();
        readonly HashSet<NamedPipeServerStream> clients=new HashSet<NamedPipeServerStream>();
        NamedPipeServerStream pending;
        Thread listener,dispatcher,monitor,mailer,pusher;
        public Host(ReleaseStore store=null,bool trial=false)
        {
            dir=Common.Demo ? Path.Combine(Common.DemoDir,"preview"):Common.StateDir;
            if(!Common.Demo && !WindowsIdentity.GetCurrent().IsSystem)
                throw new UnauthorizedAccessException("正式调度器必须作为 Windows 服务启动。");
            string cfg=Path.Combine(dir,"config.json");
            config=File.Exists(cfg) ? Common.Parse<Options>(File.ReadAllText(cfg,Common.Utf8)) : new Options();
            queue=new Scheduler(dir,config,store,trial);
            try
            {
                pending=CreatePort();
                listener=Run(Accept); dispatcher=Run(Dispatch); monitor=Run(MonitorGpu); mailer=Run(DeliverMail);pusher=Run(DeliverPushes);
            }
            catch { queue.Dispose(); throw; }
        }
        internal static int Managed()
        {
            var domain=AppDomain.CurrentDomain;
            var root=domain.GetData("root") as string;
            if(String.IsNullOrEmpty(root) || (string)domain.GetData("expected")!=BuildVersion.Value)
                throw new InvalidDataException("服务入口或版本无效。");
            bool trial=true.Equals(domain.GetData("trial"));
            var store=new ReleaseStore(root,Common.Demo?Path.Combine(Common.DemoDir,"preview"):Common.StateDir);
            using(var server=new Host(store,trial)){
                var nextCleanup=DateTime.UtcNow.AddSeconds(15);
                bool healthy=false;
                while(!true.Equals(domain.GetData("stop"))){
                    if(!healthy && (!trial || (server.queue.Healthy && Wire.Query("status").ok))){
                        domain.SetData("healthy",true);healthy=true;
                    }
                    if(trial && true.Equals(domain.GetData("commit"))){
                        server.queue.Activate();trial=false;
                    }
                    if(server.queue.Drained)return 73;
                    if(!trial && DateTime.UtcNow>=nextCleanup){
                        nextCleanup=DateTime.UtcNow.AddMinutes(2);
                        try{store.Clean();}catch(Exception e){server.Error("cleanup",e);}
                    }
                    Thread.Sleep(200);
                }
            }
            return 0;
        }
        static Thread Run(ThreadStart f) {var t=new Thread(f) { IsBackground=true }; t.Start(); return t;}
        void Error(string location,Exception ex)
        {
            try
            {
                lock(logGate)
                {
                    string path=Path.Combine(dir,"service.log");
                    if(File.Exists(path) && new FileInfo(path).Length>1024*1024) File.WriteAllText(path,"");
                    File.AppendAllText(path,Common.Now()+" "+location+" "+ex.GetType().Name+" "+Common.Clean(ex.Message,300)+Environment.NewLine);
                }
            }
            catch {}
        }
        void Dispatch()
        {
            do
            {
                try {queue.Tick();}
                catch(Exception ex) {Error("dispatch",ex);stop.WaitOne(2000);}
            } while(!stop.WaitOne(350));
        }
        void DeliverMail()
        {
            while(!stop.WaitOne(0)){
                try {stop.WaitOne(queue.DeliverOne(SchoolSmtp.Send)?150:1000);}
                catch(Exception ex){Error("mail",ex);stop.WaitOne(3000);}
            }
        }
        void DeliverPushes()
        {
            while(!stop.WaitOne(300)){
                try {queue.StartDelivery();}
                catch(Exception ex){Error("push",new InvalidDataException(ex.GetType().Name));stop.WaitOne(2000);}
            }
        }
        void MonitorGpu()
        {
            using (var counters=new EngineCounters())
            {
                string id=config.gpuUuid;
                do
                {
                    try
                    {
                        var card=Common.Demo?Gpu.Simulation():Gpu.Read(id);
                        if(card.uuid!=null) id=card.uuid;
                        queue.Observe(card,Common.Demo ? null : counters.Collect(card));
                    }
                    catch(Exception ex) {Error("monitor",ex);}
                } while(!stop.WaitOne(3000));
            }
        }
        static NamedPipeServerStream CreatePort()
        {
            return CreatePort(Common.Pipe,new SecurityIdentifier(Common.Sid),!Common.Demo);
        }
        internal static NamedPipeServerStream CreatePort(string name,SecurityIdentifier owner,bool shared)
        {
            var security=new PipeSecurity();
            security.SetAccessRuleProtection(true,false);
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
                PipeAccessRights.FullControl,AccessControlType.Deny));
            security.AddAccessRule(new PipeAccessRule(owner,PipeAccessRights.FullControl,AccessControlType.Allow));
            if(shared)
            {
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid,null),
                    Wire.ClientAccess,AccessControlType.Allow));
            }
            return new NamedPipeServerStream(name,PipeDirection.InOut,64,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,16384,16384,security);
        }
        void Accept()
        {
            while(!stop.WaitOne(0))
            {
                NamedPipeServerStream pipe=null;
                try
                {
                    lock(portGate)
                    {
                        if(stop.WaitOne(0)) return;
                        if(pending==null) pending=CreatePort();
                        pipe=pending;
                    }
                    pipe.WaitForConnection();
                    lock(portGate) {
                        pending=null;
                        if(stop.WaitOne(0)){pipe.Dispose();return;}
                        clients.Add(pipe);
                        if(!ThreadPool.QueueUserWorkItem(Serve,pipe))throw new InvalidOperationException("无法处理连接。");
                    }
                }
                catch(Exception ex)
                {
                    lock(portGate) {pending=null;ClientDone(pipe);}
                    if(pipe!=null) pipe.Dispose();
                    if(!stop.WaitOne(0)) { Error("accept",ex); stop.WaitOne(200); }
                }
            }
        }
        // Called under portGate, including when queuing a connection fails.
        void ClientDone(NamedPipeServerStream pipe)
        {
            if(clients.Remove(pipe) && clients.Count==0)Monitor.PulseAll(portGate);
        }
        void Serve(object instance)
        {
            var pipe=(NamedPipeServerStream)instance;
            try{Respond(pipe);}
            finally{lock(portGate)ClientDone(pipe);}
        }
        void Respond(NamedPipeServerStream pipe)
        {
            using(pipe)
            using(var timeout=new Timer(delegate { try {pipe.Dispose();} catch{} },null,12000,-1))
            {
                try
                {
                    var request=Wire.Read<Request>(pipe);
                    var client=Native.Identify(pipe);
                    var result=queue.Handle(client,request);
                    Wire.Write(pipe,result);
                }
                catch(Exception ex)
                {
                    if(stop.WaitOne(0) || ex is ThreadAbortException)return;
                    // Deserializer exception text may include credentials or private command fields.
                    if(!(ex is EndOfStreamException)) Error("request",new InvalidDataException(ex.GetType().Name));
                    try {Wire.Write(pipe,Reply.Fail("request_error","请求失败，请检查服务日志。"));} catch {}
                }
            }
        }
        public void Dispose()
        {
            stop.Set();
            lock(portGate) { if(pending!=null) pending.Dispose(); }
            queue.Dispose();
            listener.Join(1500); dispatcher.Join(1500); monitor.Join(1500); mailer.Join(1500);pusher.Join(1500);queue.WaitDeliveries();
            // Let in-flight status replies finish before the host unloads this scheduler.
            // A client that connected without sending a complete request must not hold up the switch.
            lock(portGate){
                if(clients.Count!=0)Monitor.Wait(portGate,500);
                foreach(var pipe in clients)pipe.Dispose();
                if(clients.Count!=0)Monitor.Wait(portGate,1000);
            }
        }
    }

    internal sealed class QueueService : ServiceBase
    {
        Host host;
        public QueueService() {ServiceName=Common.Service; CanShutdown=true;}
        protected override void OnStart(string[] args) {host=new Host();}
        protected override void OnStop() {if(host!=null) host.Dispose(); host=null;}
        protected override void OnShutdown() {OnStop();}
    }
}
