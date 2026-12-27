using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace LabQueue
{
    public sealed class AgentTarget
    {
        public string id,title,cwd;
        public long updatedAt;
        public bool favorite,isDefault;
    }
    internal static class AgentTargets
    {
        internal const string DemoTarget="11111111-1111-4111-8111-111111111111";
        static string Book {get{return Path.Combine(Common.Demo?Common.DemoDir:Common.LocalDir,Common.Demo?"preview-targets.dat":"agent-targets.dat");}}
        static readonly object gate=new object();
        static List<AgentTarget> Saved()
        {
            return !File.Exists(Book)?new List<AgentTarget>():PushSecret.Read<List<AgentTarget>>(File.ReadAllText(Book,Common.Utf8));
        }
        // A single MCP connection can serve different threads. Never cache a caller ID.
        internal static string CurrentId(string requestThread=null)
        {
            string id=requestThread??Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
            if(!PushSpec.ValidTarget(id))throw new Problem("no_thread","无法可靠识别当前会话。请搜索会话名称并核对 UUID，不要按最近活动猜测。");
            return new Guid(id).ToString("D");
        }
        internal static PushSpec Resolve(PushSpec s)
        {
            if(s==null)return null;
            if(s.target=="current")s.target=CurrentId();
            if(s.target=="default"){
                var item=Saved().FirstOrDefault(t=>t.isDefault);
                if(item==null)throw new Problem("no_thread","请在 Agent 接入中设置默认会话。");
                s.target=item.id;
            }
            return s;
        }
        internal static Reply List(string search=null,string cursor=null,string exact=null,bool savedOnly=false,int limit=0)
        {
            if(limit<0 || limit>32)return Reply.Fail("invalid","每页最多 32 个会话。");
            if(!String.IsNullOrEmpty(search)){
                search=Common.Clean(search,128);
                if(search.Length==0)return Reply.Fail("invalid","请输入有效的会话名称。");
            }
            var saved=Saved();
            if(exact!=null && !PushSpec.ValidTarget(exact))return Reply.Fail("invalid","请输入完整的会话 UUID。");
            if(exact!=null)exact=new Guid(exact).ToString("D");
            var result=new Reply();
            if(savedOnly)result.targets=saved.Where(t=>(exact==null || t.id==exact) &&
                (String.IsNullOrWhiteSpace(search) || t.title.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)).ToList();
            else if(Common.Demo){
                result.targets=new List<AgentTarget>{
                    new AgentTarget{id=DemoTarget,title="图像重建 · 消融实验",cwd=@"D:\Lab\Reconstruction"},
                    new AgentTarget{id="22222222-2222-4222-8222-222222222222",title="训练异常分析",cwd=@"D:\Lab\Training"}};
                result.targets.RemoveAll(t=>(exact!=null && t.id!=exact) ||
                    (!String.IsNullOrWhiteSpace(search) && t.title.IndexOf(search,StringComparison.OrdinalIgnoreCase)<0));
            }else{
                using(var rpc=new CodexClient())result=rpc.List(search,cursor,exact,limit==0?32:limit);
            }
            if(savedOnly || Common.Demo){
                // Local lists have no App Server cursor. Continue after the last returned UUID.
                if(cursor!=null){
                    int pos=result.targets.FindIndex(t=>t.id==cursor);
                    if(pos<0)return Reply.Fail("invalid_cursor","会话列表已变更，请重新查询。");
                    result.targets.RemoveRange(0,pos+1);
                }
                if(limit>0 && result.targets.Count>limit){
                    result.targets=result.targets.Take(limit).ToList();
                    result.cursor=result.targets.Last().id;
                }
            }
            foreach(var t in result.targets){
                var bookmark=saved.Find(s=>s.id==t.id);
                if(bookmark!=null){t.favorite=bookmark.favorite;t.isDefault=bookmark.isDefault;}
            }
            if(exact!=null && result.targets.Count==0)return Reply.Fail("target_missing","当前账号没有可用的目标会话，可能已归档或删除。");
            return result;
        }
        internal static Reply Bookmark(string id,bool favorite,bool isDefault)
        {
            if(!PushSpec.ValidTarget(id))return Reply.Fail("invalid","请指定会话 UUID。");
            id=new Guid(id).ToString("D");
            var r=favorite || isDefault?List(null,null,id):null;
            if(r!=null && !r.ok)return r;
            lock(gate){
                var book=Saved();book.RemoveAll(t=>t.id==id);
                if(isDefault)foreach(var old in book)old.isDefault=false;
                if(r!=null){
                    var t=r.targets.Single();t.favorite=favorite;t.isDefault=isDefault;book.Insert(0,t);
                }
                if(book.Count>100)return Reply.Fail("invalid","最多保留 100 个已绑定会话。");
                Directory.CreateDirectory(Path.GetDirectoryName(Book));
                string tmp=Book+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    File.WriteAllText(tmp,PushSecret.Seal(book),Common.Utf8);
                    if(File.Exists(Book))File.Replace(tmp,Book,null);else File.Move(tmp,Book);
                }finally{if(File.Exists(tmp))File.Delete(tmp);}
                return new Reply{targets=book};
            }
        }
    }

    // Runs under the interactive user's non-elevated token. Nothing here reads
    // Codex's private database or sends an experiment command through a shell.
    internal sealed class CodexClient : IDisposable
    {
        static string Find()
        {
            if(Common.Demo || Common.Elevated())throw new Problem("elevation","请在本人的普通用户窗口连接 Codex。");
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OpenAI","Codex","bin");
            if(Directory.Exists(folder)){
                var first=Directory.EnumerateDirectories(folder).Select(d=>Path.Combine(d,"codex.exe"))
                    .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if(first!=null)return first;
            }
            foreach(string item in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
                string path=item.Trim().Trim('"');
                if(!Path.IsPathRooted(path) || path.StartsWith(@"\\") || path.Length<3 || path[1]!=':')continue;
                var file=Path.Combine(path,"codex.exe");
                if(File.Exists(file))return file;
            }
            throw new Problem("no_codex","找不到 codex.exe，请安装 Codex 桌面端并使用本人账号登录。");
        }
        internal static Process Begin(string exe,string args)
        {
            var start=new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,
                WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            start.EnvironmentVariables.Remove("CODEX_THREAD_ID");start.EnvironmentVariables.Remove("CODEX_SESSION_ID");
            return Process.Start(start);
        }
        readonly string exe;
        readonly Process rpc;
        int seq;
        public CodexClient()
        {
            exe=Find();
            rpc=Begin(exe,"app-server --stdio");
            rpc.BeginErrorReadLine();
            try{
                Call("initialize",new {clientInfo=new{name="lab_gpu_queue",version=BuildVersion.Value,title=Common.ProductName}});
                Send(new{method="initialized",@params=new{}});
            }catch{Dispose();throw;}
        }
        void Send(object data)
        {
            byte[] bytes=Common.Utf8.GetBytes(Common.Json(data)+"\n");
            rpc.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
            rpc.StandardInput.BaseStream.Flush();
        }
        static string Field(Map m,string key){return m.ContainsKey(key)?m[key] as string:null;}
        Map Call(string method,object args)
        {
            int id=++seq;
            Send(new{id,method,@params=args});
            var stop=Stopwatch.StartNew();
            while(true){
                var read=rpc.StandardOutput.ReadLineAsync();
                if(!read.Wait(Math.Max(0,12000-(int)stop.ElapsedMilliseconds)))throw new Problem("timeout","等待 Codex 响应超时。");
                if(read.Result==null)throw new Problem("unavailable","Codex 已断开，请检查本机安装和登录状态。");
                var msg=new System.Web.Script.Serialization.JavaScriptSerializer{
                    MaxJsonLength=Common.MaxJsonChars,RecursionLimit=96}.Deserialize<Map>(read.Result);
                if(msg.ContainsKey("method")){
                    // A headless helper has no authority to answer approval requests.
                    if(msg.ContainsKey("id")){
                        Send(new{id=msg["id"],error=new{code=-32601,message="Interactive approval required in Codex Desktop"}});
                        throw new Problem("approval","请在 Codex 桌面端检查需要确认的操作。");
                    }
                    continue;
                }
                if(!msg.ContainsKey("id") || !id.Equals(msg["id"]))continue;
                if(msg.ContainsKey("error")){
                    var error=Field((Map)msg["error"],"message")??"";
                    if(error.IndexOf("active writer",StringComparison.OrdinalIgnoreCase)>=0)
                        throw new Problem("busy","原会话正在处理消息。");
                    throw new Problem("rpc","Codex 无法完成本次请求，请检查版本和会话状态。");
                }
                return (Map)msg["result"];
            }
        }
        internal Reply List(string search,string cursor,string exact,int limit=32)
        {
            // Read the metadata index only. Repair scans can change updated_at between
            // two pages and skip a thread, especially for same-second updates.
            var query=new Map{{"currentAccountOnly",true},{"archived",false},{"useStateDbOnly",true},{"sortKey","updated_at"},
                {"limit",limit},{"sourceKinds",new[]{"vscode","appServer","cli"}},{"modelProviders",new string[0]}};
            if(exact!=null)query.Add("includedThreadIds",new[]{exact});
            if(!String.IsNullOrWhiteSpace(search))query.Add("searchTerm",Common.Clean(search,128));
            var reply=new Reply{targets=new List<AgentTarget>()};
            // Codex paginates before filtering by desktop origin. Skip empty pages
            // within a small budget and keep any remaining cursor for the caller.
            for(int pageIndex=0;pageIndex<4;pageIndex++){
                if(!String.IsNullOrEmpty(cursor))query["cursor"]=cursor;
                var page=Call("thread/list",query);
                AppendTargets(reply,page,exact);
                reply.cursor=exact==null?Field(page,"nextCursor"):null;
                if(String.IsNullOrEmpty(reply.cursor))break;
                if(reply.cursor==cursor)throw new Problem("invalid_cursor","会话列表无法继续翻页，请重新查询。");
                if(reply.targets.Count>0)break;
                cursor=reply.cursor;
            }
            return reply;
        }
        static void AppendTargets(Reply reply,Map page,string exact)
        {
            foreach(Map row in (IList)page["data"]){
                string id=Field(row,"id");
                if(!PushSpec.ValidTarget(id) || (exact!=null && id!=exact) || Field(row,"originator")!="Codex Desktop" ||
                   (row.ContainsKey("ephemeral") && true.Equals(row["ephemeral"])))continue;
                var title=Common.Clean(Field(row,"name"),100);
                reply.targets.Add(new AgentTarget{id=id,title=title.Length>0?title:"未命名会话 · "+id.Substring(0,8),
                    cwd=Common.Clean(Field(row,"cwd"),500),updatedAt=Convert.ToInt64(row["updatedAt"])});
            }
        }
        internal bool Resume(string id)
        {
            try{Call("thread/resume",new{threadId=id,excludeTurns=true});return true;}
            catch(Problem p){if(p.Code=="busy")return false;throw;}
        }
        internal string Observe(PushPacket p,bool reconcile=false)
        {
            // Summary includes user text, without loading command output or tool
            // payloads. A busy writer may finish a burst before we reconnect.
            string cursor=null;
            long earliest=p.createdAt==null?0:(long)(Common.Date(p.createdAt)-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds-120;
            for(int i=0;i<(reconcile?16:1);i++){
                var page=Call("thread/turns/list",new{threadId=p.target,itemsView="summary",limit=16,cursor,sortDirection="desc"});
                string result=FindMessage(page,p);
                if(result!=null)return result;
                string next=Field(page,"nextCursor");
                if(String.IsNullOrEmpty(next) || cursor==next)break;
                var last=((IList)page["data"]).Cast<Map>().LastOrDefault();
                if(last==null || (last.ContainsKey("startedAt") && last["startedAt"]!=null &&
                    Convert.ToInt64(last["startedAt"])<earliest))break;
                cursor=next;
            }
            return null;
        }
        static string FindMessage(Map page,PushPacket p)
        {
            var prefix="["+Common.ProductName+" · "+p.id+"]";
            foreach(Map turn in (IList)page["data"]){
                foreach(Map item in (IList)turn["items"]){
                    if(Field(item,"type")!="userMessage")continue;
                    foreach(Map chunk in (IList)item["content"]){
                        if(!(Field(chunk,"text")??"").StartsWith(prefix,StringComparison.Ordinal))continue;
                        // Delivery is distinct from the experiment outcome or the model's success.
                        string status=Field(turn,"status");
                        return status=="completed" || status=="failed" || (status=="interrupted" && turn["completedAt"]!=null)
                            ?"delivered":"processing";
                    }
                }
            }
            return null;
        }
        internal string Enqueue(PushPacket p,out bool resumeFailed)
        {
            string args="queue --thread "+Native.Quote(p.target)+" --message "+Native.Quote(p.text)+(p.wake?" --resume":"");
            if(args.Length>31000)throw new Problem("length","推送消息过长。");
            using(var cli=Begin(exe,args)){
                cli.StandardInput.Close();
                var output=cli.StandardOutput.ReadToEndAsync();
                var error=cli.StandardError.ReadToEndAsync();
                if(!cli.WaitForExit(15000)){try{cli.Kill();}catch{}throw new Problem("ambiguous","未取得入队回执。");}
                if(!Task.WaitAll(new Task[]{output,error},3000))throw new Problem("ambiguous","等待会话回执超时，请核对目标会话。");
                var match=Regex.Match(output.Result,@"Queued message ([0-9a-fA-F-]+) for thread ([0-9a-fA-F-]+)");
                if(!match.Success || match.Groups[2].Value!=p.target)
                    throw new Problem("ambiguous","未确认消息是否入队，请核对目标会话。");
                resumeFailed=error.Result.IndexOf("could not resume",StringComparison.OrdinalIgnoreCase)>=0;
                return match.Groups[1].Value;
            }
        }
        public void Dispose()
        {
            try{rpc.StandardInput.Close();if(!rpc.WaitForExit(1500))rpc.Kill();}catch{}
            rpc.Dispose();
        }
    }

    internal static class CodexDelivery
    {
        internal static int Run(string id,string key)
        {
            if(Common.Demo || Common.Elevated() || !Common.ValidId(id) || !Common.ValidId(key))return 2;
            Func<string,string,string,Reply> report=(status,message,receipt)=>Wire.Call(new Request{
                op="push-worker",ticketId=id,deliveryKey=key,deliveryState=status,target=message,receipt=receipt});
            Reply r=null;
            for(int i=0;i<30;i++){
                r=report("fetch",null,null);
                if(r.code!="starting")break;
                Thread.Sleep(50);
            }
            if(!r.ok || r.delivery==null || r.delivery.id!=id)return 2;
            return Send(r.delivery,report);
        }
        internal static int Send(PushPacket p,Func<string,string,string,Reply> report)
        {
            bool sending=false,accepted=p.receipt!=null,checking=p.state=="checking" || p.state=="processing";
            // Only a positively unsent packet may cross the queue boundary.
            if(!accepted && !checking && p.state!="pending")return 2;
            try{
                using(var client=new CodexClient()){
                    if(client.List(null,null,p.target).targets.Count!=1){
                        report(accepted?"wake_failed":checking?"uncertain":"failed","目标会话不属于当前账号、已归档或被删除。",null);
                        return 1;
                    }
                    bool resume=p.wake && accepted;
                    if(!accepted && !checking){
                        if(!report("sending",null,null).ok)return 2;
                        sending=true;
                        string receipt=client.Enqueue(p,out resume);
                        accepted=true;p.receipt=receipt;
                        if(!report("queued",resume?"已入队，正在尝试恢复会话。":"已排入会话。",receipt).ok)return 2;
                    }
                    string found=client.Observe(p,checking || !sending);
                    if(checking && found==null){
                        report("uncertain","没有查到对应消息，重发前请手动核实。",null);return 1;
                    }
                    bool owned=(resume || (p.wake && !checking)) && found==null && client.Resume(p.target);
                    var timer=Stopwatch.StartNew();
                    while((owned && (found!=null || timer.Elapsed.TotalSeconds<18)) || timer.Elapsed.TotalSeconds<4){
                        if(found=="delivered" || (found=="processing" && !owned))break;
                        Thread.Sleep(owned?(timer.Elapsed.TotalSeconds>30?5000:1200):600);
                        found=client.Observe(p);
                    }
                    if(found=="delivered")report("delivered","已在原会话记录中确认收到。",null);
                    else if(found=="processing")report("processing","会话已开始处理。",null);
                    else report(owned?"waking":"waiting","已入队，等待会话读取。",null);
                    return 0;
                }
            }catch(Problem ex){
                string status=checking?"uncertain":accepted?(ex.Code=="approval"?"wake_failed":"waking"):
                    (sending && ex.Code!="length")?"uncertain":ex.Code=="length"?"failed":"offline";
                report(status,ex.Message,null);return 1;
            }catch{
                report(accepted?"waking":sending || checking?"uncertain":"offline","Codex 暂不可用，请检查登录状态。",null);return 1;
            }
        }
    }
}
