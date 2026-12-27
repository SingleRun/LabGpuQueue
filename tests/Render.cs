using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using Microsoft.Web.WebView2.Core;

namespace LabQueue
{
    internal partial class BoardSync
    {
        static string directory;
        [DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd,IntPtr dc,uint flags);
        static void SaveWindow(string file)
        {
            using(var bitmap=new Bitmap(form.Width,form.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb)){
                using(var graphics=Graphics.FromImage(bitmap)){
                    var dc=graphics.GetHdc();
                    try {
                        if(!PrintWindow(form.Handle,dc,2))throw new Exception("Cannot capture full board window");
                    }finally{graphics.ReleaseHdc(dc);}
                }
                bitmap.Save(Path.Combine(directory,file+".png"),System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        static string Key(DateTime d){return d.ToString("yyyy-MM-dd");}
        static async Task Show(Reply r)
        {
            Core.PostWebMessageAsJson(json.Serialize(new {type="snapshot",data=r}));
            await Task.Delay(230);
        }
        static async Task Save(string file)
        {
            await Js("document.querySelector('.toast button')?.click();document.activeElement?.blur()");
            await Task.Delay(320);
            using(var target=File.Create(Path.Combine(directory,file+".png"))){
                await Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,target);
            }
            Console.WriteLine("Captured "+file+" "+await Js("[innerWidth,innerHeight,document.querySelector('main').scrollWidth,document.querySelector('main').clientWidth]"));
        }
        static async Task CheckCommandLayout(string file)
        {
            await Save(file);
            Check(await Js(@"(()=>{
                const d=document.querySelector('dialog'),cmd=d.querySelector('.command-details div:last-child code'),
                    log=d.querySelector('pre'),actions=d.querySelector('.detail-actions'),body=d.querySelector('.detail-body');
                const logTop=log.scrollTop,bodyTop=body.scrollTop;
                cmd.scrollTop=cmd.scrollHeight;
                return cmd.scrollTop>0 && cmd.scrollWidth<=cmd.clientWidth+1 && log.scrollTop===logTop &&
                    body.scrollTop===bodyTop && log.clientHeight>=105 && log.scrollHeight>log.clientHeight &&
                    log.getBoundingClientRect().bottom<=actions.getBoundingClientRect().top &&
                    actions.getBoundingClientRect().bottom<=d.getBoundingClientRect().bottom &&
                    d.getBoundingClientRect().bottom<=innerHeight && d.scrollWidth<=d.clientWidth+1;
            })()")=="true",file+" scrolls a long command independently with the personal log and actions in view");
        }
        static async Task CheckReleaseViews(Reply r,string launcher)
        {
            var history=Cli("updates").update.history;
            var current=history[1].version;
            var release=history[0];
            var original=form.ClientSize;
            Core.PostWebMessageAsJson(json.Serialize(new {type="init",installed=true,version=current,releases=history.Skip(1).ToArray(),
                usageFirst=false,cwd=@"D:\Experiments\vision",machine="GPU-LAB-01",user="chen",demo=false,mcpPath=launcher}));
            var u=r.update=new UpdateView{managed=true,service=current,desktop=current,client=current,
                target=release.version,phase="scheduled",due="2026-12-25T18:00:00.000Z",notes=release.notes,noticeId="plan-a"};
            await Show(r);await WaitFor("[data-notice=scheduled]");
            Check(await Js(@"document.querySelector('.release-banner').innerText.includes('12 月 26 日 02:00') &&
                !!document.querySelector('.release-unread') && !document.querySelector('[data-nav=updates],dialog')")=="true",
                "a member receives a Beijing-time release preview without a modal or publishing controls");
            await Save("release-banner");
            await Click("[data-action=hide-notice]");await Show(r);
            Check(await Js("!document.querySelector('.release-banner') && !!document.querySelector('.release-unread')")=="true",
                "hiding a banner survives refresh without reading the release");
            u.noticeId="plan-b";await Show(r);
            await Click("[data-action=open-release]");
            await WaitFor(".edition-detail");
            Check(await Js(@"document.querySelector('.edition-state').innerText==='即将推送' &&
                document.querySelector('.edition-content').innerText.includes('排队顺序不变') &&
                !document.querySelector('.release-unread,[data-action=publish-release]') &&
                document.querySelectorAll('.edition[aria-current=true]').length===1")=="true",
                "a fresh publication opens its own notes, marks them read and preserves queue order");
            await Save("release-upcoming");
            await Click(".edition-list .edition:nth-of-type(2)");await Show(r);
            Check(await Js("document.querySelector('.edition-state').innerText==='当前版本' && document.querySelector('.edition-detail h2').textContent.includes('"+current+"')")=="true",
                "polling leaves the selected historical version in place");
            await Save("release-history");
            await Click("[aria-label=浅色模式]");await Save("release-light");await Click("[aria-label=深色模式]");
            await Click(".edition-list .edition");
            form.Size=form.MinimumSize;await Task.Delay(220);
            await Save("release-small");
            // The signed release notes may be overridden and can legitimately require scrolling.
            u.notes="版本动态与更新提醒\n查看预告 · 在队列页查看下次推送时间和对实验的影响。\n查看历史 · 在版本动态中回看当前版本和历史说明。\n支持 Agent 查询 · 重新连接 MCP 后，调用 gpu_status 并传入 includeReleases=true 可查看版本历史。";
            await Show(r);
            Check(await Js(@"document.querySelector('.edition-tip').getBoundingClientRect().bottom <=
                document.querySelector('.edition-detail').getBoundingClientRect().bottom+1")=="true",
                "the scheduled release impact fits with three changes at the minimum window size");
            u.notes="<img src=x onerror=alert(1)>"+new string('A',1600);await Show(r);
            Check(await Js(@"(()=>{const d=document.querySelector('.edition-detail'),l=document.querySelector('.edition-list');
                return d.scrollWidth<=d.clientWidth+1 && d.scrollHeight>d.clientHeight && l.scrollHeight>l.clientHeight &&
                d.innerText.includes('<img src=x') && !d.querySelector('img') && document.querySelector('main').scrollWidth<=document.querySelector('main').clientWidth+1})()")=="true",
                "long legacy notes render as plain text and both panes scroll independently in the smallest window");
            form.ClientSize=original;u.notes=release.notes;u.phase="waiting";await Show(r);
            Check(await Js("document.querySelector('.edition-state').innerText==='等待空闲'")=="true","a pending plan follows the live switch to waiting");
            u.waitingForIdle=true;r.block="等待实验释放名额";await Show(r);await Click("[data-nav=queue]");
            Check(await Js("!!document.querySelector('[data-notice=waiting]') && !document.querySelector('.banner.warn')")=="true",
                "the waiting banner replaces only the duplicate update dispatch message");
            u.waitingForIdle=false;r.block="保存队列失败";await Show(r);
            Check(await Js("document.querySelector('.banner.warn').innerText.includes('保存队列失败')")=="true",
                "a simultaneous storage failure is still visible while an update waits");
            r.block=null;await Click("[data-action=open-release]");u.phase="cancelled";await Show(r);
            Check(await Js("!document.querySelector('[data-release^=plan],.release-unread') && document.querySelector('.edition-state').innerText==='当前版本'")=="true",
                "withdrawing a selected update returns to the current version");
            await Click("[data-nav=queue]");u.phase="completed";u.desktop=u.target;u.restart=true;await Show(r);
            await TextButton(".release-banner button","稍后");await Click("[data-nav=releases]");
            Check(await Js("!!document.querySelector('[data-action=restart-board]') && !document.querySelector('[data-nav=updates]')")=="true",
                "a deferred restart remains available in the member release view");
            await Click("[data-nav=queue]");
            u.restart=false;u.service=u.client=u.desktop;
            Core.PostWebMessageAsJson(json.Serialize(new {type="init",installed=true,version=u.client,releases=history,
                usageFirst=false,cwd=@"D:\Experiments\vision",machine="GPU-LAB-01",user="chen",demo=false,mcpPath=launcher}));
            await Show(r);await WaitFor("[data-notice=completed]");
            await Click("[data-action=open-release]");await Click("[data-nav=queue]");await Show(r);
            Check(await Js("!document.querySelector('.release-banner,.release-unread')")=="true",
                "reading a completed release clears both the post-update banner and the dot");
            r.update=null;await Show(r);
        }
        static async Task Render(string output)
        {
            directory=Directory.CreateDirectory(output).FullName;
            ((Timer)typeof(Board).GetField("tick",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(form)).Stop();
            await Task.Delay(450);
            // Exercise navigation without requesting real snapshots over the demo pipe.
            var receive=typeof(Board).GetMethod("Receive",BindingFlags.Instance|BindingFlags.NonPublic);
            var handler=(EventHandler<CoreWebView2WebMessageReceivedEventArgs>)Delegate.CreateDelegate(
                typeof(EventHandler<CoreWebView2WebMessageReceivedEventArgs>),form,receive);
            Core.WebMessageReceived-=handler;
            EventHandler<CoreWebView2WebMessageReceivedEventArgs> historyPreview=(sender,args)=>{
                var packet=json.Deserialize<DesktopAction>(args.WebMessageAsJson);
                if(packet.op=="command-history")Core.PostWebMessageAsJson(json.Serialize(new {
                    type="reply",seq=packet.seq,data=new {ok=true,commandHistory=new[]{
                        @"D:\Anaconda3\python.exe train.py --epochs 20","python train.py --epochs 10","python evaluate.py"}}}));
            };
            Core.WebMessageReceived+=historyPreview;
            const string launcher=@"C:\Program Files\LabGpuQueue\gpuq.exe";
            Core.PostWebMessageAsJson(json.Serialize(new {type="init",usageFirst=false,cwd=@"D:\Experiments\vision",machine="GPU-LAB-01",user="chen",demo=false,mcpPath=launcher}));
            var r=new Reply{mode="service",pauseMinutes=20,renewWindowMinutes=5,defaultPauseMinutes=20,defaultRenewWindowMinutes=5,user="LAB\\chen",admin=true,tasks=new List<TaskInfo>(),
              gpu=new Card{name="NVIDIA GeForce RTX 4090",uuid="GPU-test",totalMiB=24564,usedMiB=10860,utilization=78,
                nvidiaUtilization=34,utilizationSource="windows",utilizationSeconds=3,averagePercent=84.6,
                temperature=63,powerWatts=286,windowSeconds=60,thresholdPercent=10}};
            var now=DateTime.UtcNow;
            string[] names={"图像检索 · 基线模型复现","目标检测 · 输入分辨率消融","多模态对齐 · 第二轮训练","语义分割 · 验证集推理"};
            for(int i=0;i<4;i++)
                r.tasks.Add(new TaskInfo {pauseMinutes=20,renewWindowMinutes=5,kind=i==2?"manual":"command",id="e2344577a12f332"+i,name=names[i],user="LAB\\"+new[]{"chen","lin_x","yuting","zhang"}[i],
                    status=i==0?"running":"queued",mine=i==0,position=i==0?(int?)null:i,
                    submittedAt=now.AddMinutes(-126+i*25).ToString("o"),startedAt=i==0?now.AddMinutes(-94).ToString("o"):null});
            var usage=new UsageReport{today=Key(now.AddHours(8)),started=Key(now.AddHours(8).AddDays(-520))};
            var rand=new Random(1221);
            for(int i=0;i<520;i++)
            {
                var day=now.AddHours(8).Date.AddDays(-i);
                int weekday=(int)day.DayOfWeek;
                bool weekend=weekday==6 || weekday==0;
                bool vacation=(i>=136 && i<=153) || (i>=244 && i<=252);
                if(i!=0 && (rand.NextDouble()<(weekend?.7:.26) || vacation)) continue;
                double active=i==0?5721:Math.Round(125+Math.Pow(rand.NextDouble(),1.65)*42000);
                usage.days.Add(new UsageDay{date=Key(day),activeSeconds=active,queueSeconds=active+rand.Next(240,2900)});
            }
            r.usage=usage;
            r.mail=new MailView{enabled=true,bound=true,address="chen***@example.edu",sender="lab@bjut.edu.cn"};
            await Show(r);
            await WaitFor("[data-mode=service] .jobs-table");
            Check(await Js("document.querySelector('[data-metric=gpu] strong').textContent==='78%' && document.querySelector('.device-average').textContent.includes('84.6%')")=="true",
                "board shows Windows card load and a separately labeled rolling mean");
            Check(await Js("!document.querySelector('[data-metric=nvidia]') && document.querySelector('[data-metric=gpu] label').innerText==='GPU 利用率' && document.querySelector('[data-metric=gpu]').title.includes('任务管理器')")=="true",
                "primary GPU metric is labeled clearly and explains its engine source");
            Core.PostWebMessageAsJson(json.Serialize(new {type="meter",uuid="GPU-test",at=DateTime.UtcNow.ToString("o"),load=92}));
            await Wait("document.querySelector('[data-metric=gpu] strong').textContent==='92%'");
            r.gpu.nvidiaUtilization=58;
            await Show(r);
            Check(await Js("document.querySelector('[data-metric=gpu] strong').textContent==='92%' && document.querySelector('.deviceLive').textContent.includes('近 1 秒')")=="true",
                "full queue refresh does not replace a fresh one-second reading");
            await Click("[data-nav=performance]");
            Check(await Js("document.querySelector('[data-metric=nvidia] strong').textContent==='58%' && document.querySelector('[data-metric=nvidia]').title.includes('GPU-Util')")=="true",
                "NVIDIA GPU-Util is available on the performance page");
            await Click("[data-nav=queue]");
            await Save("dark");
            var normalSize=form.ClientSize;
            var privateNames=new[]{"图像检索 · 学习率对照","图像检索 · 更换损失函数","验证集推理 · 高分辨率","特征可视化","消融实验 · 无预训练","最终评估"};
            r.personalQueue=new PersonalQueueView{count=6,limit=50,available=44};
            for(int i=0;i<privateNames.Length;i++)
                r.tasks.Add(new TaskInfo{id="a12345678901234"+i,name=privateNames[i],kind=i==3?"manual":"command",user=r.user,
                    mine=true,personal=true,personalPosition=i+1,status=i==2?"held":"queued",submittedAt=now.ToString("o")});
            await Show(r);
            await WaitFor(".personal-row");
            Check(await Js("document.querySelectorAll('.personal-row').length===4 && document.querySelectorAll('.jobs-table tbody tr').length===4")=="true",
                "private rows collapse after four without changing the public count");
            await Click("[data-action=jump-personal]");
            await Save("personal-queue");
            var drag=await BeginQueueDrag(2,3);
            await Save("personal-drag");
            await EndQueueDrag(drag,true);
            await Click("[data-action=expand-personal]");
            await Wait("document.querySelectorAll('.personal-row').length===6");
            await Js("document.querySelector('main').scrollTop=0");
            await Click("[data-action=batch-submit]");
            await Fill("name","图像检索 · 学习率对照");await Fill("command","python train.py --lr 0.001");
            await Click(".add-experiment");
            await Fill("name","图像检索 · 更换损失函数");await Fill("command","python train.py --loss charbonnier");
            await Click("[name=notify-ready]");
            await Save("batch-submit");
            form.Size=form.MinimumSize;
            await Save("batch-small");
            Check(await Js(@"[...document.querySelectorAll('dialog,.batch-nav,.batch-edit,.batch-body,.personal,.personal-row,.jobs .panel-title')]
                .every(el=>el.scrollWidth<=el.clientWidth+1)")=="true","dual queue and batch editor fit the minimum window width");
            await Click("dialog .modal-head button");
            r.personalQueue=null;r.tasks.RemoveAll(j=>j.personal);
            await Show(r);
            form.Size=form.MinimumSize;
            await Save("board-small");
            Check(await Js(@"(()=>{const m=document.querySelector('.metrics'), cols=[...m.children];
                return cols.length===4 && m.scrollWidth<=m.clientWidth+1 && cols.every(c=>
                    c.scrollWidth<=c.clientWidth+1 && c.offsetTop===cols[0].offsetTop)})()")=="true",
                "all four GPU readings fit side by side at minimum window size");
            form.ClientSize=normalSize;
            await Click("[aria-label=浅色模式]");
            await Save("board");
            await Click("[aria-label=深色模式]");
            r.admin=false;await Show(r);
            await CheckReleaseViews(r,launcher);
            await Click("[data-action=open-agent]");
            await WaitFor("[data-page=agent] [data-guide=config]");
            Check(await Js(@"document.querySelector('[data-guide=config]').textContent==="+json.Serialize("codex mcp add lab_gpu_queue -- '"+launcher+"' mcp")+@" &&
                document.querySelector('.agent-check').textContent.includes('service') && document.querySelector('.agent-check').textContent.includes('LAB\\chen') &&
                document.querySelectorAll('.agent-tools dt').length===20 && !document.querySelector('[data-nav=updates],[data-nav=settings]')")=="true",
                "ordinary users can discover the MCP guide with launcher path, expected identity and all shared tools");
            await TextButton(".agent-topics button","提交并等待");
            await Save("agent");
            string copied=null;
            EventHandler<CoreWebView2WebMessageReceivedEventArgs> copyGuide=(sender,args)=>{
                var packet=json.Deserialize<DesktopAction>(args.WebMessageAsJson);
                if(packet.op!="copy-guide")return;
                copied=packet.guideText;
                Core.PostWebMessageAsJson(json.Serialize(new {type="reply",seq=packet.seq,data=new Reply()}));
            };
            Core.WebMessageReceived+=copyGuide;
            try{
                foreach(var item in new[]{"config","verify","example"}){
                    copied=null;
                    await Click("[data-copy="+item+"]");
                    await WaitFor(".toast");
                    Check(!String.IsNullOrEmpty(copied) && copied==json.Deserialize<string>(await Js("document.querySelector('[data-guide="+item+"]').textContent")),
                        "Agent copy action matches displayed "+item+" without touching the system clipboard");
                    await Click(".toast button");
                }
                Check(copied.Contains("gpu_submit") && copied.Contains("gpu_wait") && copied.Contains("原编号"),"Agent prompt explains how to wait without duplicate submission");
                await TextButton(".agent-topics button","修改运行中命令");
                await Click("[data-copy=example]");
                await WaitFor(".toast");
                Check(copied==json.Deserialize<string>(await Js("document.querySelector('[data-guide=example]').textContent")) &&
                    copied.Contains("pause-task") && copied.Contains("confirm_stop") && copied.Contains("canEditCommand=true") &&
                    copied.Contains("gpu_edit_command") && copied.Contains("等我决定"),
                    "desktop copies the running-command edit prompt with stop consent and no automatic restart");
                await Click(".toast button");
                await Click("[data-format=toml]");
                Check(await Js("document.querySelector('[data-guide=config]').textContent.startsWith('[mcp_servers.lab_gpu_queue]')")=="true","Codex config tab offers TOML");
                await Click("[data-format=json]");
                await Click("[data-copy=config]");
                Check(await Js(@"(()=>{const c=JSON.parse(document.querySelector('[data-guide=config]').textContent).mcpServers.lab_gpu_queue;
                    return c.command==="+json.Serialize(launcher)+@" && c.args.join(' ')==='mcp'})()")=="true" &&
                    copied==json.Deserialize<string>(await Js("document.querySelector('[data-guide=config]').textContent")),
                    "JSON configuration copies the fixed shared launcher with the mcp argument");
            }finally{Core.WebMessageReceived-=copyGuide;}
            await Click("[aria-label=浅色模式]");
            form.Size=form.MinimumSize;
            await Save("agent-small");
            Check(await Js(@"(()=>{const el=document.querySelector('[data-guide=config]'),s=getComputedStyle(el);
                return s.backgroundColor==='rgba(0, 0, 0, 0)' && el.scrollHeight<=el.clientHeight+1})()")=="true",
                "light mode shows the entire MCP configuration on the theme background");
            await Click(".agent-tools summary");
            Check(await Js(@"[...document.querySelectorAll('main,aside,.agent-step,.agent-snippet,.agent-tools,.agent-topics,.agent-heading,header')].every(c=>c.scrollWidth<=c.clientWidth+1)")=="true",
                "Agent guide, copy controls and expanded tools fit the smallest desktop width");
            form.ClientSize=normalSize;
            await Click("[aria-label=深色模式]");
            await Click("[data-nav=queue]");
            r.admin=true;
            await Show(r);await Click("[data-nav=settings]");
            await Save("pause-settings");
            await Click("[data-nav=queue]");
            var colors=new HashSet<string>();
            foreach(int temp in new[]{36,70,85}){
                r.gpu.temperature=temp;r.gpu.powerWatts=temp==36?45:300;
                await Show(r);
                await WaitFor(".chip[data-step='"+(temp==36?0:temp==70?15:30)+"']");
                colors.Add(await Js("document.querySelector('#face stop:nth-child(2)').getAttribute('stop-color')"));
                await Save("chip-"+temp);
            }
            Check(colors.Count==3,"cool, warm and hot readings use three distinct SVG face colors");
            if(Environment.GetEnvironmentVariable("GPUQ_CHIP_BENCH")=="1")await MeasureChip(r);
            r.gpu.temperature=63;r.gpu.powerWatts=286;
            await Show(r);
            await Click("nav [data-action=mail]");
            await Save("mail-personal");
            await TextButton(".mail-tabs button","全局发件邮箱");
            await Save("mail-admin");
            Check(await Js("document.querySelector('[name=mailSecret]').type==='password' && document.querySelector('[name=mailSecret]').value===''")=="true",
                "administrator can set but cannot retrieve the private SMTP credential");
            await Click(".modal-head button");
            await Click("[data-action=submit]");
            await Fill("name","图像分类 · 第一轮消融");
            await Fill("command","python train.py --epochs 40");
            await Click("[name=notify-finish]");
            await Click("[aria-label=上一条命令]");
            await Wait("document.querySelector('.command-history').innerText.includes('1 / 3')");
            await Save("command-history");
            await Save("submit");
            Check(await Js("document.querySelector('dialog').scrollWidth<=document.querySelector('dialog').clientWidth && !document.querySelector('[name=notify-cancelled]').checked")=="true",
                "mail checklist fits the submit dialog");
            await Click("[name=notify-ready]");
            await TextButton(".modes button","自行启动");
            await Save("manual");
            await Click(".modal-head button");
            await Click("[data-nav=usage]");
            await Save("usage");
            var size=form.ClientSize;
            form.Size=form.MinimumSize;
            await TextButton(".heat .segments button","队列占用");
            await Save("usage-small");
            form.ClientSize=size;
            await TextButton(".heat .segments button","GPU 活跃");
            r.usage=new UsageReport {today=usage.today,started=usage.today};
            await Show(r);
            await Save("usage-empty");
            r.usage=usage;
            await Click("[data-nav=queue]");
            r.gpu.outside.Add(new Outside {user="LAB\\wang",program="python.exe",pid=9876,averagePercent=25.8,observedSeconds=60,sessionId=4});
            await Show(r);
            await Save("warning");
            var person=r.tasks[1];
            await Click("[data-job='"+person.id+"'] .job-name");
            Check(await Js("!document.querySelector('.command-details,dialog pre') && document.querySelector('dialog').innerText.includes('仅提交者可见')")=="true",
                "even an administrator viewing another user's details sees neither the private command nor the log");
            await Click("dialog .modal-head button");
            person.mine=true;person.commandRevision=0;r.tasks[0].mine=false;
            r.user=person.user;r.admin=false;r.gpu.outside.Clear();
            await Show(r);
            string commandText=@"D:\Anaconda3\python.exe train.py --imgsz 640 --epochs 50";
            string commandLog="实验尚未开始。";
            EventHandler<CoreWebView2WebMessageReceivedEventArgs> commandPreview=(sender,args)=>{
                var packet=json.Deserialize<DesktopAction>(args.WebMessageAsJson);
                if(packet.id!=person.id)return;
                Reply data;
                if(packet.op=="logs")data=new Reply{log=commandLog};
                else if(packet.op=="read-command")data=new Reply{revision=0,cwd=@"D:\Experiments\vision",
                    commandLine=commandText};
                else return;
                Core.PostWebMessageAsJson(json.Serialize(new {type="reply",seq=packet.seq,data=data}));
            };
            Core.WebMessageReceived+=commandPreview;
            try{
                await Click("[data-job='"+person.id+"'] .job-name");
                await WaitFor(".detail-actions [data-action=edit-command]");
                await Wait("document.querySelector('dialog pre')?.innerText.includes('实验尚未开始')");
                await WaitFor("dl.command-details");
                await Save("edit-details");
                await Click("dialog .modal-head button");
                string originalCommand=commandText;
                commandText+=@" --data-root D:\Datasets\vision --batch-size 16 --num-workers 8 --device cuda:0 --use-amp"+
                    String.Concat(Enumerable.Range(1,18).Select(i=>" --dataset-"+i+@" data\validation\images_"+i+".json"))+
                    " --output-dir outputs/run_03 --seed 42";
                commandLog=String.Join("\n",Enumerable.Range(1,40).Select(i=>"验证进度  "+i+" / 40"));
                await Click("[data-job='"+person.id+"'] .job-name");
                await Wait("document.querySelector('dialog pre')?.innerText.includes('40 / 40') && document.querySelector('dl.command-details')");
                await CheckCommandLayout("command-long");
                form.Size=form.MinimumSize;
                await CheckCommandLayout("command-long-small");
                await Js("Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async text=>{window.copied=text}}})");
                await Click("[aria-label=复制实验命令]");
                Check(await Js("window.copied==="+json.Serialize(commandText))=="true","copy includes the entire command beyond the visible rows");
                await Js("navigator.clipboard.writeText=async()=>{throw new Error('denied')}");
                await Click("[aria-label=复制工作目录]");
                Check(await Js("window.getSelection().toString()==="+json.Serialize(@"D:\Experiments\vision"))=="true",
                    "when clipboard access is unavailable the complete working directory is selected");
                await Js("delete navigator.clipboard;delete window.copied");
                form.ClientSize=normalSize;
                await Click("dialog .modal-head button");
                commandText=originalCommand;
                await Click("[data-menu='"+person.id+"']");
                await WaitFor(".menu [data-action=edit-command]");
                await Save("waiting");
                await Click(".menu [data-action=edit-command]");
                await WaitFor("textarea[name=editCommand]");
                await Fill("editCommand",@"D:\Anaconda3\python.exe train.py --imgsz 640 --epochs 100");
                Check(await Js("!document.querySelector('dialog button[type=submit]').disabled")=="true",
                    "editing a pending command enables Save");
                await Save("edit-dialog");
                await Click("dialog .modal-head button");
            }finally{Core.WebMessageReceived-=commandPreview;}
            r.tasks.RemoveAt(0);
            person.status="paused";person.position=null;
            person.pauseUntil=DateTime.UtcNow.AddSeconds(274).ToString("o");
            r.tasks[1].position=1;r.tasks[2].position=2;
            await Show(r);
            await WaitFor(".reservation [data-action=extend]:enabled");
            await Save("pause-active");
            person.pauseCause="timed_out";person.commandRunning=true;person.attempt=1;
            person.timeLimitMinutes=60;person.runSince=now.AddHours(-1).ToString("o");
            await Show(r);
            await WaitFor(".reservation .reserve-cause");
            Check(await Js(@"document.querySelector('.reservation [data-action=resume-task]').title.includes('无上限') &&
                !document.querySelector('.reservation').innerText.includes('修改命令')")=="true",
                "live timeout explains unlimited resume and hides command editing");
            await Save("timeout-live");
            await Click(".reservation [data-action=freeze]");
            await WaitFor("dialog .confirm");
            Check(await Js(@"document.querySelector('.confirm').innerText.includes('立即终止命令及其子进程')")=="true",
                "early freeze warns before stopping a live timeout command");
            await TextButton("dialog .modal-actions button","返回");
            person.commandRunning=false;person.pauseCause="failed";person.runSince=null;person.exitCode=7;
            person.previousRunMs=3672000;
            await Show(r);
            Check(await Js(@"document.querySelector('.reservation').innerText.includes('退出码 7') &&
                document.querySelector('.reservation').innerText.includes('修改命令')")=="true",
                "failure recovery shows the exit code, personal log and edit action");
            await Save("failure-hold");
            form.Size=form.MinimumSize;
            await Click("[data-menu='"+person.id+"']");
            await Save("pause-small");
            Check(await Js(@"(()=>{const m=document.querySelector('.menu').getBoundingClientRect();
                return m.top>=0 && m.bottom<=innerHeight && m.right<=innerWidth &&
                  [...document.querySelectorAll('main,.reservation,.reserve-foot,.jobs-table')].every(el=>el.scrollWidth<=el.clientWidth+1)})()")=="true",
                "pause controls and expanded menu fit the minimum window");
            form.ClientSize=normalSize;
            await Js("window.dispatchEvent(new Event('resize'))");
            r.admin=true;person.pauseUntil=null;person.pauseCause=null;person.exitCode=null;
            person.timeLimitMinutes=null;person.previousRunMs=0;
            person.kind="manual";person.status="ready";person.position=null;
            person.readyUntil=now.AddMinutes(10).ToString("o");
            r.tasks[1].position=1;r.tasks[2].position=2;
            await Show(r);await Save("ready");
            var candidate=new Outside {user=r.user,program="python.exe",pid=24680,processAveragePercent=27,averagePercent=27,observedSeconds=60,sessionId=3,instance="abcd",attribution="token"};
            r.candidates=new List<Outside>{candidate,
                new Outside{user=r.user,program="MATLAB.exe",gpuType="C+G",processAveragePercent=22,pid=19001,instance="mat",sessionId=3},
                new Outside{user=r.user,program="browser.exe",gpuType="G",processAveragePercent=14,pid=19002,instance="gfx",sessionId=3}};
            r.gpu.observing=1;
            r.monitorCandidates=new List<Outside>{new Outside{user=@"LAB\other",program="python.exe",pid=12401,
                sessionId=4,instance="warm",candidateReason="warming_up",observedSeconds=36,averagePercent=99.25}};
            var qualified=r.candidates;r.candidates=new List<Outside>();
            await Show(r);
            await Click("[data-nav=outside]");
            Check(await Js(@"(()=>{
                const row=document.querySelector('.outside [data-process=candidate]');
                return row && row.innerText.includes('other') && row.cells[4].innerText==='99.25%' &&
                    !row.innerText.includes('36 / 60 秒') && row.cells[4].title.includes('36 / 60 秒') &&
                    row.innerText.includes('候选持续计算进程') && !row.querySelector('button') &&
                    document.querySelector('.outside .count').innerText==='0' &&
                    document.querySelector('.outside .panel-title').innerText.includes('候选 1');
            })()")=="true","shared board shows another user's sole candidate with a percentage, hover-only progress and no claim button");
            await Save("shared-candidate");
            r.monitorCandidates.Clear();r.gpu.observing=0;r.candidates=qualified;
            r.gpu.outside.AddRange(r.candidates);
            await Show(r);
            await Save("outside");
            await Click(".outside .link");
            await Save("claim");
            Check(await Js(@"(()=>{
                const d=document.querySelector('dialog[open]'),list=d.querySelector('select[name=candidate]');
                return list.options.length===4 && list.options[2].text.includes('混合') && list.options[2].text.includes('22%') &&
                    list.options[3].text.includes('图形') && d.innerText.includes('60 秒') && d.innerText.includes('100 KB/s') &&
                    document.querySelectorAll('[data-process=sustained]').length===3;
            })()")=="true","graphics and mixed PIDs share alert and claim eligibility, with the idle rule visible");
            await Click(".modal-head button");
            // A new claim has an editable name, unlike the existing reservation above.
            r.tasks.Clear();await Show(r);
            await Click(".outside .link");
            await Fill("minutes","45");
            await Click("[name=notify-ready]");
            await CheckEditor("name","去均值 Charbonnier训练");
            await Show(r);
            Check(await Js(@"document.querySelector('dialog[open] [name=name]')?.value==='去均值 Charbonnier训练' &&
                document.querySelector('[name=minutes]').value==='45' && document.querySelector('[name=notify-ready]').checked &&
                document.querySelector('[name=candidate]').value==='24680@abcd' && !document.querySelector('dialog [type=submit]').disabled")=="true",
                "refresh preserves the edited claim name, selected process, time limit and email reminder");
            await Click("dialog .modal-head [aria-label=关闭]");
            Check(await Js("!document.querySelector('dialog') && !!document.querySelector('[data-page=outside]')")=="true" && form.Visible,
                "the claim close button dismisses just the dialog");
            person.status="running";person.readyUntil=null;person.pid=19001;person.startedAt=now.ToString("o");
            person.claimActivity=new ClaimActivity{available=true,observedSeconds=33};
            r.tasks.Add(person);r.candidates.Clear();r.gpu.outside.Clear();await Show(r);
            await Click("[data-nav=queue]");await Click(".job-name");
            await WaitFor("[data-claim-activity]");
            Check(await Js("document.querySelector('[data-claim-activity]').innerText.includes('33 / 60')")=="true",
                "claimed experiment shows the sampling window before means are available");
            person.claimActivity=new ClaimActivity{available=true,observedSeconds=60,cpuPercent=0.8,gpuPercent=8,ioKBps=73.5};
            await Show(r);
            Check(await Js(@"[...document.querySelectorAll('[data-claim-activity] b')].map(b=>b.textContent).join(',')==='0.8%,8%,73.5 KB/s'")=="true",
                "claim detail receives all three rolling means while open");
            await Click(".modal-head button");
            r.mode="readonly";r.tasks.Clear();r.candidates=null;r.gpu.outside.Clear();
            r.usage=new UsageReport{today=usage.today,started=usage.today,days=new List<UsageDay>{usage.days[0]}};
            await Show(r);
            await Click("[data-nav=agent]");
            await Show(r);
            Check(await Js(@"document.querySelector('.app').dataset.page==='agent' &&
                [...document.querySelectorAll('.agent-tools dt')].map(c=>c.textContent).join(',')==='gpu_status,gpu_monitor' &&
                !document.querySelector('.agent-guide').textContent.includes('gpu_submit')")=="true",
                "read-only dashboard retains the Agent page across refresh and offers only monitoring tools");
            await Click("[data-nav=usage]");
            await Save("usage-live");
            await Click("[data-nav=monitor]");
            r.gpu.uuid="GPU-another";
            r.gpu.utilizationSource="nvidia";r.gpu.utilization=34;r.gpu.nvidiaUtilization=34;
            r.gpu.averagePercent=null;
            await Show(r);
            Check(await Js("document.querySelector('[data-metric=gpu] strong').textContent==='—' && !document.querySelector('[data-metric=nvidia]')")=="true",
                "a driver-only snapshot does not masquerade as Windows utilization");
            r.gpu.utilizationSource="windows";r.gpu.utilization=0;r.gpu.nvidiaUtilization=null;
            await Show(r);
            Check(await Js("document.querySelector('[data-metric=gpu] strong').textContent==='0%' && !document.querySelector('[data-trace=nvidia]')")=="true",
                "a missing driver value is distinct from an idle engine");
            await Click("[data-nav=performance]");
            Check(await Js("document.querySelector('[data-metric=nvidia] strong').innerText==='—'")=="true","missing driver value displays a dash on the performance page");
            await Click("[data-nav=monitor]");
            r.gpu.uuid="GPU-trend";r.gpu.averagePercent=84.6;
            r.gpu.outside.Add(candidate);
            var observing=new Outside{pid=12401,user=@"LAB\li",program="python.exe",sessionId=4,
                candidateReason="warming_up",observedSeconds=27,instance="b"};
            r.monitorCandidates=new List<Outside>{observing};
            var start=DateTime.UtcNow.AddSeconds(-60);
            for(int i=0;i<=60;i++){
                var at=start.AddSeconds(i).ToString("o");
                if(i%3==0){
                    r.gpu.sampledAt=at;r.gpu.utilization=80;
                    r.gpu.nvidiaUtilization=46+(int)(18*Math.Sin(i/4.0));
                    r.gpu.memoryBusyPercent=29+(int)(12*Math.Cos(i/3.4));
                    r.gpu.usedMiB=7500+(i/20)*1700;
                    Core.PostWebMessageAsJson(json.Serialize(new {type="snapshot",data=r}));
                }
                Core.PostWebMessageAsJson(json.Serialize(new {type="meter",uuid=r.gpu.uuid,at,load=80+(int)(15*Math.Cos(i/2.1))}));
            }
            await Wait("document.querySelector('[data-trace=busy] path[stroke]')?.getAttribute('d').split('L').length===21");
            Check(await Js(@"['windows','busy','mem'].map(k=>document.querySelector('[data-trace='+k+'] path[stroke]').getAttribute('d').split('L').length).join(',')==='61,21,21'")=="true",
                "three trend lines preserve independent GPU and memory sample rates");
            r.gpu.memoryBusyPercent=34;r.gpu.smClockMHz=2655;r.gpu.memoryClockMHz=10251;
            r.gpu.powerLimitWatts=350;r.gpu.performanceState="P2";r.gpu.powerLimited=false;r.gpu.thermalLimited=false;
            Check(await Js(@"document.querySelectorAll('.outside tbody tr').length===2 &&
                document.querySelector('[data-process=sustained] .badge').innerText==='持续计算' &&
                document.querySelector('[data-process=candidate] .badge').innerText==='候选持续计算进程' &&
                document.querySelector('[data-process=candidate] .badge').title.includes('27 / 60') &&
                !document.querySelector('.outside button') && !document.body.innerText.includes('NVIDIA 利用率')")=="true",
                "candidate and confirmed processes have distinct labels with no read-only claim control");
            await Save("monitor");
            SaveWindow("monitor-window");
            form.Size=form.MinimumSize;
            await Save("monitor-small");
            Check(await Js(@"[...document.querySelectorAll('.outside td,.legend,.trend .panel-title,main')].every(c=>c.scrollWidth<=c.clientWidth+1)")=="true",
                "all trend toggles and the candidate label fit a minimum-size window");
            form.ClientSize=normalSize;
            await Click("[data-toggle=mem]");
            await Js(@"(()=>{const el=document.querySelector('.plot'),r=el.getBoundingClientRect();el.dispatchEvent(new PointerEvent('pointermove',{clientX:r.right-2,bubbles:true}))})()");
            await WaitFor(".tooltip");
            Check(await Js("!document.querySelector('[data-trace=mem]') && !document.querySelector('.tooltip').innerText.includes('显存占比') && document.querySelectorAll('[data-trace]').length===2")=="true",
                "unchecking removes the curve, marker and hover entry");
            await Click("[data-nav=usage]");
            await Click("[data-nav=monitor]");
            Check(await Js("!document.querySelector('[data-toggle=mem]').checked && !document.querySelector('[data-trace=mem]')")=="true",
                "saved curve selection survives navigation");
            await Click("[data-toggle=busy]");await Click("[data-toggle=windows]");
            Check(await Js("!!document.querySelector('.trend-empty') && !document.querySelector('[data-trace]')")=="true","clearing all curves offers a visible recovery hint");
            await Click("[data-toggle=mem]");await Click("[data-toggle=windows]");await Click("[data-toggle=busy]");
            Check(await Js("document.querySelector('[data-trace=mem] path[stroke]').getAttribute('d').split('L').length===21")=="true","rechecking shows the original minute of history");
            r.monitorCandidates.Clear();observing.averagePercent=19.2;observing.candidateReason=null;r.gpu.outside.Add(observing);
            await Show(r);
            Check(await Js("document.querySelectorAll('[data-process=sustained]').length===2 && !document.querySelector('[data-process=candidate]')")=="true","a confirmed candidate moves in place without duplicating its PID");
            await Click("[data-nav=performance]");
            await Show(r);
            await WaitFor("[data-page=performance] [data-action=export-gpu]");
            Check(await Js("document.querySelector('.perf-values').innerText.includes('34%') && document.querySelector('.perf-values').innerText.includes('2655') && !document.querySelector('.kernel-results')")=="true",
                "performance page separates whole-device memory activity and kernel counters");
            await Save("performance");
            await TextButton(".analysis .segments button","按工作量估算");
            await Fill("work","10");await Fill("steps","100");await Fill("seconds","1");await Fill("traffic","5.04");
            await Wait("document.querySelector('.calc-results>div:last-child strong')?.innerText==='50%'");
            await Save("estimate");
            await Click("[data-nav=usage]");
            await Click("[data-nav=performance]");
            await Show(r);
            Check(await Js("document.querySelector('input[name=steps]')?.value==='100'")=="true","analysis inputs survive navigation and full refreshes");
            form.Size=form.MinimumSize;
            await Save("estimate-small");
            Check(await Js("document.querySelectorAll('.perf-monitor .perf-values>div').length===5 && [...document.querySelectorAll('.perf-monitor .perf-values>div')].every(c=>c.scrollWidth<=c.clientWidth+1)")=="true","all five analysis readings fit the minimum window");
            Check(await Js("document.querySelector('main').scrollWidth<=document.querySelector('main').clientWidth+1")=="true","estimator fits a minimum-size desktop window");
            await TextButton(".analysis .segments button","内核实测");
            var report="ID,Kernel Name,device__attribute_display_name,gpu__time_duration.sum,sm__cycles_active.avg.pct_of_peak_sustained_elapsed,"+
                "dram__bytes_read.sum,dram__bytes_write.sum,sm__pipe_tensor_cycles_active.avg.pct_of_peak_sustained_elapsed,"+
                "smsp__sass_thread_inst_executed_op_fadd_pred_on.sum,smsp__sass_thread_inst_executed_op_fmul_pred_on.sum,smsp__sass_thread_inst_executed_op_ffma_pred_on.sum\n"+
                ",,,nsecond,%,byte,byte,%,inst,inst,inst\n0,matmul_fp32,NVIDIA GeForce RTX 4090,1000,83.25,30000,20000,0,500000,500000,1000000\n";
            await Js("(()=>{const input=document.querySelector('input[type=file]'),transfer=new DataTransfer();transfer.items.add(new File(["+
                json.Serialize(report)+"],'kernels.csv'));input.files=transfer.files;input.dispatchEvent(new Event('change',{bubbles:true}))})()");
            await WaitFor(".kernel-results");
            Check(await Js("document.querySelector('.kernel-results').innerText.includes('50GB/s') && document.querySelector('.kernel-results').innerText.includes('3TFLOPS')")=="true",
                "WebView imports a local Nsight CSV, derives bandwidth and FP32 throughput");
            Check(await Js("!!document.querySelector('[data-action=export-kernels]:not(:disabled)') && document.querySelector('main').scrollWidth<=document.querySelector('main').clientWidth+1")=="true",
                "an imported report offers a separate analysis export in a compact window");
            await Save("kernel-small");
            form.ClientSize=normalSize;
            await Save("kernel");
            await Click("[aria-label=清除报告]");
            Check(await Js("!document.querySelector('.kernel-results')")=="true","clearing the report releases the kernel view");
            r.mode="service";await Show(r);
            Check(await Js("!!document.querySelector('[data-mode=service][data-page=performance] [data-action=export-gpu]')")=="true",
                "shared queue keeps the same performance tools");
            r.admin=true;
            r.update=new UpdateView{managed=true,phase="idle",service="1.3.0",desktop="1.3.0",client="1.3.0",clients=new[]{
                new ClientView{user="LAB\\chen",version="1.3.0",kind="desktop",session=1,pid=72,online=true},
                new ClientView{user="LAB\\lin_x",version="1.2.0",kind="tray",session=3,pid=73,online=true},
                new ClientView{user="LAB\\yuting",version="1.3.0",kind="mcp",session=4,pid=77,online=true}}};
            Core.PostWebMessageAsJson(json.Serialize(new {type="init",installed=true,usageFirst=false,user="chen",machine="GPU-LAB-01",demo=false}));
            await Show(r);await Click("[data-nav=updates]");
            await WaitFor("[data-action=choose-release]");
            Check(await Js("document.querySelector('[data-action=publish-release]').disabled && document.querySelector('input[value=desktop]').disabled && document.querySelectorAll('.client-list>div').length===3")=="true",
                "update page lists desktop, tray and MCP clients and gates publication on a signed package");
            await Save("updates");
            await Click("input[value=schedule]");await WaitFor("input[type=datetime-local]");
            form.Size=form.MinimumSize;await Task.Delay(240);
            Check(await Js("document.querySelector('main').scrollWidth<=document.querySelector('main').clientWidth+1")=="true","update page fits minimum window");
            form.ClientSize=normalSize;
            r.update.phase="waiting";r.update.target="1.4.0";r.update.notes="更新检查";await Show(r);
            await WaitFor(".planned");Check(await Js("document.querySelector('.planned').textContent.includes('撤回更新')")=="true","administrator can withdraw a waiting update");
            await Click("[data-nav=queue]");r.admin=false;r.update.restart=true;r.update.desktop="1.4.0";r.update.phase="completed";
            await Show(r);await WaitFor(".release-banner");
            Check(await Js("!document.querySelector('[data-nav=updates]') && document.querySelector('.release-banner').innerText.includes('立即重启')")=="true","ordinary account sees restart but no publishing controls");
            await TextButton(".release-banner button","稍后");await Show(r);
            Check(await Js("!document.querySelector('.release-banner')")=="true","deferring a release survives polling");
            string draft=json.Serialize(new{page="queue",year=0,compact=false,submit=new{draft=new{mode="command",name="恢复未提交实验",command="python demo.py",cwd=@"D:\LAB",limit="34",choice=""}}});
            Core.PostWebMessageAsJson(json.Serialize(new {type="init",installed=true,usageFirst=false,user="chen",machine="GPU-LAB-01",demo=false,draft}));
            await WaitFor("input[name=command]");
            Check(await Js("document.querySelector('input[name=command]').value==='python demo.py' && document.querySelector('input[name=minutes]').value==='34'")=="true","restart restores experiment draft without submission");
            string handoff=null;
            EventHandler<CoreWebView2WebMessageReceivedEventArgs> capture=(sender,args)=>{
                var packet=json.Deserialize<DesktopAction>(args.WebMessageAsJson);
                if(packet.op=="update-restart")handoff=packet.draft;
            };
            r.update.desktop="1.4.1";await Show(r);
            await WaitFor("dialog .banner button");
            await Fill("command","python training.py --epoch 5");
            form.Close();
            await WaitVisible(false);
            var tray=BoardField<NotifyIcon>("tray");
            Check(tray.Visible && !web.Visible && BoardField<bool>("backgrounded"),
                "prepare the update with a real hidden WebView2 and visible tray icon");
            Core.WebMessageReceived+=capture;
            try{
                Core.PostWebMessageAsJson(json.Serialize(new {type="prepareUpdate"}));
                for(int i=0;handoff==null && i<60;i++)await Task.Delay(100);
                Check(!form.Visible && handoff!=null && handoff.Contains("python training.py --epoch 5") &&
                    !handoff.Contains("mailSecret") && !handoff.Contains("verification"),
                    "hidden tray handoff preserves the current command without email credentials");
            }finally{
                Core.WebMessageReceived-=capture;
                Core.WebMessageReceived-=historyPreview;
                tray.ContextMenuStrip.Items[0].PerformClick();
            }
            await WaitVisible(true);
            await Click("dialog [aria-label=关闭]");
        }
    }
}
