using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

namespace LabQueue
{
    internal partial class BoardSync
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        static readonly JavaScriptSerializer json=new JavaScriptSerializer();
        static string exe;
        static Board form;
        static WebView2 web;
        static CoreWebView2 Core {get{return web.CoreWebView2;}}
        static Reply Cli(string command,string expectedError=null)
        {
            using(var p=Process.Start(new ProcessStartInfo(exe,"--demo --json "+command)
            {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8}))
            {
                var reply=json.Deserialize<Reply>(p.StandardOutput.ReadToEnd());
                p.WaitForExit();
                if(expectedError!=null)Check(!reply.ok && reply.code==expectedError,"duplicate command submission is rejected");
                else if(!reply.ok)throw new Exception(reply.message);
                return reply;
            }
        }
        static string McpSubmit(bool command=false)
        {
            using(var p=Process.Start(new ProcessStartInfo(exe,"--demo mcp"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8}))
            {
                p.StandardInput.WriteLine(json.Serialize(new {jsonrpc="2.0",id=1,method="initialize",@params=new{
                    protocolVersion="2025-11-25",capabilities=new object(),clientInfo=new{name="sync-test",version="1"}}}));
                p.StandardInput.WriteLine(json.Serialize(new {jsonrpc="2.0",method="notifications/initialized"}));
                p.StandardInput.WriteLine(json.Serialize(new {jsonrpc="2.0",id=2,method="tools/call",@params=new{
                    name="gpu_submit",arguments=command?(object)new{name="MCP command test",kind="command",cwd=Environment.SystemDirectory,
                        command=new[]{"whoami.exe","quoted argument"}}:new{name="MCP sync test",kind="manual"}}}));
                p.StandardInput.Close();
                var lines=p.StandardOutput.ReadToEnd().Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
                p.WaitForExit();
                if(p.ExitCode!=0 || lines.Length!=2)throw new Exception("Unexpected MCP output");
                object value=json.DeserializeObject(lines[1]);
                foreach(var key in new[]{"result","structuredContent","task","id"})value=((System.Collections.IDictionary)value)[key];
                return (string)value;
            }
        }
        static void Check(bool ok,string msg)
        {
            if(!ok)throw new Exception(msg);
            Console.WriteLine("PASS  "+msg);
        }
        static Task<string> Js(string script){return Core.ExecuteScriptAsync(script);}
        static async Task Wait(string condition)
        {
            for(int i=0;i<100;i++){
                if(Core!=null && (await Js("!!("+condition+")"))=="true")return;
                await Task.Delay(150);
            }
            throw new Exception("Timed out waiting for "+condition+" in "+(Core==null?"uninitialized browser":await Js("document.body.innerText.slice(0,500)")));
        }
        static Task WaitFor(string css){return Wait("document.querySelector("+json.Serialize(css)+")");}
        static async Task Click(string css)
        {
            await WaitFor(css);
            if((await Js("(()=>{let el=document.querySelector("+json.Serialize(css)+");if(!el||el.disabled)return false;el.click();return true})()"))!="true")
                throw new Exception("Control disabled: "+css);
            await Task.Delay(100);
        }
        static async Task TextButton(string css,string text)
        {
            string lookup="Array.from(document.querySelectorAll("+json.Serialize(css)+")).find(x=>x.textContent.trim()==="+json.Serialize(text)+")";
            await Wait(lookup);
            await Js(lookup+".click()");
            await Task.Delay(100);
        }
        static async Task Fill(string name,string value)
        {
            await Js("(()=>{const el=document.querySelector('input[name="+name+"],textarea[name="+name+"]');Object.getOwnPropertyDescriptor(Object.getPrototypeOf(el),'value').set.call(el,"+
                json.Serialize(value)+");el.dispatchEvent(new Event('input',{bubbles:true}));})()");
            await Task.Delay(80);
        }
        static async Task HistoryKey(bool older)
        {
            string key=older?"ArrowUp":"ArrowDown";
            int vk=older?38:40;
            foreach(string type in new[]{"keyDown","keyUp"})
                await Core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",json.Serialize(new{
                    type,key,code=key,windowsVirtualKeyCode=vk,nativeVirtualKeyCode=vk}));
            await Task.Delay(70);
        }
        static async Task CheckCommandHistory()
        {
            // The CLI, MCP and two completed desktop actions used the same demo profile.
            string id=McpSubmit(true);
            var extra=Cli("submit --name duplicate -- whoami.exe /priv");
            Check(extra.task.personal && extra.task.personalPosition==1,
                "a second command uses the private queue instead of blocking the shared queue");
            Cli("cancel "+extra.task.id);
            Cli("cancel "+id);
            await Click(".refresh");
            await Wait("!document.querySelector('[data-job]') && !document.querySelector('[data-action=submit]').disabled");
            await Click("[data-action=submit]");
            await WaitFor("button[aria-label=上一条命令]:enabled");
            await Fill("name","未提交的实验");
            await Fill("command","python 草稿.py --epochs 40");
            await Fill("minutes","26");
            await Js("document.querySelector('[name=command]').focus()");
            const string value="document.querySelector('[name=command]').value";
            await HistoryKey(true);
            Check(await Js(value+"==='whoami.exe /priv' && document.activeElement.selectionStart==="+value+".length")=="true",
                "Up recalls the newest accepted command and places the caret at the end");
            await HistoryKey(true);
            Check(await Js(value+"==='whoami.exe \"quoted argument\"' && document.activeElement.selectionStart==="+value+".length")=="true",
                "a second Up recalls the earlier MCP command with quoting");
            await TextButton(".modes button","自行启动");
            await TextButton(".modes button","自动执行命令");
            await HistoryKeyFocus();
            await HistoryKey(false);
            await HistoryKey(false);
            Check(await Js(value+"==='python 草稿.py --epochs 40'")=="true","switching launch modes preserves history position and draft");
            await HistoryKey(true);
            await HistoryKey(true);
            await HistoryKey(true);
            Check(await Js(value+"==='whoami.exe /user'")=="true","Up recalls the successful desktop edit");
            await Click("button[aria-label=上一条命令]");
            Check(await Js(value+"==='whoami.exe /groups' && document.activeElement.name==='command'")=="true",
                "the clickable up arrow also recalls a CLI edit and returns focus");
            await HistoryKey(true);
            Check(await Js(value+"==='whoami.exe'")=="true","the original desktop submission remains available");
            await HistoryKey(true);await HistoryKey(true);
            Check(await Js(value+".includes('Start-Sleep') && document.querySelector('button[aria-label=上一条命令]').disabled")=="true",
                "command history stops at its oldest entry and skips unsubmitted drafts and manual tasks");
            await Click("button[aria-label=下一条命令]");
            await HistoryKey(false);await HistoryKey(false);await HistoryKey(false);
            await Fill("command","edited recall");
            await HistoryKey(false);await HistoryKey(false);await HistoryKey(false);
            Check(await Js(value+"==='python 草稿.py --epochs 40' && document.querySelector('[name=name]').value==='未提交的实验' && "+
                "document.querySelector('[name=minutes]').value==='26' && document.querySelector('button[aria-label=下一条命令]').disabled")=="true" &&
                !Cli("status").tasks.Any(t=>t.Active),"Down restores the original draft without changing other fields or submitting");
            await Js(@"for(const mods of [{isComposing:true},{ctrlKey:true},{shiftKey:true},{altKey:true},{metaKey:true}])
                document.querySelector('[name=command]').dispatchEvent(new KeyboardEvent('keydown',{bubbles:true,key:'ArrowUp',...mods}))");
            Check(await Js(value+"==='python 草稿.py --epochs 40'")=="true","modifiers and input method composition never navigate history");
            await Click("button[aria-label=清空命令历史]");
            await TextButton(".command-history button","取消");
            await HistoryKeyFocus();
            await HistoryKey(true);
            Check(await Js(value+"==='whoami.exe /priv'")=="true","editing a recalled command leaves the saved copy intact");
            await Click("button[aria-label=清空命令历史]");
            await TextButton(".command-history button","确认清空");
            await Wait("document.querySelector('.command-history').innerText.includes('暂无命令历史')");
            Check(await Js(value+"==='whoami.exe /priv'")=="true","clear removes only saved history, preserving the visible command");
            await Click("dialog .modal-head button");
            await Click("[data-action=submit]");
            await Fill("command","no history");
            await HistoryKeyFocus();
            await HistoryKey(true);
            Check(await Js(value+"==='no history' && !document.querySelector('.command-history button:enabled')")=="true",
                "clearing survives closing and reopening the submit dialog");
            await Click("dialog .modal-head button");
        }
        // Send only ordinary mouse input to the offscreen WebView. Injecting drag/drop
        // events directly would hide a host rejecting the Windows drop operation.
        static async Task<int[]> QueuePoints(int from,int to,string part)
        {
            return json.Deserialize<int[]>(await Js(@"(()=>{
                const list=document.querySelector('.personal-list');
                list.scrollIntoView({block:'center',behavior:'instant'});
                const row=list.children["+(from-1)+@"],target=list.children["+(to-1)+@"];
                const r=row.querySelector("+json.Serialize(part)+@").getBoundingClientRect(),
                      t=target.getBoundingClientRect();
                return [r.x+r.width/2,r.y+r.height/2,r.x+r.width/2,t.y+t.height/2].map(Math.round)
            })()"));
        }
        static async Task<int[]> BeginQueueDrag(int from,int to,string part=".grip svg")
        {
            var p=await QueuePoints(from,to,part);
            await EditorMouse("mousePressed",p[0],p[1]);
            await EditorMouse("mouseMoved",p[0],p[1]+Math.Sign(to-from)*12);
            await EditorMouse("mouseMoved",p[2],p[3]);
            await WaitFor("[data-personal='"+to+"'].drop."+(from<to?"after":"before"));
            await Wait("document.querySelector('.queue-drag-preview:not([hidden])')?.textContent.includes('第 "+to+" 项')");
            return p;
        }
        static async Task EndQueueDrag(int[] p,bool escape=false)
        {
            if(escape)foreach(var type in new[]{"keyDown","keyUp"})
                await Core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",json.Serialize(new{
                    type,key="Escape",code="Escape",windowsVirtualKeyCode=27,nativeVirtualKeyCode=27}));
            await EditorMouse("mouseReleased",p[2],p[3]);
            await Wait("!document.querySelector('.personal-list.dragging,.queue-drag-preview:not([hidden])')");
        }
        static async Task CheckRowDrag(string second,string third)
        {
            string id="[data-job='"+second+"']";
            var down=await BeginQueueDrag(2,3);
            Check(Cli("queue").tasks[1].id==second,"moving the grip previews the target without changing order before release");
            await EndQueueDrag(down);
            await WaitFor(id+"[data-personal='3']");
            Check(Cli("queue").tasks[1].id==third && Cli("queue").tasks[2].id==second &&
                await Js("!document.querySelector('dialog') && !getSelection().toString()")=="true",
                "left grip moves row 2 to row 3 on mouse release without selecting text or opening details");
            await EndQueueDrag(await BeginQueueDrag(3,2,".job-name span"));
            await WaitFor(id+"[data-personal='2']");
            Check(Cli("queue").tasks[1].id==second && await Js("!document.querySelector('dialog') && !getSelection().toString()")=="true",
                "dragging the experiment name up restores the order without selecting text");
            await EndQueueDrag(await BeginQueueDrag(2,3,".private-state"),true);
            var outside=await BeginQueueDrag(2,3);
            outside[2]=5;
            await EditorMouse("mouseMoved",outside[2],outside[3]);
            await Wait("!document.querySelector('.personal-row.drop')");
            await EndQueueDrag(outside);
            Check(Cli("queue").tasks[1].id==second && await Js("!document.querySelector('dialog')")=="true",
                "Escape and releasing outside the list both cancel the drag");
            var click=await QueuePoints(2,2,".job-name span");
            await EditorMouse("mousePressed",click[0],click[1]);
            await EditorMouse("mouseMoved",click[0]+2,click[1]+1);
            await EditorMouse("mouseReleased",click[0]+2,click[1]+1);
            await WaitFor("dialog .detail-heading");
            Check(await Js("document.querySelector('.detail-heading strong').textContent===document.querySelector("+json.Serialize(id+" .job-name")+").textContent")=="true",
                "slight mouse movement while clicking opens the right experiment");
            await Click("dialog .modal-head button");
        }
        static async Task CheckPersonalQueue()
        {
            Check(Cli("status").paused,"batch fixture runs only while demo dispatch is paused");
            await Click("[data-action=batch-submit]");
            await Fill("name","基线模型");
            await Fill("command","whoami.exe /user");
            await Fill("minutes","1.5");
            await Click("[name=showTerminal]");
            await Click("[name=notify-ready]");
            await Click(".add-experiment");
            await TextButton(".modes button","自行启动");
            await Fill("name","交互实验");
            Check(await Js("document.querySelector('dialog [type=submit]').disabled && !document.querySelector('[name=notify-ready]').checked")=="true",
                "invalid runtime in a different batch row blocks submission and mail selections are independent");
            await Click(".batch-line:first-child button");
            await Fill("minutes","3");
            await Click(".add-experiment");
            await Fill("name","临时项");
            await Click(".add-experiment");
            await Fill("name","模型评估");
            await Fill("command","whoami.exe /groups");
            await Click(".batch-line:nth-child(3) .icon");
            Check(await Js("document.querySelector('[name=name]').value==='模型评估' && document.querySelector('[name=command]').value==='whoami.exe /groups'")=="true",
                "removing an earlier row preserves the selected batch draft");
            await Click("dialog [type=submit]");
            await Wait("!document.querySelector('dialog') && document.querySelectorAll('[data-personal]').length===2");
            var active=Cli("status").tasks.Where(t=>t.Active).ToArray();
            Check(active.Length==3 && active[0].position==1 && active[0].showTerminal==false && active[0].notify.ready &&
                active[0].timeLimitMinutes==3 && active[1].kind=="manual" && active[2].showTerminal==true &&
                await Js("document.querySelectorAll('.jobs-table tbody tr').length===1")=="true",
                "desktop batch creates one public and two private tasks with individual terminal, time and mail settings");
            string last="[data-job='"+active[2].id+"']";
            var more=Enumerable.Range(1,4).Select(i=>Cli("submit --manual --name extra"+i).task.id).ToArray();
            Cli("move-last "+active[2].id);
            await Click(".refresh");
            await WaitFor("[data-action=expand-personal]");
            await Click("[data-action=expand-personal]");
            await WaitFor(last+"[data-personal='6']");
            await CheckRowDrag(more[0],more[1]);
            await EndQueueDrag(await BeginQueueDrag(6,1));
            await WaitFor(last+"[data-personal='1']");
            Check(Cli("queue").tasks.Select(j=>j.id).SequenceEqual(new[]{active[2].id,active[1].id}.Concat(more)) &&
                Cli("get "+active[0].id).task.position==1 && await Js("!document.querySelector('dialog')")=="true",
                "dragging the sixth private task to the first row preserves the other rows and the public place");
            foreach(string id in more)Cli("cancel "+id);
            await Click(".refresh");
            await Wait("document.querySelectorAll('[data-personal]').length===2");
            await Click(last+" [data-move=down]");
            await WaitFor(last+"[data-personal='2']");
            await Click(last+" [data-move=up]");
            await WaitFor(last+"[data-personal='1']");
            Check(Cli("queue").tasks[0].id==active[2].id,"moving up changes only the private order");
            await Click("[data-action=queue-settings]");
            await Click("[name=failurePolicy][value=continue]");
            await Wait("document.querySelector('[name=failurePolicy][value=continue]').checked");
            await Click("[data-action=queue-toggle]");
            await WaitFor(".queue-alert");
            Cli("cancel "+active[0].id);
            var policy=Cli("queue").personalQueue;
            Check(policy.paused && policy.continueOnFailure && policy.count==2,"desktop pause keeps both private jobs out of the free public place");
            await Click("[name=failurePolicy][value=pause]");
            await Wait("document.querySelector('[name=failurePolicy][value=pause]').checked");
            await Click("[data-action=queue-toggle]");
            await WaitFor(".jobs-table "+last);
            Check(Cli("get "+active[2].id).task.position==1 && Cli("queue").tasks.Single().id==active[1].id,
                "resuming from the desktop promotes the reordered private head exactly once");
            Cli("cancel "+active[1].id);
            Cli("cancel "+active[2].id);
            await Click(".refresh");
            await Wait("!document.querySelector('[data-job]')");
        }
        static Task<string> HistoryKeyFocus(){return Js("document.querySelector('[name=command]').focus()");}
        static async Task CheckPushes()
        {
            Check(Cli("status").paused,"push UI test only uses a paused, isolated demo");
            await Click("[data-nav=agent]");
            await Click("[data-agent-tab='1']");
            await WaitFor(".push-target");
            await Click(".push-target:first-child .btn");
            await WaitFor(".push-target .btn[aria-pressed=true]");
            Check(Cli("agent-targets --saved").targets.Single().isDefault,"default desktop thread is shared with the CLI");
            if(directory!=null)await Save("codex-targets");
            await TextButton(".push-target button","测试");
            Check(!Cli("push-list").pushes.Any(),"opening connection test does not send before confirmation");
            await TextButton("dialog button","确认测试");
            await WaitFor(".push-record");
            await Click("[data-nav=queue]");
            await Click("[data-action=submit]");
            await Fill("name","图像重建 · 基线复现");
            await Fill("command","whoami.exe");
            await Click(".push-option input");
            await WaitFor(".push-target.selected");
            Check(await Js("document.querySelector('[name=push-success]').value==='' && document.querySelector('[data-action=save-push]').disabled")=="true",
                "suggestions are placeholders until explicitly inserted");
            if(directory!=null)await Save("codex-message");
            foreach(var key in new[]{"success","failure"}){
                await Js("document.querySelector('[name=push-"+key+"]').focus()");
                foreach(var type in new[]{"keyDown","keyUp"})
                    await Core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",json.Serialize(new{
                        type,key="Tab",code="Tab",windowsVirtualKeyCode=9,nativeVirtualKeyCode=9}));
                await Wait("document.querySelector('[name=push-"+key+"]').value.length>30");
            }
            Check(await Js("document.activeElement.name==='push-failure' && document.activeElement.selectionStart===document.activeElement.value.length")=="true",
                "native Tab inserts both templates with the caret at the end");
            await Js("document.execCommand('undo')");
            await Wait("document.querySelector('[name=push-failure]').value===''");
            await Fill("push-failure","核对日志与退出码，列出失败原因。");
            await TextButton(".push-editor button","消息预览");
            await Wait("document.querySelector('.preview-box').textContent.includes('核对日志与退出码')");
            await Click("[data-action=save-push]");
            await WaitFor(".submit-form");
            Check(await Js("document.querySelector('[name=command]').value==='whoami.exe' && document.querySelector('.push-option input').checked")=="true",
                "message preview keeps edited text and returns to the original experiment draft");
            await Click("dialog [type=submit]");
            await WaitFor("[data-job]");
            var first=Cli("status").tasks.Single(t=>t.Active);
            Check(Cli("get "+first.id).task.pushIds.Length==1,"desktop submission and push are one service operation");
            await Click("[data-action=batch-submit]");
            await TextButton(".modes button","自行启动");await Fill("name","学习率 0.01");
            await Click(".add-experiment");await TextButton(".modes button","自行启动");await Fill("name","学习率 0.02");
            await Click(".add-experiment");await TextButton(".modes button","自行启动");await Fill("name","学习率 0.03");
            await Click(".wide-batch > .push-option input");
            await WaitFor(".push-target.selected");
            await Click(".push-members label:nth-child(2) input");
            await Fill("push-success","请汇总两次训练的指标。");await Fill("push-failure","请检查异常日志。");
            if(directory!=null)await Save("codex-batch");
            await Click("[data-action=save-push]");
            await Click("dialog [type=submit]");
            await Wait("document.querySelectorAll('[data-personal]').length===3");
            var group=Cli("push-list").pushes.First();
            Check(group.members.Count==2 && group.members[0].name=="学习率 0.01" && group.members[1].name=="学习率 0.03",
                "batch checkboxes attach one summary to the exact non-contiguous subset");
            await Click("[data-action=push-group]");
            await WaitFor(".push-members label");
            await Click(".push-members label:first-child input");await Click(".push-members label:nth-child(2) input");
            await Fill("push-success","对比两组结果。");await Fill("push-failure","检查日志。");
            await WaitFor(".push-target.selected");
            if(directory!=null){
                await Save("codex-group");
                var size=form.ClientSize;
                form.ClientSize=new Size(850,640);await Save("codex-group-small");
                Check(await Js(@"(()=>{const d=document.querySelector('dialog'),a=d.querySelector('.modal-actions').getBoundingClientRect();
                    return d.scrollWidth<=d.clientWidth+1 && a.bottom<=innerHeight && a.top>0})()")=="true",
                    "group editor keeps its save action in view at small desktop size");
                form.ClientSize=size;
            }
            await Click("[data-action=save-push]");
            await Wait("!document.querySelector('dialog')");
            await Click("[data-nav=agent]");await Click("[data-agent-tab='2']");
            await Wait("document.querySelectorAll('.push-record').length===4");
            await TextButton(".push-record button","暂停推送");
            await Wait("document.querySelector('.push-record').textContent.includes('恢复推送')");
            Check(Cli("push-list").pushes.First().paused,"post-submission group can pause independently from jobs");
            await TextButton(".push-record button","恢复推送");
            await Wait("document.querySelector('.push-record').textContent.includes('暂停推送')");
            if(directory!=null)await Save("codex-progress");
            await TextButton(".push-record button","查看消息");
            await Wait("document.querySelector('dialog pre')?.textContent.includes('连接测试')");
            await Click(".modal-head button");
            foreach(var job in Cli("status").tasks.Where(t=>t.Active))Cli("cancel "+job.id);
            await Click("[data-nav=queue]");await Click(".refresh");
            await Wait("!document.querySelector('[data-job]')");
            Check(Cli("push-list").pushes.Single(r=>r.outcome=="test").events.Single().state=="simulated",
                "demo never sends a connection test to a real session");
        }
        static async Task Exercise()
        {
            await WaitFor("[data-mode=demo][data-page=usage] [data-date]");
            Check(await Js("document.documentElement.dataset.theme==='dark' && localStorage.appearance==='dark'")=="true","new WebView2 profile opens in dark mode");
            await Click("[aria-label=浅色模式]");
            Check(await Js("document.documentElement.dataset.theme==='light' && localStorage.appearance==='light'")=="true","light mode is saved for this profile");
            Core.Reload();
            await WaitFor("[data-mode=demo][data-page=usage] [data-date]");
            Check(await Js("document.documentElement.dataset.theme==='light'")=="true","saved light preference survives reload");
            await Click("[aria-label=深色模式]");
            var today=Cli("usage").usage.today;
            Check(await Js("document.querySelectorAll('[data-date]').length===365 && document.querySelector('[data-date][aria-pressed=true]').dataset.date==='"+today+"'")=="true",
                "My Usage shortcut renders 365 days ending on the CLI calendar date");
            await Click("[data-date]");
            string selected=await Js("document.querySelector('[data-date][aria-pressed=true]').dataset.date");
            await Click(".refresh");
            await Task.Delay(500);
            Check(selected==await Js("document.querySelector('[data-date][aria-pressed=true]').dataset.date"),"refresh preserves the selected day");
            await Js("(()=>{const s=document.querySelector('.heat select');s.selectedIndex=2;s.dispatchEvent(new Event('change',{bubbles:true}))})()");
            await Wait("!document.querySelector('.loading-period') && document.querySelector('.heat select').selectedIndex===2");
            Check(await Js("document.querySelector('[data-date]').dataset.date.endsWith('-01-01')")=="true","annual calendar loads the selected year");
            await Click("[data-nav=queue]");
            await Click(".refresh");
            await Wait("document.querySelector('[data-page=queue] .empty') && !document.querySelector('.refresh .spin')");
            await Click("[data-action=open-agent]");
            await WaitFor("[data-page=agent] [data-guide=config]");
            await Click("[data-format=json]");
            string demoPath=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"gpuq.exe");
            Check(await Js(@"(()=>{const c=JSON.parse(document.querySelector('[data-guide=config]').textContent).mcpServers;
                return !c.lab_gpu_queue && c.lab_gpu_queue_demo.command==="+json.Serialize(demoPath)+@" &&
                    c.lab_gpu_queue_demo.args.join(' ')==='--demo mcp'})()")=="true" &&
                BoardField<bool>("agentVisible") && !BoardField<Timer>("meterTick").Enabled,
                "real desktop init supplies the local demo path and isolates the Agent configuration");
            await Click("[data-nav=queue]");
            Check(!BoardField<bool>("agentVisible"),"leaving the Agent guide restores normal dashboard polling");
            var editions=Cli("updates").update;
            await Click("[data-nav=releases]");
            await WaitFor(".edition-detail");
            Check(editions.history.Length>1 && await Js("document.querySelector('.edition-detail h2').textContent.startsWith('v"+editions.client+"') && "+
                "document.querySelectorAll('[data-release]').length==="+editions.history.Length+" && !document.querySelector('.release-unread,.release-banner')")=="true" &&
                BoardField<bool>("releasesVisible") && !BoardField<bool>("updateVisible") && !BoardField<Timer>("meterTick").Enabled,
                "the installed catalog matches CLI history without requesting client inventory or starting a GPU meter");
            await Js(@"window.chrome.webview.addEventListener('message',e=>{if(e.data.type==='init')window.savedMarks=e.data.notices});
                for(const kind of ['seen','hidden']) window.chrome.webview.postMessage({op:'release-mark',kind,id:'test-'+kind});
                window.chrome.webview.postMessage({op:'init'})");
            await Wait("window.savedMarks?.seen==='test-seen' && window.savedMarks?.hidden==='test-hidden'");
            Check(File.Exists(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath),"preview-notices.json")),
                "read and hidden markers survive reinitialization in the isolated local account directory");
            await Click("[data-nav=queue]");
            await Click("[data-nav=settings]");
            await Fill("renewWindowMinutes","99");
            Check(await Js("!!document.querySelector('.pause-settings [role=alert]')")=="true" &&
                Cli("status").renewWindowMinutes==5,"invalid pause settings stay local");
            await Fill("renewWindowMinutes","1");
            await Fill("pauseMinutes","1");
            await Fill("personalLimit","7");
            await Wait("document.querySelector('.policy-save [role=status]')?.innerText.includes('已保存')");
            await Click("[data-nav=queue]");
            Check(Cli("status").pauseMinutes==1 && Cli("status").renewWindowMinutes==1 && Cli("queue").personalQueue.limit==7,
                "administrative edits persist the complete pause policy without restarting dispatch");
            await CheckFrame();
            await Click("[data-action=submit]");
            await CheckEditor("command","python train.py --epochs 10");
            await Click("dialog .modal-head [aria-label=关闭]");
            Check(await Js("!document.querySelector('dialog')")=="true" && Cli("status").tasks.Count==0,
                "explicit close of a command draft returns to the queue without submitting");
            var oldStamp=await Js("document.querySelector('.last-update').textContent");
            await Wait("document.querySelector('.last-update').textContent!=="+oldStamp);
            Check(true,"heartbeat updates time when the queue is unchanged");
            var task=Cli("submit --manual --name \"CLI 同步测试\"").task;
            string row="[data-job='"+task.id+"']";
            await WaitFor(row+"[data-status=queued]");
            await Click(row+" .job-name");
            Check(await Js("!document.querySelector('.command-details,dialog pre')")=="true",
                "manual task details omit command and log controls");
            await Click("dialog .modal-head button");
            Check(await Js("!document.querySelector('[data-action=submit]').disabled && document.body.innerText.includes('我的实验队列')") == "true",
                "CLI submission appears automatically and leaves room for another personal task");
            await Click(row+" [data-menu]");
            await Js("window.dispatchEvent(new Event('resize'))");
            await Wait("!document.querySelector('.menu')");
            Check(true,"resizing dismisses a detached action menu");
            await Click(row+" [data-menu]");
            await TextButton(".menu button","移到队尾");
            await Wait("document.body.innerText.includes('已移到队尾')");
            Check(Cli("get "+task.id).task.position==1,"move to tail keeps the same job");
            await Click(row+" [data-menu]");
            Check(await Js("document.querySelector('.menu [data-action=pause-task]').title.includes('轮到你时才开始倒计时')")=="true",
                "waiting hover explains that the clock starts only on the user's turn");
            await Click(".menu [data-action=pause-task]");
            await Wait("document.querySelector('.jobs-table .badge')?.innerText.includes('已暂停')");
            Check(Cli("get "+task.id).task.pauseOnTurn,"desktop arms a pause without displacing the task");
            Cli("resume");
            await WaitFor(".reservation [data-action=extend]:enabled");
            Cli("pause");
            await Click(".reservation [data-action=extend]");
            await Wait("document.querySelector('.reservation')?.innerText.includes('已续钟 1 次')");
            Check(Cli("get "+task.id).task.remainingSeconds>60,"single click extends from original deadline");
            await Click(row+" [data-menu]");
            await Click(".menu [data-action=freeze]");
            await WaitFor(row+"[data-status=held]");
            await Click(row+" [data-menu]");
            await Click(".menu [data-action=unfreeze]");
            await WaitFor(row+"[data-status=queued]");
            await Click("[data-nav=settings]");
            await TextButton(".policy-save button","恢复默认");
            await Wait("document.querySelector('.policy-save [role=status]')?.innerText.includes('已保存')");
            Check(Cli("status").pauseMinutes==20 && Cli("status").renewWindowMinutes==5 && Cli("queue").personalQueue.limit==50,"restore pause and personal queue defaults from the service");
            await Click("[data-nav=queue]");
            await Click(row+" [data-menu]");
            await TextButton(".menu button","冻结任务");
            await WaitFor(row+"[data-status=held]");
            Check(Cli("get "+task.id).task.status=="held","desktop hold appears in CLI");
            Cli("unhold "+task.id);
            await WaitFor(row+"[data-status=queued]");
            Check(true,"CLI resume appears on the desktop");
            await Click(row+" [data-menu]");
            await TextButton(".menu button","取消任务");
            await Click("dialog .danger");
            await Wait("!document.querySelector('[data-job]') && !document.querySelector('dialog')");
            Check(Cli("get "+task.id).task.status=="cancelled","desktop cancellation reaches the scheduler");
            var sleeping=Cli("submit --name debug-confirmation --no-terminal -- powershell.exe -NoProfile -NonInteractive -Command Start-Sleep -Seconds 60").task;
            await Click("[data-job='"+sleeping.id+"'] .job-name");
            await WaitFor("dl.command-details");
            var initial=Cli("command "+sleeping.id);
            Check(await Js("Array.from(document.querySelectorAll('.command-details code'),el=>el.textContent).join('\\n')==="+
                json.Serialize(initial.cwd+"\n"+initial.commandLine))=="true",
                "desktop details match the working directory and command returned by the CLI");
            Cli("edit "+sleeping.id+" --revision 0 -- powershell.exe -NoProfile -NonInteractive -Command Start-Sleep -Seconds 61");
            await Wait("document.querySelector('.command-details div:last-child code')?.textContent.endsWith('-Seconds 61')");
            Check(true,"an open details window follows command changes from another client");
            Cli("resume");
            Cli("wait "+sleeping.id+" --turn --timeout 8");
            Cli("pause");
            await WaitFor("dialog .badge.running");
            Check(await Js("!!document.querySelector('dl.command-details') && !document.querySelector('dialog [data-action=edit-command]')")=="true",
                "dispatch keeps the command visible and removes editing");
            await Click("dialog .modal-head button");
            await Click("[data-job='"+sleeping.id+"'] .job-name");
            await WaitFor("dl.command-details");
            var runningCommand=Cli("command "+sleeping.id);
            Check(runningCommand.task.commandRunning && !runningCommand.task.canEditCommand && runningCommand.revision==1 &&
                await Js("document.querySelector('.command-details div:last-child code').textContent==="+json.Serialize(runningCommand.commandLine))=="true",
                "reopening a running command reads the final arguments in both clients");
            await Click("dialog .modal-head button");
            await Click("[data-menu='"+sleeping.id+"']");
            await Click(".menu [data-action=pause-task]");
            await Wait("document.querySelector('.confirm')?.innerText.includes('未保存的训练进度可能丢失')");
            await TextButton("dialog .modal-actions button","返回");
            Check(Cli("get "+sleeping.id).task.status=="running","backing out of pause confirmation keeps the command alive");
            await Click("[data-menu='"+sleeping.id+"']");
            await Click(".menu [data-action=pause-task]");
            await TextButton("dialog .modal-actions button","停止执行并暂停");
            await WaitFor(".reservation [data-action=extend]:disabled");
            Check(Cli("get "+sleeping.id).task.status=="paused","desktop waits for explicit stop before pausing a running command");
            Cli("cancel "+sleeping.id);
            await Click(".refresh");
            await Wait("!document.querySelector('[data-job]')");
            string mcpId=McpSubmit();
            await WaitFor("[data-job='"+mcpId+"'][data-status=queued]");
            Check(await Js("!document.querySelector('[data-action=submit]').disabled && document.body.innerText.includes('MCP sync test')")=="true" &&
                Cli("get "+mcpId).task.position==1,
                "MCP submission remains visible on desktop after agent disconnect and keeps its public place");
            Cli("cancel "+mcpId);
            await Click(".refresh");
            await Wait("!document.querySelector('[data-job]')");
            await Click("[data-action=submit]");
            await Fill("name","绑定后保留草稿");
            Check(await Js("document.querySelector('[name=notify-finish]').disabled && document.querySelector('[name=notify-ready]').disabled")=="true",
                "unverified accounts can still submit without email");
            await Click("[data-action=mail-settings]");
            await Fill("address","student@example.invalid");
            await Click("[data-action=mail-code]");
            await WaitFor("[data-demo-code]");
            string code=json.Deserialize<string>(await Js("document.querySelector('[data-demo-code]').textContent"));
            await Fill("verification",code);
            await Click("[data-action=mail-confirm]");
            await Wait("document.querySelector('.mail-identity b').textContent==='stud***@example.invalid'");
            await Click(".mail-settings .modal-actions .push");
            Check(await Js("document.querySelector('input[name=name]').value==='绑定后保留草稿' && !document.querySelector('[name=notify-ready]').disabled")=="true",
                "binding the personal inbox returns to the original draft with mail enabled");
            await Click("dialog .modal-head button");
            await Click("nav [data-action=mail]");
            await TextButton(".mail-tabs button","全局发件邮箱");
            Check(await Js("!document.querySelector('[name=mailSecret]') && document.querySelector('[name=sender]').disabled")=="true",
                "demo sender settings cannot collect production passwords");
            await Click("[data-action=mail-test]");
            await Wait("document.querySelector('.mail-settings').innerText.includes('已模拟发送')");
            await Click(".modal-head button");
            foreach(bool manual in new[]{true,false}) {
                await Click("[data-action=submit]");
                await TextButton(".modes button","认领已有进程");
                Check(await Js("document.querySelector('select[name=candidate]')!=null && document.querySelector('dialog [type=submit]').disabled")=="true",
                    "claim view requires a verified GPU candidate");
                await TextButton(".modes button",manual?"自行启动":"自动执行命令");
                await Fill("name",manual?"手动提交测试":"命令提交测试");
                if(!manual){
                    await Fill("command","whoami.exe");
                    Check(await Js("document.querySelector('[name=showTerminal]').checked")=="true","command output window defaults on");
                    await Click("[name=showTerminal]");
                }else Check(await Js("!document.querySelector('[name=showTerminal]')")=="true","manual tasks omit the output window option");
                await Click("[name=notify-finish]");
                Check(await Js(@"['success','failure','timeout'].every(k=>document.querySelector('[name=notify-'+k+']').checked)
                    && !document.querySelector('[name=notify-cancelled]').checked && !document.querySelector('[name=notify-ready]').checked")=="true",
                    "finish checklist defaults to success, failure and timeout only");
                if(manual){
                    await Click("[name=notify-success]");
                    await Click("[name=notify-timeout]");
                    await Click("[name=notify-failure]");
                    Check(await Js("document.querySelector('dialog [type=submit]').disabled")=="true","empty finish selection requires a choice");
                    await Click("[name=notify-cancelled]");
                }else await Click("[name=notify-finish]");
                await Click("[name=notify-ready]");
                await Click("dialog [type=submit]");
                await WaitFor("[data-status=queued]");
                var job=Cli("status").tasks.Single(t=>t.Waiting);
                Check(manual?job.showTerminal==null:job.showTerminal==false,"desktop window preference reaches the queue for "+job.kind);
                Check(job.mine && job.kind==(manual?"manual":"command"),"submit "+job.kind+" from React to the same queue");
                Check(job.notify.ready && job.notify.cancelled==manual && !job.notify.failure && !job.notify.success && !job.notify.timeout,
                    "CLI matches the individual reminder choices submitted from React");
                await Click("[data-menu='"+job.id+"']");
                if(manual){
                    Check(await Js("!document.querySelector('.menu [data-action=edit-command]')")=="true",
                        "manual tasks have no command editor");
                    await Js("window.dispatchEvent(new Event('resize'))");
                }else{
                    await Click(".menu [data-action=edit-command]");
                    await Wait("document.querySelector('[name=editCommand]')?.value.toLowerCase().endsWith('whoami.exe')");
                    Check(await Js("document.querySelector('dialog [type=submit]').disabled")=="true","original command is prefilled; unchanged save is disabled");
                    await Fill("editCommand","whoami.exe /user");
                    Cli("edit "+job.id+" --revision 0 -- whoami.exe /groups");
                    await Click("dialog [type=submit]");
                    await Wait("document.querySelector('dialog [role=alert]')?.innerText.includes('其他窗口')");
                    Check(await Js("document.querySelector('[name=editCommand]').value==='whoami.exe /user'")=="true",
                        "concurrent CLI edits cannot silently overwrite the desktop draft");
                    await TextButton("dialog button","重新加载原命令");
                    await Wait("document.querySelector('[name=editCommand]')?.value.endsWith(' /groups')");
                    await Fill("editCommand","whoami.exe /user");
                    await Click("dialog [type=submit]");
                    await Wait("!document.querySelector('dialog')");
                    var updated=Cli("command "+job.id);
                    Check(updated.revision==2 && updated.command.Last()=="/user" && updated.task.position==job.position &&
                        updated.task.showTerminal==false && updated.task.notify.ready,"desktop saves a command in place, preserving queue position, terminal and email settings");
                }
                if(!manual){
                    await Click("[data-job='"+job.id+"'] .job-name");
                    await WaitFor("dl.command-details");
                }
                Cli("cancel "+job.id);
                if(!manual){
                    await WaitFor("dialog .badge.cancelled");
                    Check(await Js("!document.querySelector('.command-details') && !!document.querySelector('dialog pre')")=="true",
                        "ending the task removes command details and retains the personal log");
                    await Click("dialog .modal-head button");
                }
                await Click(".refresh");
                await Wait("!document.querySelector('[data-job]')");
            }
            await CheckCommandHistory();
            await Click("[data-nav=history]");
            await WaitFor("[data-status=cancelled]");
            await Click(".job-name");
            await WaitFor("dialog pre");
            Check(await Js("!document.querySelector('.command-details')")=="true","history opens the submitter's log without the purged command");
            await Click(".modal-head button");
            await Click("[data-nav=queue]");
            await CheckPersonalQueue();
            await CheckPushes();
            await Click("header [data-window=minimize]");
            await Task.Delay(400);
            Check(form.WindowState==FormWindowState.Minimized && !web.Visible,"minimize button hides the WebView");
            form.WindowState=FormWindowState.Normal;
            await Task.Delay(450);
            Check(web.Visible && await Js("document.querySelector('[data-page=queue]')!==null")=="true","minimized view restores and refreshes");
            await Click("[data-nav=usage]");
            await Wait("document.querySelector('.heat select')?.selectedIndex===2 && !document.querySelector('.loading-period')");
            await Js("(()=>{const s=document.querySelector('.heat select');s.selectedIndex=0;s.dispatchEvent(new Event('change',{bubbles:true}))})()");
            await Wait("document.querySelectorAll('[data-date]').length===365 && !document.querySelector('.loading-period')");
            Check(true,"calendar returns to the rolling year after navigation");
            await Click("[data-nav=queue]");
            await CheckTray();
        }
        static async Task CheckLiveMeter()
        {
            await WaitFor("[data-mode=readonly] .trend");
            await Wait("document.querySelector('.deviceLive')?.textContent.includes('近 1 秒')");
            await Js(@"window.meterTest={n:0,bad:0,full:0,driver:0,backfill:0,latest:null};window.chrome.webview.addEventListener('message',e=>{
                const m=e.data,t=window.meterTest;
                if(m.type==='meter'){
                    t.n++;
                    setTimeout(()=>{
                        const shown=document.querySelector('[data-metric=gpu] strong')?.textContent;
                        if(shown!==m.load+'%'||m.load<0||m.load>100)t.bad++;
                    },150);
                }
                if(m.type==='snapshot'&&m.data.gpu?.nvidiaUtilization!=null){
                    t.driver++;t.latest=m.data.gpu.nvidiaUtilization;
                    if(m.backfill?.length){
                        t.backfill+=m.backfill.length;
                        if(m.backfill.some(p=>'outside' in p || 'user' in p || 'tasks' in p))t.bad++;
                    }
                }
                if(m.type==='snapshot'&&m.data.gpu?.averagePercent!=null){
                    const g=m.data.gpu;
                    if(g.outside.some(p=>p.averagePercent>g.averagePercent))t.bad++;
                    t.full++;
                }
            })");
            for(int i=0;i<15;i++){
                await Task.Delay(5000);
                Console.WriteLine("Live "+await Js(@"[window.meterTest.n,document.querySelector('[data-metric=gpu] strong').textContent,
                    window.meterTest.latest,document.querySelector('.device-average').textContent,[...document.querySelectorAll('.outside tbody td:nth-child(5)')].map(x=>x.textContent)]"));
                if(await Js("window.meterTest.full>0")== "true")break;
            }
            Check(await Js("window.meterTest.n>=50 && window.meterTest.full>0 && !window.meterTest.bad")=="true",
                "live Windows samples drive the real meter and bound concurrent account averages");
            Check(await Js("window.meterTest.driver>=10 && !document.querySelector('[data-metric=nvidia]') && ['windows','busy','mem'].every(k=>document.querySelector('[data-trace='+k+'] path[stroke]').getAttribute('d').includes('L'))")=="true",
                "live dashboard shows three real engine and VRAM traces with no driver utilization metric");
            await Click("[data-nav=usage]");
            await WaitFor("[data-page=usage] [data-date]");
            var n=await Js("window.meterTest.n");
            await Task.Delay(2200);
            Check(await Js("window.meterTest.n")==n,"the usage calendar suspends per-second GPU queries");
            await Click("[data-nav=monitor]");
            await Wait("window.meterTest.n>"+n);
            form.WindowState=FormWindowState.Minimized;
            await Task.Delay(400);
            n=await Js("window.meterTest.n");
            await Task.Delay(2100);
            Check(await Js("window.meterTest.n")==n,"minimized board suspends the live GPU sampler");
            form.WindowState=FormWindowState.Normal;
            await Wait("window.meterTest.n>"+n);
            Check(true,"live sampling resumes after restoring the board");
            await Click("header [data-window=close]");
            await WaitVisible(false);
            await Task.Delay(400);
            n=await Js("window.meterTest.n");
            var before=await Js("window.meterTest.driver");
            await Task.Delay(13000);
            Check(await Js("window.meterTest.n")==n && await Js("window.meterTest.driver")==before && !BoardField<Timer>("meterTick").Enabled,
                "closing to tray stops the live GPU sampler");
            BoardField<NotifyIcon>("tray").ContextMenuStrip.Items[0].PerformClick();
            await Wait("window.meterTest.n>"+n);
            Check(await Js("window.meterTest.backfill>=2 && window.meterTest.bad===0")=="true","tray restore returns actual background samples and restarts the live meter");
            Check(await Js(@"['windows','mem','busy'].every(k=>{
                const path=document.querySelector('[data-trace='+k+'] path[stroke]').getAttribute('d');
                return path.split('M').length===2 && path.includes('L')
            })")=="true","real 13-second tray interval does not break any curve");
            await Click("[data-nav=performance]");
            await WaitFor("[data-action=export-gpu]");
            await Wait("document.querySelector('.perf-values').innerText.includes('MHz')");
            Check(await Js("document.querySelector('[data-metric=nvidia] strong')?.textContent===window.meterTest.latest+'%'")=="true",
                "performance page shows the real NVIDIA driver reading");
            Check(!BoardField<Timer>("meterTick").Enabled,"performance page reuses device snapshots without running the one-second meter");
            var history=BoardField<object>("gpuHistory");
            var since=history.GetType().GetMethod("Since",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
            var rows=(string[])since.Invoke(history,new object[]{DateTime.UtcNow.AddMinutes(-5)});
            Check(rows.Length>=10 && rows.All(s=>s.Split(',').Length==15) && rows.Last().Split(',')[4]!="" &&
                rows.Last().Split(',')[7]!="" && rows.Last().Split(',')[8]!="" && rows.Select(s=>s.Split(',')[0]).Distinct().Count()==rows.Length,
                "real GPU telemetry reaches the native bounded CSV buffer during live monitoring");
            var last=rows.Last();
            await Click("header [data-window=close]");
            await WaitVisible(false);
            await Task.Delay(7400);
            rows=(string[])since.Invoke(history,new object[]{DateTime.UtcNow.AddMinutes(-5)});
            Check(rows.Last()!=last,"tray continues recording native CSV samples without rendering the page");
            BoardField<NotifyIcon>("tray").ContextMenuStrip.Items[0].PerformClick();
            await WaitVisible(true);
        }
        [STAThread]
        static int Main(string[] args)
        {
            exe=args[0];
            if(!System.Text.RegularExpressions.Regex.IsMatch(Environment.GetEnvironmentVariable("GPUQ_TEST_ID")??"","^[0-9a-f]{16}$"))return 2;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            int result=1;
            bool live=args.Length>1 && args[1]=="--live-meter";
            using(form=new Board(!live,!live){ShowInTaskbar=false})
            {
                // Capture the real first-show bounds before moving the test window offscreen.
                var startup=Rectangle.Empty;
                form.Load+=(s,e)=>{startup=form.Bounds;form.Location=new Point(-16000,-16000);};
                web=form.Controls.OfType<WebView2>().Single();
                NotifyIcon finalIcon=null;
                form.Shown+=async (s,e)=>{
                    try {
                        var work=Screen.FromRectangle(startup).WorkingArea;
                        Check(work.Contains(startup) && Math.Abs((startup.Left-work.Left)-(work.Right-startup.Right))<=1 &&
                            Math.Abs((startup.Top-work.Top)-(work.Bottom-startup.Bottom))<=1,
                            "first launch centers the final window size inside the monitor work area");
                        if(live)await CheckLiveMeter();
                        else{
                            if(args.Length>1)directory=Directory.CreateDirectory(args[1]).FullName;
                            await Exercise();
                            if(args.Length>1)await Render(args[1]);
                        }
                        result=0;
                    }catch(Exception ex){Console.Error.WriteLine(ex);}
                    finally{
                        if(result==0){
                            form.Close();
                            finalIcon=BoardField<NotifyIcon>("tray");
                            if(finalIcon!=null && finalIcon.Visible)finalIcon.ContextMenuStrip.Items[2].PerformClick();
                            else {result=1;Application.Exit();}
                        }else Application.Exit();
                    }
                };
                if(live)Application.Run(form);else form.RunDesktop();
                if(result==0)Check(form.IsDisposed && !finalIcon.Visible && web.IsDisposed,
                    "explicit tray exit removes the icon and disposes the window and WebView2");
            }
            return result;
        }
    }
}
