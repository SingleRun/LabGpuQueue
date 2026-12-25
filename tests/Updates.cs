using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

namespace LabQueue
{
    internal static partial class Tests
    {
        static void Reject(Action run,string why)
        {
            try{run();}catch(InvalidDataException){Check(true,why);return;}
            throw new Exception("Expected rejection: "+why);
        }
        static void ZipEntry(ZipArchive zip,string name,byte[] bytes)
        {
            using(var s=zip.CreateEntry(name).Open())s.Write(bytes,0,bytes.Length);
        }
        static string Fixture(ReleaseStore store,RSACryptoServiceProvider key,string exe,string kind)
        {
            string v=AssemblyName.GetAssemblyName(exe).Version.ToString(3);
            string path=Path.Combine(store.Root,v+"-"+kind+".zip");
            var m=new ReleaseManifest{version=v,product=Common.ProductName,format=1,protocol=1,desktopCompatible=true,
                notes="测试版本 "+v,files=new Dictionary<string,string>()};
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Create)){
                foreach(var file in ReleaseStore.Payload){
                    bool doc=file.EndsWith(".md");
                    string source=doc?file:file.EndsWith(".exe")?exe:Path.Combine("dist",file);
                    var bytes=File.ReadAllBytes(source);
                    m.files[file]=ReleaseStore.Hash(bytes);
                    if(kind=="tamper" && file=="gpuq.exe")bytes[0]++;
                    ZipEntry(zip,doc?file:"dist/"+file,bytes);
                }
                if(kind=="escape")ZipEntry(zip,"../outside.exe",new byte[]{1});
                if(kind=="duplicate")ZipEntry(zip,"DIST/GPUQ.EXE",new byte[]{2});
                var json=Common.Utf8.GetBytes(Common.Json(m));
                var sig=key.SignData(json,"SHA256");
                if(kind=="invalid")sig[0]^=1;
                ZipEntry(zip,"dist/release.json",json);
                ZipEntry(zip,"dist/release.sig",sig);
            }
            return path;
        }
        static Reply Until(Func<Reply,bool> accept,string name)
        {
            var sw=Stopwatch.StartNew();Reply r;
            do{
                r=Wire.Query("status");
                if(r.ok && accept(r)){Check(true,name);return r;}
                Thread.Sleep(150);
            }while(sw.Elapsed.TotalSeconds<16);
            throw new Exception(name+" timeout: "+Common.Json(r));
        }
        static Process OpenAgent(string root,string expected)
        {
            var p=Process.Start(new ProcessStartInfo(Path.Combine(root,"gpuq.exe"),"--demo mcp"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
                StandardOutputEncoding=Common.Utf8});
            p.StandardInput.WriteLine(Common.Json(new{jsonrpc="2.0",id=1,method="initialize",
                @params=new{protocolVersion="2025-11-25",capabilities=new object(),clientInfo=new{name="test",version="1"}}}));
            string init=p.StandardOutput.ReadLine();
            Check(init!=null && init.Contains("\"version\":\""+expected+"\""),"stable MCP launches v"+expected+" and preserves stdio");
            p.StandardInput.WriteLine(Common.Json(new{jsonrpc="2.0",method="notifications/initialized"}));
            return p;
        }
        static void CloseAgent(Process p)
        {
            p.StandardInput.Close();
            Check(p.WaitForExit(5000) && p.ExitCode==0,"MCP session exits cleanly after reconnect");
        }
        static void UpdateTests(string temp)
        {
            var previous=Environment.GetEnvironmentVariable("GPUQ_TEST_ID");
            Environment.SetEnvironmentVariable("GPUQ_TEST_ID",Guid.NewGuid().ToString("N").Substring(0,16));
            Common.Demo=true;
            var root=Path.Combine(temp,"multi user 主机");
            var dir=Path.Combine(Common.DemoDir,"preview");
            var store=new ReleaseStore(root,dir);
            string version=BuildVersion.Value;
            string initial=store.Folder(version);
            Directory.CreateDirectory(initial);Directory.CreateDirectory(dir);
            var baseline=new Versions{service=version,desktop=version};
            ReleaseStore.Write(store.Pointer,baseline);
            string nextExe=Path.Combine(Common.AppDir,"next.exe"),badExe=Path.Combine(Common.AppDir,"broken.exe");
            File.Copy("dist/gpuq.exe",Path.Combine(initial,"gpuq.exe"));
            File.Copy("dist/QueueHost.exe",Path.Combine(root,"gpuq.exe"));
            var admin=User("admin");admin.Admin=true;admin.Pid=11;
            var alice=User("alice");alice.Pid=2;var bob=User("bob",2);bob.Pid=3;var carol=User("carol",3);carol.Sid=Common.Sid;
            try{
                using(var key=new RSACryptoServiceProvider(2048,new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey})){
                    key.PersistKeyInCsp=false;
                    File.WriteAllText(Path.Combine(root,"publisher.xml"),key.ToXmlString(false));
                    string digest;
                    foreach(var kind in new[]{"tamper","invalid","duplicate","escape"}){
                        string zip=Fixture(store,key,nextExe,kind);
                        Reject(()=>store.Inspect(zip,true,out digest),"reject "+kind+" release before activation");
                    }
                    Reject(()=>store.Folder("1.3.0\\.."),"reject invalid version paths");
                    Reject(()=>ReleaseStore.CheckTarget(baseline,new ReleaseManifest{version=version},false),"block same or older release");
                    string valid=Fixture(store,key,nextExe,"valid");
                    var manifest=store.Inspect(valid,false,out digest);
                    string next=manifest.version;
                    Check(!Directory.Exists(store.Folder(next)),"preview verifies every signed payload without staging");
                    Reject(()=>store.Inspect(valid,true,out digest,"changed"),"reject replacing the previewed package");
                    store.Inspect(valid,true,out digest);
                    Check(store.VerifyFolder(next).version==next,"stage and reverify a signed release in a versioned directory");
                    Reject(()=>ReleaseStore.CheckTarget(baseline,new ReleaseManifest{version=next},true),"desktop-only updates require explicit compatibility");
                    var publish=new Request{op="update-publish",target=next};
                    using(var q=new Scheduler(dir,new Options(),store)){
                        q.Observe(Gpu.Simulation());
                        var readHistory=new Request{op="status",includeReleases=true,client="mcp",clientVersion=version};
                        var archive=q.Handle(alice,readHistory).update;
                        Check(archive.history.Length>=2 && archive.history[0].version==version && archive.history.All(x=>!String.IsNullOrWhiteSpace(x.notes))
                            && archive.history.Select(x=>new Version(x.version)).SequenceEqual(archive.history.Select(x=>new Version(x.version)).Distinct().OrderByDescending(x=>x)),
                            "signed catalog has the current release and distinct history in numeric version order");
                        Check(archive.clients==null && Op(q,alice,"status").update.history==null,"release history is opt-in and never grants the client inventory");
                        Check(q.Handle(alice,publish).code=="denied" && Op(q,alice,"update-cancel").code=="denied","ordinary users cannot publish or withdraw");
                        var ping=new Request{op="status",clientVersion=version,client="tray",updateDetails=true};
                        Check(q.Handle(alice,ping).update.clients==null,"hide client inventory from ordinary users");
                        ping.client="mcp";q.Handle(bob,ping);
                        ping.client="desktop";
                        Check(q.Handle(admin,ping).update.clients.Length==3,"presence is scoped by authenticated session and PID");
                        publish.due="2020-01-01T00:00:00.000Z";
                        Check(q.Handle(admin,publish).code=="invalid","past schedule rejected");
                        publish.due=DateTime.UtcNow.AddMinutes(30).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
                        Check(q.Handle(admin,publish).ok && Op(q,alice,"status").block==null,"future publication leaves dispatch enabled");
                        var scheduled=q.Handle(alice,readHistory).update;
                        Check(!String.IsNullOrEmpty(scheduled.noticeId) && scheduled.notes==manifest.notes && scheduled.due==publish.due &&
                            scheduled.history.All(x=>x.version!=next),"a planned release exposes signed notes without entering history");
                        Check(q.Handle(admin,publish).code=="busy","serialize concurrent publication plans");
                        var first=q.Handle(alice,new Request{op="submit",name="manual",kind="manual"}).task;
                        q.Tick();
                        Check(q.Running.status=="ready","scheduled update still allows a manual reservation");
                        Check(q.Handle(admin,new Request{op="update-cancel",target=next}).ok && store.Plan().phase=="cancelled","administrator can withdraw a schedule");
                        Check(q.Handle(alice,readHistory).update.history.All(x=>x.version!=next),"withdrawn releases stay out of history");
                        publish.due=null;publish.desktopOnly=true;
                        Check(q.Handle(admin,publish).ok,"publish compatible desktop update");
                        Check(q.Handle(alice,readHistory).update.noticeId!=scheduled.noticeId,"republishing a withdrawn version gets a fresh reminder");
                        q.Tick();
                        Check(store.Current().desktop==next && store.Current().service==version && q.Running.id==first.id && !q.Drained,
                            "desktop-only pointer change keeps the active reservation and service");
                        Check(q.Handle(alice,ping).update.restart,"stale desktop receives restart signal");
                        Check(q.Handle(alice,readHistory).update.history.Single(x=>x.version==next).notes==manifest.notes,
                            "a desktop-only update becomes visible to agents without changing the scheduler");
                        publish.desktopOnly=false;
                        Check(q.Handle(admin,publish).ok,"promote the same desktop version to a full update");
                        q.Tick();
                        var held=Op(q,alice,"status");
                        Check(!q.Drained && q.Running.status=="ready" && held.block!=null && held.update.waitingForIdle,
                            "a reserved slot keeps the scheduler active and identifies the update dispatch block");
                        Check(Op(q,alice,"start",first.id).ok,"an existing reservation may start after publication");
                        q.Tick();
                        Check(!q.Drained && q.Running.status=="running","manual work survives a full update request");
                        var second=q.Handle(bob,new Request{op="submit",kind="manual",name="second"}).task;
                        var third=q.Handle(carol,new Request{op="submit",kind="manual",name="held"}).task;
                        Op(q,carol,"hold",third.id);Op(q,admin,"pause");Op(q,alice,"finish",first.id);
                        q.Tick();
                        Check(q.Drained && q.Running==null && q.Waiting().Single().id==second.id,"full update drains before the next task");
                        Check(q.Handle(alice,Add("late")).code=="maintenance" && Op(q,admin,"resume").code=="maintenance","freeze mutations after draining");
                    }
                    // Restore the fixture's old version and start the actual host in an isolated preview session.
                    store.Finish(store.Plan(),"cancelled","test");ReleaseStore.Write(store.Pointer,baseline);
                    using(var host=new Supervisor(store)){
                        host.TestStart();
                        try{
                            var state=Until(r=>r.gpu!=null,"stable service host runs the versioned scheduler");
                            var wait=state.tasks.First(j=>j.status=="queued");
                            var held=state.tasks.First(j=>j.status=="held");
                            using(var agent=OpenAgent(root,version)){
                                using(var pending=Wire.Client(Common.Pipe)){
                                    pending.Connect(1600);
                                    pending.WriteByte(1); // Leave an incomplete header open during the switch.
                                    Check(Wire.Call(publish).ok,"publish verified full update over the named pipe");
                                    state=Until(r=>r.update.service==next && r.update.phase=="completed" && r.block=="管理员已暂停派发","healthy scheduler commits the new version");
                                    bool disconnected=false;
                                    try{disconnected=pending.ReadByte()==-1;}catch(IOException){disconnected=true;}
                                    Check(disconnected,"update drains active replies and closes an incomplete request before unloading");
                                }
                                agent.StandardInput.WriteLine(Common.Json(new{jsonrpc="2.0",id=2,method="tools/call",@params=new{name="gpu_status",arguments=new object()}}));
                                var old=agent.StandardOutput.ReadLine();
                                Check(old.Contains("\"restart\":true") && old.Contains(wait.id) && old.Contains("\"service\":\""+next+"\""),
                                    "an existing MCP session sees the same queue and a reconnect hint after the swap");
                                CloseAgent(agent);
                            }
                            using(var newer=OpenAgent(root,next))CloseAgent(newer);
                            Check(state.paused && state.tasks[0].id==wait.id && state.tasks[1].id==held.id && state.tasks[1].status=="held",
                                "preserve order, IDs, held jobs and prior administrator pause");
                            using(var p=Process.Start(new ProcessStartInfo(Path.Combine(root,"gpuq.exe"),"--demo updates --json")
                                {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Common.Utf8})){
                                var cli=Common.Parse<Reply>(p.StandardOutput.ReadToEnd());p.WaitForExit();
                                Check(p.ExitCode==0 && cli.update.client==next && cli.update.service==next,"stable CLI selects the committed version");
                            }
                            Check(Wire.Query("cancel",wait.id).ok && Wire.Query("cancel",held.id).ok,"remove only fixture jobs");
                            var broken=store.Inspect(Fixture(store,key,badExe,"test"),true,out digest);
                            var command=Submitter.Submit("CPU only",temp,new[]{Path.Combine(Environment.SystemDirectory,"ping.exe"),"-n","4","127.0.0.1"},1,new List<string>());
                            Check(command.ok && Wire.Query("resume").ok,"launch isolated CPU experiment before the failure test");
                            Until(r=>r.tasks.Any(j=>j.id==command.task.id && j.status=="running"),"real worker is running at publication time");
                            var other=Wire.Call(new Request{op="submit",kind="manual",name="after rollback"}).task;
                            Check(Wire.Call(new Request{op="update-publish",target=broken.version}).ok,"publish a signed fixture that fails its startup check");
                            state=Until(r=>r.update.phase=="waiting" && r.tasks.Any(j=>j.id==command.task.id && j.status=="running"),
                                "running CPU experiment stays alive while the update waits");
                            Check(!File.Exists(Path.Combine(dir,"bad-start.marker")),"new scheduler never starts before the worker exits");
                            state=Until(r=>r.update.phase=="rolled_back" && r.tasks.Any(j=>j.id==other.id && j.status=="ready"),
                                "after a failed start, roll back and dispatch the next queued job");
                            Check(File.Exists(Path.Combine(dir,"bad-start.marker")) && state.tasks.Any(j=>j.id==command.task.id && j.status=="succeeded") &&
                                state.update.service==next && store.Current().desktop==next && !state.paused,
                                "recover queue contents overwritten by a failed version without losing the successful experiment");
                            var released=Wire.Call(new Request{op="status",includeReleases=true}).update.history;
                            Check(released[0].version==next && released[0].notes==manifest.notes && released.All(x=>x.version!=broken.version),
                                "rollback preserves the last published release and hides the failed trial");
                            Wire.Query("finish",other.id);
                        }finally{host.TestStop();}
                    }
                    using(var lease=File.Open(Path.Combine(initial,"gpuq.exe"),FileMode.Open,FileAccess.Read,FileShare.Read)){
                        store.Clean();
                        Check(Directory.Exists(initial),"active MCP, terminal or client file lease defers cleanup");
                    }
                    store.Clean();
                    Check(!Directory.Exists(initial) && Directory.Exists(store.Folder(next)),"retire the old version after the last client exits");
                    store.Snapshot();var prior=store.Current();
                    File.WriteAllText(Path.Combine(dir,"config.json"),"changed");
                    Reject(()=>store.CheckSnapshot(),"trial cannot silently modify the frozen configuration");
                    store.Save(new UpdatePlan{phase="checking",target=version,previous=prior});
                    File.WriteAllText(Path.Combine(dir,"queue.json"),"power loss");ReleaseStore.Write(store.Pointer,baseline);
                    using(var host=new Supervisor(store)){
                        host.TestStart();
                        try{Until(r=>r.update.phase=="rolled_back" && r.update.service==next,"restart recovers an interrupted commit from its protected snapshot");}
                        finally{host.TestStop();}
                    }
                }
            }finally{
                string cleanup=Common.DemoDir;
                if(Directory.Exists(cleanup) && Common.TestId!="" && Path.GetDirectoryName(cleanup)==Common.LocalDir)
                    Directory.Delete(cleanup,true);
                Common.Demo=false;Environment.SetEnvironmentVariable("GPUQ_TEST_ID",previous);
            }
        }
    }
}
