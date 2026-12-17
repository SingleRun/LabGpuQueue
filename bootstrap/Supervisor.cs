using System;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using TimeoutException=System.TimeoutException;

namespace LabQueue
{
    // The Windows service stays registered and retains its PID. Only its scheduler AppDomain is
    // replaced. No stop request or process termination is used to drain a live experiment.
    internal sealed class Supervisor : ServiceBase
    {
        readonly ReleaseStore store;
        readonly ManualResetEvent stop=new ManualResetEvent(false);
        readonly ManualResetEvent ready=new ManualResetEvent(false);
        Thread loop;
        Exception failure;
        internal Supervisor(ReleaseStore store)
        {
            this.store=store;ServiceName="LabGpuQueue";CanShutdown=true;
        }
#if UPDATE_TEST
        internal void TestStart()
        {
            loop=new Thread(Run){IsBackground=true};loop.Start();
            if(!ready.WaitOne(15000))throw new TimeoutException("Test service timed out.");
            if(failure!=null)throw failure;
        }
        internal void TestStop()
        {
            stop.Set();
            if(!loop.Join(15000))throw new TimeoutException("Test service did not stop.");
            if(failure!=null)throw failure;
        }
#endif
        protected override void OnStart(string[] args)
        {
            RequestAdditionalTime(45000);
            loop=new Thread(Run){IsBackground=true};loop.Start();
            if(!ready.WaitOne(40000)){stop.Set();throw new TimeoutException("调度器启动超时。");}
            if(failure!=null)throw failure;
        }
        protected override void OnStop()
        {
            stop.Set();
            if(loop!=null){RequestAdditionalTime(30000);loop.Join(25000);}
        }
        protected override void OnShutdown(){OnStop();}
        void Log(Exception e)
        {
            try{File.AppendAllText(Path.Combine(store.Data,"service.log"),DateTime.UtcNow.ToString("o")+" update "+e.GetType().Name+" "+e.Message+Environment.NewLine);}
            catch{}
        }
        void Run()
        {
            try{
                var p=store.Plan();
                if(p!=null && p.phase=="checking")Rollback(p,"上次更新未完成，已恢复原版本和队列。");
                UpdatePlan trial=null;
                while(!stop.WaitOne(0)){
                    var current=store.Current();
                    try{
                        if(!RunScheduler(trial==null?current.service:trial.target,trial))break;
                    }catch(Exception e){
                        if(trial==null || trial.phase!="checking")throw;
                        Log(e);Rollback(trial,"新版启动或健康检查失败，已回滚并恢复原队列。");
                        trial=null;continue;
                    }
                    trial=null;
                    if(stop.WaitOne(0))break;
                    current=store.Current();
                    p=store.Plan();
                    if(p==null || p.phase!="waiting" || p.desktopOnly || p.previous.service!=current.service)
                        throw new InvalidDataException("调度器没有对应的维护请求。");
                    try{
                        var manifest=store.VerifyFolder(p.target);
                        ReleaseStore.CheckTarget(current,manifest,false);
                        store.Snapshot();
                        p.phase="checking";store.Save(p);
                    }catch(Exception e){
                        Log(e);store.Finish(p,"failed","校验或备份失败，继续使用原版本。请检查服务日志。");continue;
                    }
                    trial=p;
                }
            }catch(Exception e){
                Log(e);failure=e;
                if(ready.WaitOne(0) && !stop.WaitOne(0))Environment.Exit(1); // SCM recovery
            }finally{ready.Set();}
        }
        void Rollback(UpdatePlan p,string reason)
        {
            store.Restore(p);store.Finish(p,"rolled_back",reason);
        }
        bool RunScheduler(string version,UpdatePlan trial)
        {
            string dir=store.Folder(version);
            var domain=AppDomain.CreateDomain("LabGpuQueue-"+version,null,new AppDomainSetup{ApplicationBase=dir});
            try{
                domain.SetData("root",store.Root);
                domain.SetData("trial",trial!=null);
                domain.SetData("expected",version);
                int result=-1;
                Exception error=null;
                var t=new Thread(()=>{
                    try{
#if UPDATE_TEST
                        result=domain.ExecuteAssembly(Path.Combine(dir,"gpuq.exe"),new[]{"--demo","__host"});
#else
                        result=domain.ExecuteAssembly(Path.Combine(dir,"gpuq.exe"),new[]{"__host"});
#endif
                    }
                    catch(Exception e){error=e;}
                }){IsBackground=true};
                t.Start();
                var clock=Stopwatch.StartNew();
                bool active=false,closing=false;
                while(!t.Join(150)){
                    if(stop.WaitOne(0)){
                        if(!closing){closing=true;domain.SetData("stop",true);clock.Restart();}
                        if(clock.Elapsed.TotalSeconds>20)throw new TimeoutException("调度器未能及时退出。");
                        continue;
                    }
                    if(active)continue;
                    if(clock.Elapsed.TotalSeconds>25)throw new TimeoutException("新版健康检查超时。");
                    if(!true.Equals(domain.GetData("healthy")))continue;
                    if(trial!=null){
                        store.CheckSnapshot();
                        store.Commit(trial);
                        domain.SetData("commit",true);
                    }
                    active=true;ready.Set();
                }
                if(stop.WaitOne(0))return false;
                if(error!=null)throw error;
                if(result!=73)throw new InvalidOperationException("调度器退出，返回码 "+result);
                return true;
            }finally{AppDomain.Unload(domain);}
        }
    }
}
