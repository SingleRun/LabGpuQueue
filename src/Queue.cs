using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LabQueue
{
    public sealed class Record
    {
        public string id, sid, user, name, payload, status, submittedAt, startedAt, endedAt, reason;
        public string kind="command", readyUntil, instance, program, yieldTo;
        public int session, minutes, commandRevision, attempt;
        public bool pauseOnTurn,pauseExpired,personal;
        public string pauseUntil,pauseStartedAt,segmentAt;
        public int pauseMinutes,renewWindowMinutes,extensionCount;
        public long runTicks,pauseLeftTicks,limitStartTicks;
        public string pauseCause;
        public bool timeoutRunning;
        internal bool Executing {get{return status=="running" || timeoutRunning;}}
        internal bool CommandRunning {get{return !Manual && Executing;}}
        internal string RunSince {get{return segmentAt??startedAt;}}
        internal long RunTicks(DateTime now)
        {
            return runTicks+(Executing && RunSince!=null?Math.Max(0,(now-Common.Date(RunSince)).Ticks):0);
        }
        internal bool Editable {get{return !Manual && (Pending || (status=="paused" && !timeoutRunning));}}
        internal bool ReadableCommand {get{return Editable || CommandRunning;}}
        internal Record Copy(){return (Record)MemberwiseClone();}
        public bool useDefaultManualLimit;
        public bool showTerminal=true;
        public MailSelection notify;
        public string mailKey;
        public MailTicket turnMail,endMail;
        public List<MailTicket> pauseMail;
        internal void NotifyTurn()
        {
            if(notify!=null && notify.ready && turnMail==null)turnMail=new MailTicket{deadline=pauseUntil??readyUntil};
        }
        internal int? terminalPid;
        internal ClaimWindow claim;
        internal bool Pending {get {return status=="queued" || status=="held";}}
        internal bool Manual {get {return kind=="manual";}}
        public int? exitCode, pid;
        internal TaskInfo View(Caller c,Options options=null)
        {
            int remaining=pauseUntil==null?0:Math.Max(0,(int)Math.Ceiling((Common.Date(pauseUntil)-DateTime.UtcNow).TotalSeconds));
            var receipt=endMail??(pauseMail==null?null:pauseMail.LastOrDefault());
            return new TaskInfo {id=id,user=user,name=name,status=status,submittedAt=submittedAt,startedAt=startedAt,
                endedAt=endedAt,reason=reason,mine=sid==c.Sid,personal=personal,exitCode=exitCode,pid=pid,
                pauseCause=pauseCause,commandRunning=CommandRunning,pauseOnTurn=pauseOnTurn,hasGpuControl=status=="paused" || status=="running" || status=="ready",
                pauseUntil=pauseUntil,remainingSeconds=remaining,extensionCount=extensionCount,pauseExpired=pauseExpired,
                pauseMinutes=pauseMinutes!=0?pauseMinutes:options==null?0:options.pauseMinutes,
                renewWindowMinutes=renewWindowMinutes!=0?renewWindowMinutes:options==null?0:options.renewWindowMinutes,
                canExtend=sid==c.Sid && remaining>0 && remaining<=renewWindowMinutes*60,canEditCommand=sid==c.Sid && Editable,
                commandRevision=sid==c.Sid && ReadableCommand?(int?)commandRevision:null,
                previousRunMs=runTicks/TimeSpan.TicksPerMillisecond,runSince=Executing?RunSince:null,attempt=attempt,
                kind=kind,readyUntil=readyUntil,program=program,terminalPid=sid==c.Sid?terminalPid:null,
                showTerminal=sid==c.Sid && !Manual?(bool?)showTerminal:null,
                claimActivity=sid==c.Sid && claim!=null?claim.Current:null,
                notify=sid==c.Sid?notify:null,
                readyDelivery=sid==c.Sid && turnMail!=null?turnMail.state:null,
                finishDelivery=sid==c.Sid && receipt!=null?receipt.state:null,
                timeLimitMinutes=Manual && minutes==0 ? (int?)null : minutes };
        }
    }

    public sealed class Options
    {
        public const int DefaultPause=20, DefaultWindow=5;
        public const int DefaultPersonalLimit=50, MaxPersonalLimit=200;
        public int personalLimit=DefaultPersonalLimit;
        public int pauseMinutes=DefaultPause,renewWindowMinutes=DefaultWindow;
        public int maxMinutes=0, manualGraceMinutes=10;
        public string gpuUuid="";
        public int windowSeconds=60, thresholdPercent=10;
    }
    public sealed class QueueState
    {
        // Version 2 is the first durable format with a separate personal queue.
        // Keep the v1 reader below for an existing installation, while new
        // queue files should never be written with the legacy version number.
        public int version=2;
        public List<PushRule> pushes=new List<PushRule>();
        public bool paused;
        public string lastSid;
        public Dictionary<string,PersonalPolicy> personalPolicies=new Dictionary<string,PersonalPolicy>();
        public List<Record> jobs=new List<Record>();
    }

    internal sealed partial class Scheduler : IDisposable
    {
        readonly object gate=new object();
        readonly string path;
        readonly Options config;
        readonly ActivityWindow activity;
        readonly GpuTrend trend=new GpuTrend();
        readonly UsageLedger ledger;
        readonly MailCenter mail;
        readonly FileStream single;
        internal readonly QueueState state;
        Experiment process;
        ProcessWatch bound;
        List<Outside> samples=new List<Outside>();
        bool Eligible(Outside p){return gpu.outside.Contains(p);}
        bool claimed, stopped;
        int snapshotLength;
        string fault;
        Card gpu;
        public Scheduler(string dir,Options settings,ReleaseStore releases=null,bool trial=false)
        {
            store=releases;checking=trial;
            LoadUpdates();
            config=settings;
            activity=new ActivityWindow(settings.windowSeconds,settings.thresholdPercent,60);
            if(settings.maxMinutes<0 || settings.maxMinutes>525600) throw new InvalidDataException("maxMinutes 超出范围。");
            if(settings.manualGraceMinutes<1 || settings.manualGraceMinutes>120) throw new InvalidDataException("manualGraceMinutes 应为 1 至 120。");
            if(!ValidPolicy(settings.pauseMinutes,settings.renewWindowMinutes))throw new InvalidDataException("暂停时长或续钟窗口设置无效。");
            if(settings.personalLimit<1 || settings.personalLimit>Options.MaxPersonalLimit)throw new InvalidDataException("个人队列上限应为 1 至 200。");
            Directory.CreateDirectory(dir);
            single=new FileStream(Path.Combine(dir,"server.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            path=Path.Combine(dir,"queue.json");
            try
            {
                state=File.Exists(path)? Common.Parse<QueueState>(File.ReadAllText(path,Common.Utf8)):new QueueState();
                if(state==null || (state.version!=1 && state.version!=2 && state.version!=3) || state.jobs==null)
                    throw new InvalidDataException("队列状态格式不受支持。");
                if(state.personalPolicies==null)state.personalPolicies=new Dictionary<string,PersonalPolicy>();
                if(state.version==1)UpgradeQueues();
                RecoverPushes();
                ledger=new UsageLedger(dir,DateTime.UtcNow);
                mail=new MailCenter(dir);
                var j=Running;
                if(checking && j!=null)throw new InvalidDataException("升级前必须释放当前名额。");
                if(j!=null && j.status=="paused") {
                    if(j.timeoutRunning)PauseForIssue(j,"interrupted",null,"调度服务中断，原命令已停止，未自动重跑。");
                    if(j.pauseUntil==null || Common.Date(j.pauseUntil)<=DateTime.UtcNow)Freeze(j,true);
                    j=null;
                }
                if(j!=null && !j.Manual) PauseForIssue(j,"interrupted",null,"调度器上次中断，实验未自动重跑。");
                if(j!=null && j.Manual && j.pid.HasValue)
                {
                    bound=Native.Watch(j.pid.Value,j.sid,j.instance);
                    if(bound==null) End(j,"released",null,"重启后未找到原认领进程，已释放名额。");
                    else j.claim=new ClaimWindow();
                }
                if(!checking)Save();
            }
            catch { Release(); single.Dispose(); throw; }
        }

        void Save()
        {
            var previousPushes=state.pushes;
            try
            {
                // Publish the release and the next owner's position in the same durable snapshot.
                FillPublicQueue();
                EvaluatePushes();
                // Only finished history is bounded. Never evict a waiting experiment.
                var expired=state.jobs.Where(j=>j.endedAt!=null).OrderByDescending(j=>j.endedAt).Skip(150).ToList();
                foreach(var j in expired) state.jobs.Remove(j);
                var snapshot=Common.Json(state);
                var bytes=Common.Utf8.GetBytes(snapshot);
                string tmp=path+".tmp";
                using(var file=new FileStream(tmp,FileMode.Create,FileAccess.Write,FileShare.None))
                { file.Write(bytes,0,bytes.Length); file.Flush(true); }
                if(File.Exists(path)) File.Replace(tmp,path,null);
                else File.Move(tmp,path);
                snapshotLength=snapshot.Length;
                fault=null;
            }
            catch(Exception ex)
            {
                state.pushes=previousPushes;
                fault="保存队列失败，已停止派发。请管理员检查磁盘和权限。";
                throw new IOException(fault,ex);
            }
        }
        void End(Record j,string status,int? exit,string reason)
        {
            AccountSegment(j,DateTime.UtcNow);
            ClearPause(j);
            j.pauseCause=null;
            j.status=status; j.endedAt=Common.Now(); j.reason=reason; j.exitCode=exit;
            if(j.notify!=null && j.notify.Includes(status) && j.endMail==null)j.endMail=new MailTicket();
            j.payload=null; j.pid=null; j.instance=null; j.readyUntil=null; j.yieldTo=null;j.claim=null;
        }
        internal Record Running { get {return state.jobs.SingleOrDefault(j=>j.status=="running" || j.status=="ready" || j.status=="paused");} }
        internal List<Record> Waiting()
        {
            return state.jobs.Where(j=>j.status=="queued" && !j.personal).ToList();
        }
        void ToBack(Record entry,string status)
        {
            state.jobs.Remove(entry);
            entry.status=status;entry.readyUntil=null;
            entry.yieldTo=null;
            state.jobs.Add(entry);
        }
        readonly System.Diagnostics.Stopwatch elapsed=System.Diagnostics.Stopwatch.StartNew();
        void ObserveClaim(Record current,Card card,EngineSample usage)
        {
            long cpu,bytes;
            EngineLoad load;
            int pid=current.pid.Value;
            if(card.error!=null || usage==null || usage.incomplete.Contains(pid) ||
               !usage.processes.TryGetValue(pid,out load) || !bound.ReadWork(out cpu,out bytes))
                current.claim.Reset();
            else
                current.claim.Add(card.uuid,elapsed.Elapsed.Ticks,cpu,bytes,load.Peak);
        }
        public void Observe(Card card, EngineSample usage=null){ObserveAt(card,usage,elapsed.Elapsed.Ticks);}
        internal void ObserveAt(Card card,EngineSample usage,long now)
        {
            lock(gate)
            {
                if(stopped || frozen)return;
                if(checking){gpu=card;return;}
                var current=Running;
                // A mixed/graphics process contributes to usage only when it is
                // part of an experiment. A claim still watches the exact PID.
                var managed=process!=null?process.Members():new HashSet<int>();
                if(bound!=null && bound.Alive && current!=null)
                {
                    ObserveClaim(current,card,usage);
                    managed.Add(current.pid.Value);
                }
                if(managed.Count>0)card.outside.AddRange(card.graphics.Where(p=>managed.Contains(p.pid)));
                ledger.Observe(card,usage,DateTime.UtcNow);
                card.outside.RemoveAll(p=>managed.Contains(p.pid));
                card.graphics.RemoveAll(p=>managed.Contains(p.pid));
                samples=card.outside.Concat(card.graphics).Where(p=>p.ownerSid!=null && p.instance!=null).ToList();
                activity.FilterAt(card,usage,now);
                trend.Add(card);
                gpu=card;
                // A pending claim should not lock the waiting quota after its process exits.
                bool changed=false;
                foreach(var job in state.jobs.Where(j=>j.Manual && j.status=="queued" && !j.pauseOnTurn && j.pid.HasValue))
                {
                    if(samples.Any(p=>p.pid==job.pid && p.instance==job.instance && p.ownerSid==job.sid)) continue;
                    using(var probe=Native.Watch(job.pid.Value,job.sid,job.instance))
                    {
                        if(probe!=null) continue;
                        End(job,"released",null,"等待认领的进程已退出或身份已变更，已归还候排名额。");
                        changed=true;
                    }
                }
                if(changed) Save();
            }
        }
        string DeviceError()
        {
            if(gpu==null) return "正在检测 GPU";
            if(gpu.error!=null) return "GPU 检测失败，稍后重试";
            if((DateTime.UtcNow-Common.Date(gpu.sampledAt)).TotalSeconds>25) return "GPU 检测数据已过期";
            return null;
        }
        string Blocked()
        {
            if(fault!=null) return fault;
            if(UpdateBlock!=null)return UpdateBlock;
            if(state.paused) return "管理员已暂停派发";
            return DeviceError(); // Outside processes are informational only.
        }
        // One IPC request is bounded to 1 MiB. Leave extra headroom below the
        // serializer limit so existing tasks can finish, notify, or be frozen.
        Reply CheckGrowth()
        {
            return (long)snapshotLength+state.pushes.Sum(r=>(long)r.ReservedChars)>=Common.MaxJsonChars-2*Common.MaxBytes?
                Reply.Fail("queue_full","共享队列存储空间不足，请等待已有实验结束后再提交。"):null;
        }
        Reply Enqueue(Caller caller,Submission req,out Record entry,bool adopt=false)
        {
            entry=null;
            string name=Common.Clean(req.name,81);
            bool manual=req.kind=="manual" || adopt;
            if(name.Length<1 || name.Length>80 || (req.kind!=null && req.kind!="command" && req.kind!="manual") ||
               (manual ? req.payload!=null : String.IsNullOrEmpty(req.payload) || req.payload.Length>Common.MaxPayload) ||
               req.minutes<0 || req.minutes>525600 || caller.Session<=0)
                return Reply.Fail("invalid","请在 Windows 交互会话中提交 1 至 80 字的实验名并检查启动方式和时限。");
            bool personal=MustWaitPrivately(caller.Sid);
            if(Available(PrivateJobs(caller.Sid).Count,personal)==0)
                return Reply.Fail("personal_full","个人队列已达上限（"+config.personalLimit+" 个，含冻结）。请先处理已有实验。");
            var capacity=CheckGrowth();
            if(capacity!=null)return capacity;
            int mins=req.minutes;
            if(config.maxMinutes>0 && (mins==0 || mins>config.maxMinutes)) mins=config.maxMinutes;
            entry=new Record {id=Guid.NewGuid().ToString("N").Substring(0,16),name=name,sid=caller.Sid,user=caller.Name,
                kind=manual?"manual":"command",session=caller.Session,showTerminal=req.showTerminal,payload=req.payload,status="queued",personal=personal,submittedAt=Common.Now(),minutes=mins};
            var error=mail.Bind(caller.Sid,entry,req.notify);
            if(error!=null)return error;
            state.jobs.Add(entry);
            return null;
        }
        void StartManual(Record job,ProcessWatch watch)
        {
            if(job.Pending)job.NotifyTurn();
            if(job.status!="running") StartSegment(job);
            job.status="running";job.readyUntil=null;job.yieldTo=null;
            state.lastSid=job.sid;
            bound=watch;
            if(watch==null)
            {
                if(job.minutes==0) {job.useDefaultManualLimit=true;job.minutes=60;}
                return;
            }
            if(job.useDefaultManualLimit) {job.minutes=0;job.useDefaultManualLimit=false;}
            job.claim=new ClaimWindow();
            var pid=job.pid.Value;
            var sample=samples.FirstOrDefault(p=>p.pid==pid && p.instance==job.instance);
            if(sample!=null)
            {
                samples.Remove(sample);
                activity.Forget(sample);
            }
            gpu.monitoring.RemoveAll(p=>p.pid==pid);
            gpu.observing=gpu.monitoring.Count(p=>p.candidateReason=="warming_up");
            gpu.outside=gpu.outside.Where(p=>p.pid!=pid).ToList();
            gpu.unmeasured=gpu.unmeasured.Where(p=>p.pid!=pid).ToList();
            if(gpu.unmeasured.Count==0) gpu.counterWarning=null;
        }
        Reply Adopt(Caller caller,Request req,ref Record entry)
        {
            if(DeviceError()!=null) return Reply.Fail("gpu_error",DeviceError());
            if(caller.Session<=0) return Reply.Fail("denied","请在本人的 Windows 登录会话中认领进程。");
            var reservation=Running;
            if((reservation!=null && reservation.status=="paused" && reservation.sid==caller.Sid) ||
                (entry!=null && entry.sid==caller.Sid && entry.pauseOnTurn))
                return Reply.Fail("invalid_state","任务已暂停，请先继续任务再认领进程。");
            var sample=samples.FirstOrDefault(p=>p.pid==req.pid && p.instance==req.instance && p.ownerSid==caller.Sid);
            if(sample==null || !Eligible(sample) || (process!=null && process.Contains(req.pid)))
                return Reply.Fail("not_candidate","请核对本人进程。该进程须采满 60 秒，GPU 均值至少为 "+config.thresholdPercent+"%。");
            if(req.id!=null && entry==null) return Reply.Fail("not_found","任务不存在。");
            if(entry!=null)
            {
                if(entry.sid!=caller.Sid) return Reply.Fail("denied","只能认领到自己的实验。");
                if(!entry.Manual || entry.pid!=null || (entry.status!="ready" && entry.status!="running" && entry.status!="queued"))
                    return Reply.Fail("invalid_state","只能绑定本人尚未认领进程的自行启动任务。");
                if(req.name!=null || req.minutes!=0 || req.notify!=null || req.push!=null) return Reply.Fail("invalid","绑定已有任务时沿用原有的名称、时限和邮件提醒。");
                if(entry.status=="ready" && Common.Date(entry.readyUntil)<=DateTime.UtcNow)
                    return Reply.Fail("expired","启动时间已过，请重新排队。");
            }
            if(state.jobs.Any(j=>j.Pending && j.pid==req.pid && j.instance==req.instance))
                return Reply.Fail("already_claimed","此进程已有认领申请，轮到后会自动归入队列。");
            var watch=Native.Watch(req.pid,caller.Sid,req.instance);
            if(watch==null) return Reply.Fail("process_changed","进程已退出或身份发生变化，请重新选择。");
            try
            {
                if(entry==null)
                {
                    var slot=Running;
                    if(slot!=null && slot.sid==caller.Sid && slot.Manual && !slot.pid.HasValue)
                        return Reply.Fail("use_existing","请认领到已轮到的任务 "+slot.id+"。");
                    var error=Enqueue(caller,req,out entry,true);
                    if(error!=null) return error;
                    if(req.push!=null){
                        try{AttachPush(caller,req.push,new[]{entry},null);}
                        catch(Problem p){state.jobs.Remove(entry);return Reply.Fail(p.Code,p.Message);}
                    }
                }
                entry.pid=req.pid;entry.instance=req.instance;entry.program=sample.program;
                if(!entry.pauseOnTurn && (entry==Running || (Running==null && Blocked()==null && Waiting().FirstOrDefault()==entry)))
                {
                    StartManual(entry,watch);
                    watch=null;
                }
                Save();
                return null;
            }
            finally {if(watch!=null) watch.Dispose();}
        }
        public Reply Handle(Caller caller,Request req)
        {
            if(req!=null && req.op=="update-publish")return Publish(caller,req);
            lock(gate)
            {
                if(stopped) return Reply.Fail("stopping","服务正在停止。");
                if(req==null || String.IsNullOrEmpty(req.op)) return Reply.Fail("invalid","缺少操作。");
                if(req.op=="submit-agent" || req.op=="submit-batch-agent" || req.op=="adopt-agent")
                    req.op=req.op.Substring(0,req.op.Length-6);
                if(req.op=="client")return new Reply{update=UpdateStatus(caller,req)};
                if((checking || frozen) && req.op!="status" && req.op!="get" && req.op!="usage")
                    return Reply.Fail("maintenance","调度服务正在更新，请稍后按原任务编号查询。");
                if(req.op=="update-cancel")return CancelUpdate(caller,req.target);
                if(req.op.StartsWith("push-",StringComparison.Ordinal)){
                    if(fault!=null && req.op!="push-list")return Reply.Fail("storage_error",fault);
                    try {return HandlePush(caller,req);}
                    catch(Problem problem){return Reply.Fail(problem.Code,problem.Message);}
                }
                if(req.op.StartsWith("mail-",StringComparison.Ordinal))return mail.Configure(caller,req);
                if(req.op=="set-pause-policy")return SetPolicy(caller,req);
                if(!checking && !frozen && fault==null)
                {
                    var live=Running;
                    bool watching=live!=null && live.timeoutRunning && live.id==req.id;
                    PollPause();
                    // A request to continue a live process must never turn into a retry.
                    if(watching && req.op=="resume-task" && !live.timeoutRunning)
                        return Reply.Fail("invalid_state","原命令刚刚结束，请核对结果后再操作。");
                }
                var reply=new Reply {user=caller.Name,admin=caller.Admin,mode=Common.Demo?"demo":"service",
                    pauseMinutes=config.pauseMinutes,renewWindowMinutes=config.renewWindowMinutes,
                    defaultPauseMinutes=Options.DefaultPause,defaultRenewWindowMinutes=Options.DefaultWindow,
                    maxMinutes=config.maxMinutes,manualGraceMinutes=config.manualGraceMinutes};
                var entry=state.jobs.FirstOrDefault(j=>j.id==req.id);
                if(entry!=null && entry.personal && entry.sid!=caller.Sid)
                    return Reply.Fail("not_found","没有该任务，或记录已过期。");
                if(req.op=="fetch")
                {
                    if(entry==null || entry.Manual || entry.status!="running" || entry.sid!=caller.Sid || process==null ||
                       process.Pid!=caller.Pid || process.Exited || claimed) return Reply.Fail("denied","不是已获调度的执行进程。");
                    claimed=true;
                    reply.task=entry.View(caller,config);
                    reply.payload=entry.payload;reply.gpuUuid=activeUuid;
                    return reply;
                }
                if(req.op=="usage" || (req.op=="status" && req.includeUsage))
                {
                    var now=DateTime.UtcNow;
                    int year=UsageLedger.Local(now).Year;
                    if(req.year!=0 && (req.year<year-4 || req.year>year))
                        return Reply.Fail("invalid","可查询今年及此前四个自然年的用量。");
                    ledger.Account(Running,now);
                    reply.usage=ledger.Snapshot(caller.Sid,now,req.year,req.calendarView && req.op=="status");
                    if(req.op=="usage") return reply;
                }
                if(fault!=null && req.op!="status" && req.op!="get") return Reply.Fail("storage_error",fault);
                Reply error;
                switch(req.op)
                {
                    case "submit-batch":return Batch(caller,req.items,reply,req.push);
                    case "personal-queue":return ConfigurePersonal(caller,req,reply);
                    case "submit":
                        error=Enqueue(caller,req,out entry);
                        if(error!=null) return error;
                        int originalCount=state.pushes.Count;
                        try {
                            if(req.push!=null)AttachPush(caller,req.push,new[]{entry},reply);
                            Save();
                        }
                        catch(Problem p){state.jobs.Remove(entry);RollbackPushes(originalCount);return Reply.Fail(p.Code,p.Message);}
                        catch {state.jobs.Remove(entry);RollbackPushes(originalCount);throw;}
                        break;
                    case "adopt":
                        error=Adopt(caller,req,ref entry);
                        if(error!=null) return error;
                        if(entry.Pending) reply.message="认领申请已排队。轮到后自动归入队列并开始检测空闲。";
                        break;
                    case "read-command":case "edit-command":
                        if(entry==null)return Reply.Fail("not_found","没有该任务，或记录已过期。");
                        if(entry.sid!=caller.Sid)return Reply.Fail("denied","只有提交者可以查看或修改命令。");
                        if(!entry.ReadableCommand)return Reply.Fail("invalid_state","只能查看本人尚未结束的命令实验。");
                        if(req.op=="read-command")reply.payload=entry.payload;
                        else
                        {
                            if(!entry.Editable)return Reply.Fail("invalid_state","原命令仍在运行，暂时无法修改。");
                            if(req.revision==null || String.IsNullOrWhiteSpace(req.payload) || req.payload.Length>Common.MaxPayload)
                                return Reply.Fail("invalid","请提供命令版本和有效的实验命令。");
                            if(req.revision!=entry.commandRevision)
                                return Reply.Fail("conflict","命令已在其他窗口或客户端修改。请重新读取后再编辑。");
                            string old=entry.payload;
                            if(req.payload.Length>(old??"").Length){
                                error=CheckGrowth();
                                if(error!=null)return error;
                            }
                            entry.payload=req.payload;
                            entry.commandRevision++;
                            try {Save();} catch {entry.payload=old;entry.commandRevision--;throw;}
                            reply.message="命令已修改，任务状态和排位保持不变。";
                        }
                        reply.revision=entry.commandRevision;
                        break;
                    case "move-to":case "move-last":case "hold":case "unhold":case "freeze":case "unfreeze":
                    case "pause-task":case "resume-task":case "extend":
                        try {error=ManageTask(caller,entry,req,reply);}
                        catch(IOException){return Reply.Fail("storage_error",fault??"未能保存任务，请刷新后核对状态。");}
                        if(error!=null)return error;
                        break;
                    case "start":
                        if(entry==null) return Reply.Fail("not_found","没有该任务。");
                        if(entry.sid!=caller.Sid) return Reply.Fail("denied","只能确认自己的任务。");
                        if(!entry.Manual || entry.status!="ready" || Common.Date(entry.readyUntil)<=DateTime.UtcNow)
                            return Reply.Fail("invalid_state","仅轮到的自行启动任务可以确认开始。");
                        StartManual(entry,null);
                        Save();break;
                    case "finish":
                        if(entry==null) return Reply.Fail("not_found","没有该任务。");
                        if(entry.sid!=caller.Sid) return Reply.Fail("denied","只能完成自己的任务。");
                        if(!entry.Manual || entry!=Running) return Reply.Fail("invalid_state","仅自行启动的在用名额可以释放。");
                        Release();
                        End(entry,"released",null,"提交者已释放名额，外部进程由本人管理。");
                        Save();break;
                    case "cancel":
                        if(entry==null) return Reply.Fail("not_found","没有该任务，或记录已过期。");
                        if(caller.Sid!=entry.sid && !caller.Admin) return Reply.Fail("denied","只能取消自己的任务。");
                        if(!entry.Pending && entry!=Running) return Reply.Fail("finished","任务已结束。");
                        if(entry==Running) Release();
                        End(entry,"cancelled",null,(caller.Sid==entry.sid?"由提交者取消":"由管理员取消")+
                            (entry.Manual?"，自行启动的进程不受影响。":""));
                        Save();break;
                    case "pause":case "resume":
                        if(!caller.Admin) return Reply.Fail("denied","需要提升权限的管理员终端。");
                        state.paused=req.op=="pause";Save();break;
                    case "get":
                        if(entry==null) return Reply.Fail("not_found","没有该任务，或记录已过期。");
                        break;
                    case "status":break;
                    default:return Reply.Fail("unknown_op","不支持此操作。");
                }
                reply.paused=state.paused;reply.block=Blocked();
                var pending=Waiting();
                var own=PrivateJobs(caller.Sid);
                reply.personalQueue=PersonalView(caller.Sid,own.Count);
                if(req.op=="status")
                {
                    // Uninstallation must also protect other accounts' private work.
                    // The elevated CLI needs only an all-clear, never their rows.
                    if(caller.Admin)reply.hasUnfinishedTasks=Running!=null || state.jobs.Any(j=>j.Pending);
                    reply.update=UpdateStatus(caller,req);
                    reply.mail=mail.View(caller,req.mailDetails);
                    reply.pushCounts=CountPushes(caller.Sid);
                    var current=Running;
                    var debugging=current!=null && current.status=="paused"?current.sid:null;
                    reply.gpu=debugging==null || gpu==null?gpu:gpu.DuringReservation(debugging);
                    var personal=DeviceError()!=null || debugging==caller.Sid?new List<Outside>():
                        samples.Where(p=>p.ownerSid==caller.Sid && !state.jobs.Any(j=>j.Pending &&
                            j.pid==p.pid && j.instance==p.instance))
                        .OrderBy(p=>p.gpuType=="G"?2:p.gpuType=="C+G"?1:0)
                        .ThenBy(p=>p.program,StringComparer.OrdinalIgnoreCase).ThenBy(p=>p.pid).ToList();
                    // Never turn monitoring into a cross-account list of claimable processes.
                    reply.candidates=personal.Where(Eligible).ToList();
                    reply.monitorCandidates=DeviceError()==null?gpu.monitoring.Where(p=>debugging==null || p.ownerSid!=debugging).ToList():new List<Outside>();
                    if(req.includeTrend)reply.trend=trend.Since(DateTime.UtcNow.AddSeconds(-60));
                    reply.tasks=new List<TaskInfo>();
                    if(current!=null) reply.tasks.Add(current.View(caller,config));
                    for(int i=0;i<pending.Count;i++)
                    {
                        var item=pending[i].View(caller,config);item.position=i+1;reply.tasks.Add(item);
                    }
                    for(int i=0;i<own.Count;i++){
                        var item=own[i].View(caller,config);item.personalPosition=i+1;reply.tasks.Add(item);
                    }
                    if(!req.activeOnly)
                        foreach(var past in state.jobs.Where(j=>j.endedAt!=null && (!j.personal || j.sid==caller.Sid)).OrderByDescending(j=>j.endedAt))
                            reply.tasks.Add(past.View(caller,config));
                }
                else if(entry!=null)
                {
                    reply.task=Positioned(caller,entry,pending,own);
                    if(reply.task.mine)reply.task.pushIds=PushIds(caller.Sid,entry.id);
                    if(entry.personal && (req.op=="submit" || req.op=="adopt"))
                        reply.message="已加入个人队列，第 "+reply.task.personalPosition+" 项。"+(reply.personalQueue.paused?"自动补位已暂停。":"");
                }
                return reply;
            }
        }
        string activeUuid;
        void Release()
        {
            if(process!=null) {process.Dispose();process=null;}
            if(bound!=null) {bound.Dispose();bound=null;}
            claimed=false;activeUuid=null;
        }
        bool CheckCurrent(Record current)
        {
            if(current.status=="paused")return PollPause();
            var age=TimeSpan.FromTicks(current.RunTicks(DateTime.UtcNow)-current.limitStartTicks);
            if(current.Manual)
            {
                if(current.status=="ready" && DateTime.UtcNow>=Common.Date(current.readyUntil))
                    PauseForIssue(current,"timed_out",null,"未在启动窗口内确认开始或认领进程。");
                else if(current.status=="ready") return false;
                else if(bound!=null && !bound.Alive)
                    End(current,"released",null,"认领进程已退出，已自动释放名额。");
                else if(bound!=null && current.claim.Complete)
                    End(current,"released",null,"认领进程最近 60 秒的单核 CPU、GPU 和读写均值均低于阈值，判定任务已完成，已自动释放名额。外部程序仍可运行。");
                else if(current.minutes>0 && age.TotalMinutes>=current.minutes)
                    PauseForIssue(current,"timed_out",null,"已达到手动任务时限。外部程序由本人管理，到期只释放名额。");
                else return false;
            }
            else if(process==null) PauseForIssue(current,"interrupted",null,"执行进程未启动。");
            else if(process.Exited)
            {
                int exit=process.ExitCode;
                if(!claimed) PauseForIssue(current,"failed",exit,"执行进程未能领取任务，请检查会话及安装。");
                else if(exit!=0)PauseForIssue(current,"failed",exit,FailureReason(exit));
                else End(current,"succeeded",exit,null);
            }
            else if(!claimed && (DateTime.UtcNow-Common.Date(current.RunSince)).TotalSeconds>35)
                PauseForIssue(current,"failed",null,"执行进程领取任务超时。");
            else if(current.minutes>0 && age.TotalMinutes>=current.minutes)
                PauseForIssue(current,"timed_out",null,"原命令仍在运行。继续任务将取消运行时限，倒计时结束将停止命令及子进程。",true);
            else return false;
            if(current.status=="paused"){Save();return false;}
            Release();Save();return true;
        }
        public void Tick()
        {
            lock(gate)
            {
                if(stopped) return;
                if(fault!=null){if(!ExpirePause())Save();}
                if(Maintenance())return;
                var current=Running;
                var now=DateTime.UtcNow;
                ledger.Account(current,now);
                ledger.Flush(now);
                if(current!=null && !CheckCurrent(current)) return;
                if(Blocked()!=null) return;
                var next=Waiting().FirstOrDefault();
                if(next==null) return;
                if(next.pauseOnTurn){BeginPause(next);return;}
                if(next.Manual)
                {
                    if(next.pid.HasValue)
                    {
                        var watch=Native.Watch(next.pid.Value,next.sid,next.instance);
                        if(watch==null)
                            End(next,"released",null,"原进程已退出或身份已变更，未占用队列名额。");
                        else StartManual(next,watch);
                    }
                    else
                    {
                        next.status="ready";state.lastSid=next.sid;
                        if(next.runTicks==0)next.startedAt=Common.Now();
                        next.readyUntil=DateTime.UtcNow.AddMinutes(config.manualGraceMinutes).ToString("o");
                        next.NotifyTurn();
                    }
                    Save();return;
                }
                Launch(next);
            }
        }
        void Launch(Record next,Record before=null)
        {
            var previousSid=state.lastSid;
            if(before==null)before=next.Copy();
            StartSegment(next);
            next.status="running";next.attempt++;state.lastSid=next.sid;
            // Commit before creating the process. A restart never launches the same task twice.
            SaveSlot(next,before,previousSid);
            try
            {
                activeUuid=gpu.uuid;
                process=Experiment.Start(next);
                next.pid=process.Pid;next.terminalPid=process.TerminalPid;
                next.NotifyTurn();
            }
            catch(Exception ex)
            {
                Release();
                PauseForIssue(next,"failed",null,"启动失败。"+Common.Clean(ex.Message,200));Save();return;
            }
            if(next.turnMail!=null)Save();
        }
        internal bool DeliverOne(Action<Letter> deliver)
        {
            Letter work;
            int version;
            lock(gate)
            {
                if(stopped || checking || frozen || fault!=null)return false;
                bool changed;
                work=mail.Take(state.jobs,out changed);
                version=mail.Generation;
                if(work==null){if(changed)Save();return false;}
            }
            string error=null;
            bool retry=false;
            try{deliver(work);}
            catch(MailFailure ex){error=ex.Message;retry=ex.Retry;}
            catch(System.Security.Authentication.AuthenticationException){error="邮件服务器 TLS 证书或安全连接验证失败。";}
            catch{error="无法连接学校邮件服务器，请检查网络后重试。";retry=true;}
            lock(gate)
            {
                if(!stopped && mail.Complete(work,version,error,retry))Save();
            }
            return true;
        }
        public void Dispose()
        {
            lock(gate)
            {
                if(stopped) return;
                stopped=true;
                try
                {
                    var current=Running;
                    ledger.Account(current,DateTime.UtcNow);
                    ledger.Flush(DateTime.UtcNow,true);
                    if(current!=null && current.CommandRunning)PauseForIssue(current,"interrupted",null,"服务停止，实验未自动重跑。");
                    else Release();
                    Save();
                }
                finally {single.Dispose();}
            }
        }
    }
}
