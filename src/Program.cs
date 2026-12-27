using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LabQueue
{
    internal static class Labels
    {
        public static string State(string code)
        {
            switch(code)
            {
                case "queued":return "排队中";
                case "held":return "已冻结";
                case "paused":return "暂停中 · 保留 GPU";
                case "ready":return "待启动";
                case "released":return "已释放";
                case "running":return "运行中";
                case "failed":return "失败";
                case "cancelled":return "已取消";
                case "succeeded":return "已完成";
                case "timed_out":return "超时";
                case "interrupted":return "已中断";
                default:return code;
            }
        }
        public static string ShortName(string name) {return (name??"").Split('\\').Last();}
        public static string Span(string start,string end)
        {
            if(start==null) return "—";
            return Duration((end==null?DateTime.UtcNow:Common.Date(end))-Common.Date(start));
        }
        public static string Duration(TimeSpan d)
        {
            return d.TotalDays>=1 ? (int)d.TotalDays+" 天 "+d.Hours+" 小时": d.ToString(@"hh\:mm\:ss");
        }
        public static string Time(string t) {return t==null?"—":Common.Date(t).ToLocalTime().ToString("MM-dd HH:mm");}
    }
    internal static class Program
    {
        const string Help = Common.ProductName + @"  |  gpuq
  gpuq mcp                                   本地 Agent 接口，使用 UTF-8 标准输入输出
  gpuq ui [--usage]                          打开中文看板，可直达“我的用量”
  gpuq usage [--year 年份] [--json]           本人的每日 GPU 活跃和队列占用秒数
  gpuq status [--json]                       当前实验、排队顺序、队列外负载和历史
  gpuq updates [--json]                      查看更新计划、维护状态和历史版本说明
  gpuq submit --name 名称 [选项] -- 程序 参数   提交后返回任务编号
  gpuq submit --manual --name 名称 [--minutes 分钟]   排队后自行启动
  gpuq submit-batch 文件.json                按文件中的 tasks 数组顺序一次提交，格式同 gpu_submit_batch
  gpuq queue [--pause|--resume] [--on-failure pause|continue]  查看或设置本人自动补位
  gpuq agent-targets [--saved] [--search 词] [--limit 1-32] [--cursor 游标]  查本人会话
  gpuq agent-targets --current | --target UUID   查看环境中的当前会话 ID 或按 UUID 核对
  gpuq agent-bind UUID [--default|--remove]      收藏、设置默认或移除本人绑定
  gpuq push-create 文件.json | push-update 文件.json  按 MCP 参数创建或编辑本人推送
  gpuq push-list [编号] [--offset 位置]         查看推送记录与进度
  gpuq push-cancel 编号                         取消后续推送，不影响实验
  gpuq push-retry 编号 消息编号 [--confirm-duplicate]  先核对目标会话再重试
  gpuq push-preview 编号 消息编号                查看已生成的推送原文
  gpuq push-test 会话UUID --confirm             向指定会话发送测试消息
  gpuq move-to 编号 位置                     调整个人队列顺序（从 1 开始，含冻结任务）
  gpuq claim --pid 进程号 --name 名称          认领本人 GPU 进程（C、C+G 或 G），繁忙时排队
      认领生效后，最近 60 秒单核 CPU、GPU 和读写均值同时低于 5%、5%、100 KB/s 时自动释放名额，不关闭程序。
  gpuq claim --pid 进程号 --job 编号           绑定到本人已有的手动任务
  gpuq start 编号 | finish 编号               确认自行启动或释放名额，不结束进程
  gpuq command 编号                          查看本人未结束实验的工作目录、命令和版本
  gpuq edit 编号 [--revision 版本] -- 程序 参数  替换本人候排命令，保留位置和设置
  gpuq move-last 编号                        将自己的候排任务移至队尾
  gpuq pause-task 编号 [--confirm-stop]       保留排位，轮到后计时。运行中的命令须确认停止
  gpuq resume-task 编号                       超时命令仍在运行时取消时限。已停止的命令重新执行
  gpuq extend 编号                            在允许续钟的时间内延长当前保留
  gpuq freeze 编号 [--confirm-stop]          冻结并释放。超时命令仍在运行时须确认停止
  gpuq unfreeze 编号                         解冻后按个人顺序补入公共队尾
  gpuq hold 编号 | unhold 编号                 兼容旧版的冻结候排和解冻操作
  gpuq run --name 名称 [选项] -- 程序 参数      提交并等待，异常暂停时返回退出码或 125
  gpuq get 编号                               查看任务状态
  gpuq wait 编号 [--timeout 秒] [--turn]        等待结束，--turn 等待轮到该任务
  gpuq logs 编号 [--lines 80]                  查看个人日志末尾，最多读取 128 KiB
  gpuq cancel 编号                            取消本人任务，管理员还可取消其他账号的公共任务
  gpuq pause | resume                        管理员暂停或恢复新任务派发
  gpuq probe [--seconds 60] [--threshold 10] [--csv 文件.csv]   独立只读 GPU 采样，可导出整卡数据
  gpuq --demo serve                          启动个人体验调度器，禁用 CUDA
选项  --cwd 目录   --minutes 运行分钟数   --env 变量名[=值]（可重复）
      --push 文件.json  提交时设置 Codex 结果推送，可能唤醒会话并消耗模型额度
      --no-terminal  自动执行时不打开输出窗口，仍保存日志
      --notify-ready 轮到时发邮件   --notify-finish 默认提醒成功、失败和超时
      --finish-events succeeded,failed,timed_out,cancelled 自选结束事件，逗号分隔
      邮件仅发往本人已验证的邮箱。新建认领也可指定提醒，绑定已有任务沿用原设置。
      --timeout 等待秒数   --json 结构化输出   --demo 使用个人体验队列
每人最多占用一个公共排位或 GPU 名额，其余实验进入个人队列。批量提交会保留输入顺序。-- 分隔符后所有参数原样传给程序。";
        static bool json;
        static string Pop(List<string> args,string key,string fallback=null)
        {
            int i=args.IndexOf(key);
            if(i<0) return fallback;
            if(i+1>=args.Count) throw new Problem("invalid","缺少参数 "+key);
            string value=args[i+1];args.RemoveRange(i,2);return value;
        }
        static int Number(List<string> args,string key,int fallback,int max)
        {
            string value=Pop(args,key); int n;
            if(value==null) return fallback;
            if(!Int32.TryParse(value,out n) || n<0 || n>max) throw new Problem("invalid",key+" 取值范围为 0 至 "+max+"。");
            return n;
        }
        static void Empty(List<string> a) {if(a.Count!=0) throw new Problem("invalid","无法识别的参数 "+a[0]+"，请使用 gpuq help。");}
        static MailSelection Notifications(List<string> args)
        {
            string events=Pop(args,"--finish-events");
            return MailSelection.From(args.Remove("--notify-ready"),args.Remove("--notify-finish"),
                events==null?null:events.Split(','));
        }
        static void PrintTask(TaskInfo j)
        {
            string pos=j.personalPosition.HasValue?"  个人 #"+j.personalPosition:j.position.HasValue?"  公共 #"+j.position:"";
            if(j.pauseOnTurn)pos+="  已暂停，轮到时保留 "+j.pauseMinutes+" 分钟";
            if(j.status=="paused")pos+="  剩余 "+j.remainingSeconds+" 秒，最后 "+j.renewWindowMinutes+
                " 分钟可续钟，每次增加 "+j.pauseMinutes+" 分钟"+(j.canExtend?"（可续钟）":"");
            if(j.Manual) pos+="  自行启动"+(j.pid.HasValue?"  PID "+j.pid:"");
            if(j.status=="ready") pos+="  请于 "+Labels.Time(j.readyUntil)+" 前认领或确认开始";
            var duration=TimeSpan.FromMilliseconds(j.previousRunMs);
            if(j.runSince!=null)duration+=DateTime.UtcNow-Common.Date(j.runSince);
            // Pre-1.6 history has no segmented runtime.
            string runtime=duration>TimeSpan.Zero?Labels.Duration(duration):
                j.endedAt!=null && j.startedAt!=null?Labels.Span(j.startedAt,j.endedAt):"";
            Console.WriteLine("{0}  {1}{2}  {3}  {4}  {5}",j.id,Labels.State(j.status),pos,j.user,j.name,j.reason??runtime);
            var a=j.claimActivity;
            if(a!=null)Console.WriteLine(!a.available?"  等待完整的进程计数器":
                a.observedSeconds<60?"  空闲检测采样 "+a.observedSeconds+"/60 秒":
                String.Format("  最近 60 秒均值  单核 CPU {0}%  GPU {1}%  读写 {2} KB/s",a.cpuPercent,a.gpuPercent,a.ioKBps));
        }
        static void PrintPush(PushView group)
        {
            Console.WriteLine("{0}  {1}  {2}/{3}  {4}  v{5}",group.id,group.push.title,group.members.Count(m=>m.result!=null),
                group.members.Count,group.paused?"已暂停":group.outcome??"等待实验",group.revision);
            foreach(var e in group.events)Console.WriteLine("  {0}  {1}  {2}  {3}",e.id,e.kind,e.state,e.detail);
        }
        static int Print(Reply r)
        {
            if(json) Console.WriteLine(Common.Json(r));
            else
            {
                if(!String.IsNullOrEmpty(r.message)) Console.WriteLine(r.message);
                if(r.currentThreadId!=null)Console.WriteLine(r.currentThreadId);
                if(r.targets!=null)foreach(var t in r.targets)
                    Console.WriteLine("{0}  {1}{2}  {3}",t.id,t.isDefault?"[默认] ":t.favorite?"[收藏] ":"",t.title,t.cwd);
                if(r.cursor!=null)Console.WriteLine("下一页 --cursor "+r.cursor);
                if(r.pushView!=null)PrintPush(r.pushView);
                if(r.pushes!=null)foreach(var p in r.pushes)PrintPush(p);
                if(r.nextOffset.HasValue)Console.WriteLine("下一页 --offset "+r.nextOffset);
                if(r.mode=="demo") Console.WriteLine("[个人体验队列 · CUDA 已禁用]");
                if(r.block!=null) Console.WriteLine(r.block);
                if(r.update!=null && r.tasks==null){
                    var u=r.update;
                    if(u.service==null)Console.WriteLine("本机版本 v"+u.client);
                    else Console.WriteLine("调度服务 v{0}  ·  桌面 v{1}  ·  {2}",u.service,u.desktop,u.managed?u.phase:"独立运行");
                    if(u.target!=null)Console.WriteLine("v{0}  {1}  {2}",u.target,Labels.Time(u.due),u.message??u.notes);
                    if(u.history!=null){
                        Console.WriteLine("历史更新");
                        foreach(var entry in u.history)
                            Console.WriteLine("v{0}  {1}\n{2}",entry.version,entry.date,entry.notes);
                    }
                }
                if(r.usage!=null)
                {
                    var u=r.usage;
                    Console.WriteLine("{0}  ·  北京时间  ·  记录始于 {1}",r.user,u.started);
                    if(u.warning!=null) Console.WriteLine(u.warning);
                    Console.WriteLine("日期           GPU 活跃秒数     队列占用秒数");
                    foreach(var day in u.days) Console.WriteLine("{0}  {1,14:0.###}  {2,14:0.###}",day.date,day.activeSeconds,day.queueSeconds);
                    if(u.days.Count==0) Console.WriteLine("所选时段暂时没有用量记录。");
                }
                if(r.gpu!=null)
                {
                    var g=r.gpu;
                    if(g.error!=null) Console.WriteLine(g.error);
                    else
                    {
                        var load=g.gpuUtilization.HasValue?g.gpuUtilization+"%":"—";
                        Console.WriteLine("{0}  GPU 利用率 {1}  显存 {2}/{3} MiB",g.name,load,g.usedMiB,g.totalMiB);
                        if(g.averagePercent.HasValue)Console.WriteLine("整卡 {0} 秒均值 {1}%",g.windowSeconds,g.averagePercent);
                        if(g.counterWarning!=null) Console.WriteLine(g.counterWarning);
                        if(g.observing>0) Console.WriteLine("采样中，候选进程数 "+g.observing);
                        foreach(var p in g.outside) Console.WriteLine((r.mode=="probe"?"持续计算（未比对队列）":"疑似队列外计算")+"  {0}  {1}  PID {2}  {3} 秒进程均值 {4}%",p.user,p.program,p.pid,p.observedSeconds,p.averagePercent);
                        if(r.monitorCandidates!=null)foreach(var p in r.monitorCandidates)
                            Console.WriteLine("候选持续计算进程  {0}  {1}  PID {2}",p.user,p.program,p.pid);
                        foreach(var p in g.unmeasured)if(r.monitorCandidates==null || !r.monitorCandidates.Any(c=>c.pid==p.pid && c.instance==p.instance))
                            Console.WriteLine("暂未判定  {0}  {1}  PID {2}",p.user,p.program,p.pid);
                    }
                }
                if(r.candidates!=null) foreach(var p in r.candidates)
                    Console.WriteLine("本人可认领    {0}    PID {1}    会话 {2}    {3}    60 秒 GPU 均值 {4:0.##}%",p.program,p.pid,p.sessionId,p.gpuType,p.processAveragePercent);
                if(r.personalQueue!=null && (r.tasks!=null || r.personalQueue.paused)){
                    var p=r.personalQueue;
                    Console.WriteLine("个人队列 {0}/{1}  {2}  异常保留到期后{3}",p.count,p.limit,
                        p.paused?"已暂停补位":"自动补位",p.continueOnFailure?"继续后续实验":"暂停后续实验");
                }
                if(r.task!=null) PrintTask(r.task);
                if(r.command!=null) Console.WriteLine("工作目录  {0}\n命令版本  {1}\n实验命令  {2}",r.cwd,r.revision,r.commandLine);
                if(r.tasks!=null)
                {
                    if(!r.tasks.Any(j=>j.Active)) Console.WriteLine(r.personalQueue!=null && r.gpu==null?"个人队列为空。":"当前没有运行或排队的实验。");
                    foreach(var j in r.tasks.Where(j=>j.Active)) PrintTask(j);
                    if(r.tasks.Any(j=>!j.Active)) Console.WriteLine("最近记录");
                    foreach(var j in r.tasks.Where(j=>!j.Active).Take(8)) PrintTask(j);
                }
                if(r.log!=null) Console.WriteLine(r.log);
                if(r.ok && r.update==null && r.task==null && r.tasks==null && r.gpu==null && r.log==null && r.usage==null) Console.WriteLine("操作成功。");
            }
            if(r.ok) return 0;
            switch(r.code)
            {
                case "already_queued":case "personal_full":return 3;
                case "wait_timeout":return 124;
                case "unavailable":return 4;
                case "denied":return 5;
                default:return 2;
            }
        }
        static int Wait(string id,int seconds,bool turn=false)
        {
            var watch=Stopwatch.StartNew();
            long offline=-1;
            while(true)
            {
                var r=Wire.Query("get",id);
                if(!r.ok && (r.code=="unavailable" || r.code=="stopping" || r.code=="maintenance")){
                    if(offline<0)offline=watch.ElapsedMilliseconds;
                    if(watch.ElapsedMilliseconds-offline<30000 && (seconds==0 || watch.Elapsed.TotalSeconds<seconds)){
                        Thread.Sleep(350);continue;
                    }
                }
                if(!r.ok) return Print(r);
                offline=-1;
                if(turn && r.task.InSlot) return Print(r);
                if(r.task.NeedsAttention || (r.task.personal && r.task.Waiting && r.personalQueue!=null && r.personalQueue.paused))
                {
                    Print(r);
                    return r.task.exitCode.GetValueOrDefault()!=0?r.task.exitCode.Value:125;
                }
                if(!r.task.Active)
                {
                    Print(r);
                    return r.task.status=="released"?0:(r.task.exitCode??125);
                }
                if(seconds>0 && watch.Elapsed.TotalSeconds>=seconds)
                {
                    var error=Reply.Fail("wait_timeout","等待超时，任务仍保留在队列中。");
                    error.task=r.task;
                    return Print(error);
                }
                Thread.Sleep(1000);
            }
        }

        [STAThread]
        static int Main(string[] argv)
        {
            // Every versioned UI, MCP, terminal and worker keeps its own directory alive.
            using(var lease=Common.InstallRoot==null?null:File.Open(Common.Exe,FileMode.Open,FileAccess.Read,FileShare.Read))
                return Run(argv);
        }
        static int Run(string[] argv)
        {
            try
            {
                if(argv.Length==1 && argv[0]=="service")
                {
                    ServiceBase.Run(new QueueService());return 0;
                }
                int split=Array.IndexOf(argv,"--");
                var a=argv.Take(split<0?argv.Length:split).ToList();
                var command=split<0?new string[0]:argv.Skip(split+1).ToArray();
                Common.Demo=a.Remove("--demo"); json=a.Remove("--json");
                string op=a.Count==0?"ui":a[0].ToLowerInvariant();
                if(a.Count>0) a.RemoveAt(0);
                if(op=="__host")return Host.Managed();
                if(op=="push-worker" && a.Count==2)return CodexDelivery.Run(a[0],a[1]);
                if(op=="worker" && a.Count==1) return Worker.Run(a[0]);
                if(op=="terminal" && a.Count==1) return OutputConsole.Run(a[0]);
                if(op=="ui")
                {
                    bool usageFirst=a.Remove("--usage");
                    bool restore=a.Remove("--restore");
                    Empty(a);
#if DESKTOP
                    Native.SetProcessDPIAware(); Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using(var board=new Board(usageFirst,Common.Demo,restore))board.RunDesktop();
#else
                    if(restore)throw new Problem("invalid","请使用桌面入口。");
                    string app=Path.Combine(Common.InstallRoot??Common.AppDir,Common.ProductName+".exe");
                    using(Process.Start(new ProcessStartInfo(app,"ui"+(usageFirst?" --usage":"")+(Common.Demo?" --demo":""))
                        {UseShellExecute=false})) {}
#endif
                    return 0;
                }
                if(op=="mcp" && a.Count==0 && split<0 && !json)return Mcp.Run();
                Console.OutputEncoding=new UTF8Encoding(false);
                if(split>=0 && op!="run" && op!="submit" && op!="edit") throw new Problem("invalid","只有 submit、run 和 edit 接受实验命令。");
                switch(op)
                {
                    case "help":case "-h":case "--help": Console.WriteLine(Help); return 0;
                    case "serve":
                        Empty(a);
                        if(!Common.Demo) throw new Problem("invalid","请以管理员身份安装正式服务，或用 gpuq --demo serve。");
                        if(Common.Elevated()) throw new Problem("elevation","请使用普通用户终端启动个人体验队列。");
                        using(var exit=new ManualResetEvent(false))
                        using(var host=new Host())
                        {
                            Console.CancelKeyPress+=(s,e)=>{e.Cancel=true;exit.Set();};
                            Console.WriteLine("个人体验调度器运行中。CUDA 已禁用。按 Ctrl+C 停止。");
                            exit.WaitOne();return 0;
                        }
                    case "agent-targets":
                        if(a.Remove("--current")){
                            Empty(a);
                            return Print(new Reply{currentThreadId=AgentTargets.CurrentId()});
                        }
                        string search=Pop(a,"--search"),cursor=Pop(a,"--cursor"),exact=Pop(a,"--target");
                        int pageSize=Number(a,"--limit",-1,32);
                        bool saved=a.Remove("--saved");Empty(a);
                        if(pageSize==0 || (exact!=null && (search!=null || cursor!=null || pageSize>0)))
                            throw new Problem("invalid","每页 1 至 32 项。按 UUID 查询时请移除搜索和翻页参数。");
                        return Print(AgentTargets.List(search,cursor,exact,saved,Math.Max(0,pageSize)));
                    case "agent-bind":
                        bool unset=a.Remove("--remove"),primary=a.Remove("--default");
                        if(a.Count!=1 || (unset && primary))throw new Problem("invalid","请指定会话 UUID 和一种绑定操作。");
                        return Print(AgentTargets.Bookmark(a[0],!unset,primary));
                    case "push-create":case "push-update":
                        if(a.Count!=1)throw new Problem("invalid","请指定推送 JSON 文件。");
                        var settings=Common.Parse<Dictionary<string,object>>(File.ReadAllText(a[0],Common.Utf8));
                        if(settings==null)throw new Problem("invalid","推送内容不能为空。");
                        return Print(McpTools.PushOperation("gpu_"+op.Replace('-','_'),settings));
                    case "push-list":
                        int offset=Number(a,"--offset",0,1000000);
                        if(a.Count>1)throw new Problem("invalid","请指定一个推送编号。");
                        return Print(Wire.Call(new Request{op=op,id=a.FirstOrDefault(),offset=offset}));
                    case "push-cancel":case "push-preview":case "push-retry":
                        bool duplicate=op=="push-retry" && a.Remove("--confirm-duplicate");
                        if(a.Count!=(op=="push-cancel"?1:2) || a.Any(id=>!Common.ValidId(id)))throw new Problem("invalid","请检查推送编号和消息编号。");
                        return Print(Wire.Call(new Request{op=op,id=a[0],ticketId=a.ElementAtOrDefault(1),confirmDuplicate=duplicate}));
                    case "push-test":
                        if(!a.Remove("--confirm") || a.Count!=1)throw new Problem("invalid","请使用 --confirm 确认向指定会话发送一条测试消息。");
                        return Print(Wire.Call(new Request{op=op,target=a[0]}));
                    case "claim":
                        int pid=Number(a,"--pid",0,Int32.MaxValue);
                        string job=Pop(a,"--job"),title=Pop(a,"--name"),stamp=Pop(a,"--instance");
                        int minutes=Number(a,"--minutes",0,525600);
                        var claimMail=Notifications(a);
                        var claimPush=McpTools.ReadPush(Pop(a,"--push"));
                        if(job!=null && claimPush!=null)throw new Problem("invalid","绑定已有任务请通过 push-create 单独配置推送。");
                        if(job!=null && claimMail!=null)throw new Problem("invalid","绑定已有任务时沿用原邮件提醒。");
                        Empty(a);
                        if(pid<1 || (job!=null && (!Common.ValidId(job) || title!=null || minutes!=0)) ||
                            (job==null && String.IsNullOrWhiteSpace(title)))
                            throw new Problem("invalid","请指定 --pid 和 --name 新实验名，或 --pid 和 --job 本人的任务编号。");
                        if(stamp==null)
                        {
                            var state=Wire.Query("status");
                            if(!state.ok) return Print(state);
                            var candidate=state.candidates==null?null:state.candidates.FirstOrDefault(p=>p.pid==pid);
                            if(candidate==null) throw new Problem("not_candidate","未发现本人可认领的 GPU 进程，单进程须采满 60 秒且 GPU 均值达标，请核对 status 中的 candidates。");
                            stamp=candidate.instance;
                        }
                        return Print(Wire.Call(new Request{op="adopt",id=job,pid=pid,instance=stamp,name=title,minutes=minutes,notify=claimMail,push=claimPush}));
                    case "command":case "edit":
                        int rev=op=="edit"?Number(a,"--revision",-1,Int32.MaxValue):-1;
                        if(a.Count!=1 || !Common.ValidId(a[0])) throw new Problem("bad_id","请指定有效任务编号。");
                        return Print(Submitter.Command(a[0],op=="edit"?command:null,rev<0?(int?)null:rev));
                    case "submit-batch":
                        if(a.Count!=1)throw new Problem("invalid","请提供一个包含 tasks 的 JSON 文件。");
                        var batch=Common.Parse<Dictionary<string,object>>(File.ReadAllText(a[0],Common.Utf8));
                        if(batch==null)throw new Problem("invalid","批次必须是包含 tasks 的 JSON 对象。");
                        return Print(McpTools.SubmitBatch(batch));
                    case "queue":
                        bool stopQueue=a.Remove("--pause"),startQueue=a.Remove("--resume");
                        string onFailure=Pop(a,"--on-failure");Empty(a);
                        if((stopQueue && startQueue) || (onFailure!=null && onFailure!="pause" && onFailure!="continue"))
                            throw new Problem("invalid","请选择 --pause 或 --resume，--on-failure 可设为 pause 或 continue。");
                        return Print(Wire.Call(new Request{op="personal-queue",queuePaused=stopQueue||startQueue?(bool?)stopQueue:null,
                            continueOnFailure=onFailure==null?null:(bool?)(onFailure=="continue")}));
                    case "move-to":
                        int position;
                        if(a.Count!=2 || !Common.ValidId(a[0]) || !Int32.TryParse(a[1],out position) || position<1)
                            throw new Problem("invalid","请指定任务编号和从 1 开始的个人位置。");
                        return Print(Wire.Call(new Request{op=op,id=a[0],position=position}));
                    case "submit":case "run":
                        string name=Pop(a,"--name"); string cwd=Pop(a,"--cwd");
                        int mins=Number(a,"--minutes",0,525600);
                        var notify=Notifications(a);
                        var push=McpTools.ReadPush(Pop(a,"--push"));
                        if(op=="submit" && a.Remove("--manual"))
                        {
                            Empty(a);
                            if(split>=0 || cwd!=null) throw new Problem("invalid","自行启动不接受命令或工作目录。");
                            return Print(Wire.Call(new Request{op="submit",kind="manual",name=name,minutes=mins,notify=notify,push=push}));
                        }
                        int limit=op=="run"?Number(a,"--timeout",0,31536000):0;
                        bool showTerminal=!a.Remove("--no-terminal");
                        var extras=new List<string>();
                        while(a.Contains("--env")) extras.Add(Pop(a,"--env"));
                        Empty(a);
                        var r=Submitter.Submit(name,cwd,command,mins,extras,notify,showTerminal,null,push);
                        if(!r.ok || op=="submit") return Print(r);
                        if(!json) PrintTask(r.task);
                        return Wait(r.task.id,limit);
                    case "usage":
                        int year=Number(a,"--year",0,9999);Empty(a);
                        return Print(Wire.Call(new Request{op="usage",year=year}));
                    case "status":case "pause":case "resume":
                        Empty(a);return Print(Wire.Query(op));
                    case "updates":
                        Empty(a);
                        if(Common.ReadOnly())return Print(new Reply{mode="readonly",update=ReleaseNote.Local()});
                        var update=Wire.Call(new Request{op="status",activeOnly=true,updateDetails=true,includeReleases=true,clientVersion=BuildVersion.Value});
                        if(!update.ok)return Print(update);
                        return Print(new Reply{user=update.user,mode=update.mode,block=update.block,update=update.update});
                    case "get":case "wait":case "logs":case "cancel":
                    case "start":case "finish":case "move-last":case "hold":case "unhold":
                    case "pause-task":case "resume-task":case "extend":case "freeze":case "unfreeze":
                        bool confirmStop=(op=="pause-task" || op=="freeze") && a.Remove("--confirm-stop");
                        bool turn=op=="wait" && a.Remove("--turn");
                        int timeout=op=="wait"?Number(a,"--timeout",0,31536000):0;
                        int lines=op=="logs"?Number(a,"--lines",80,5000):0;
                        if(a.Count!=1 || !Common.ValidId(a[0])) throw new Problem("bad_id","请指定有效任务编号。");
                        if(op=="wait") return Wait(a[0],timeout,turn);
                        if(op=="logs")
                        {
                            if(lines==0) throw new Problem("invalid","行数应大于零。");
                            if(!File.Exists(Common.LogPath(a[0]))) throw new Problem("no_log","尚无本账号的日志。");
                            return Print(new Reply {log=Common.Tail(a[0],lines)});
                        }
                        return Print(Wire.Call(new Request{op=op,id=a[0],confirmStop=confirmStop}));
                    case "probe":
                        int duration=Number(a,"--seconds",60,1800);
                        int threshold=Number(a,"--threshold",10,100);
                        string csv=Pop(a,"--csv");Empty(a);
                        return Print(Probe.Run(duration,threshold,csv));
                    default:throw new Problem("invalid","未知命令，请使用 gpuq help。");
                }
            }
            catch(Problem ex) {return Print(Reply.Fail(ex.Code,ex.Message));}
            catch(Exception ex) {return Print(Reply.Fail("error",Common.Clean(ex.Message,400)));}
        }
    }
}
