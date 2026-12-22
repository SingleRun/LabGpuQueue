using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace LabQueue
{
    public sealed class MailSelection
    {
        public bool ready,success,failure,timeout,cancelled;
        internal bool Any { get {return ready||success||failure||timeout||cancelled;} }
        internal bool Includes(string status)
        {
            switch(status) {
                case "succeeded":case "released":return success;
                case "failed":case "interrupted":return failure;
                case "timed_out":return timeout;
                case "cancelled":return cancelled;
                default:return false;
            }
        }
        internal static readonly string[] Events={"succeeded","failed","timed_out","cancelled"};
        internal static MailSelection From(bool turn,bool finish,string[] events)
        {
            if(events!=null && (events.Length==0 || events.Distinct().Count()!=events.Length ||
                events.Any(e=>!Events.Contains(e))))throw new Problem("invalid","结束事件为空、重复或不支持。");
            if(!turn && !finish && events==null)return null;
            var choices=events??(finish?Events.Take(3).ToArray():new string[0]);
            return new MailSelection{ready=turn,success=choices.Contains("succeeded"),failure=choices.Contains("failed"),
                timeout=choices.Contains("timed_out"),cancelled=choices.Contains("cancelled")};
        }
    }

    // Only this projection may cross the pipe. No storage keys, full recipient or SMTP secret.
    public sealed class MailView
    {
        public bool enabled,bound,simulated;
        public string address,sender,test,challenge,expires,feedback,demoCode,warning;
    }
    public sealed class MailTicket
    {
        public string state="pending",next,deadline;
        public int attempts;
        public string eventType,occurredAt;
        public int? exitCode;
        public bool commandRunning;
        public int renewWindowMinutes;
    }
    internal sealed class Binding
    {
        public string address,key;
    }
    internal sealed class MailBook
    {
        public string sender,password;
        public Dictionary<string,Binding> recipients=new Dictionary<string,Binding>();
    }
    internal sealed class Letter
    {
        public string From,Password,To,Subject,Body;
        public Action<string> Feedback;
        public MailTicket Ticket;
        public bool Simulated;
    }
    internal sealed class MailCenter
    {
        sealed class Challenge
        {
            public string Address,Code,Feedback;
            public DateTime Issued;
            public int Errors;
            public bool Sent;
        }
        readonly string path;
        readonly bool demo;
        readonly Dictionary<string,Challenge> codes=new Dictionary<string,Challenge>();
        readonly Dictionary<string,DateTime> lastRequest=new Dictionary<string,DateTime>();
        readonly Queue<Letter> immediate=new Queue<Letter>();
        MailBook book;
        string warning,test;
        DateTime testRequested;
        bool busy;
        int generation;

        internal MailCenter(string directory)
        {
            path=Path.Combine(directory,"mail.dat");
            demo=Common.Demo;
            book=new MailBook();
            try {
                if(File.Exists(path)){
                    var data=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
                    try {
                        var loaded=Common.Parse<MailBook>(Common.Utf8.GetString(data));
                        if(loaded==null || loaded.recipients==null)throw new InvalidDataException();
                        book=loaded;
                    }finally{Array.Clear(data,0,data.Length);}
                }
            }catch{warning="邮件配置无法解密或读取，请管理员检查服务账户和 mail.dat。";}
        }
        // The Windows service uses its own DPAPI identity. Write atomically before publishing changes.
        void Store(MailBook value)
        {
            var data=Common.Utf8.GetBytes(Common.Json(value));
            try {
                var encrypted=ProtectedData.Protect(data,null,DataProtectionScope.CurrentUser);
                string temp=path+".tmp";
                File.WriteAllBytes(temp,encrypted);
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
                book=value;
            }finally{Array.Clear(data,0,data.Length);}
        }
        bool Enabled {get{return warning==null && (demo || (!String.IsNullOrEmpty(book.sender) && !String.IsNullOrEmpty(book.password)));}}
        static string Mask(string address)
        {
            int at=address.IndexOf('@');
            return address.Substring(0,Math.Min(at-1,4))+"***"+address.Substring(at);
        }
        internal static bool Valid(string address)
        {
            if(String.IsNullOrEmpty(address) || address.Length>254 || address.IndexOf('@')>64 ||
                address.Contains("..") || address.StartsWith(".") || address.Contains(".@"))return false;
            return Regex.IsMatch(address,@"\A[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}\z");
        }
        internal MailView View(Caller c,bool details)
        {
            Binding binding;
            bool bound=book.recipients.TryGetValue(c.Sid,out binding);
            var view=new MailView{enabled=Enabled,bound=bound,simulated=demo};
            if(!details)return view;
            if(bound)view.address=Mask(binding.address);
            if(c.Admin){view.sender=demo?"preview@example.invalid":book.sender;view.test=test;view.warning=warning;}
            Challenge challenge;
            if(codes.TryGetValue(c.Sid,out challenge) && DateTime.UtcNow<challenge.Issued.AddMinutes(10)){
                view.challenge=Mask(challenge.Address);
                view.expires=challenge.Issued.AddMinutes(10).ToString("o");
                view.feedback=challenge.Feedback;
                if(demo && challenge.Sent)view.demoCode=challenge.Code;
            }
            return view;
        }
        internal Reply Bind(string sid,Record job,MailSelection options)
        {
            if(options==null)return null;
            if(!options.Any)return Reply.Fail("invalid","请至少选择一个邮件提醒事件。");
            if(!Enabled)return Reply.Fail("mail_disabled","管理员尚未配置发件邮箱，或邮件服务不可用。");
            Binding user;
            if(!book.recipients.TryGetValue(sid,out user))return Reply.Fail("mail_unbound","请先在看板的「邮件提醒」中验证收件邮箱。");
            job.notify=options;job.mailKey=user.key;
            return null;
        }
        static string NewCode()
        {
            var bytes=new byte[4];
            using(var rng=RandomNumberGenerator.Create()){
                uint value;
                do {rng.GetBytes(bytes);value=BitConverter.ToUInt32(bytes,0);}while(value>=4294000000U);
                return (value%1000000).ToString("D6");
            }
        }
        void UpdateBinding(string sid,string address)
        {
            var copy=new MailBook{sender=book.sender,password=book.password,recipients=new Dictionary<string,Binding>(book.recipients)};
            if(address==null)copy.recipients.Remove(sid);
            else if(!copy.recipients.ContainsKey(sid) || copy.recipients[sid].address!=address)
                copy.recipients[sid]=new Binding{address=address,key=Guid.NewGuid().ToString("N")};
            Store(copy);
            codes.Remove(sid);
        }
        Letter Create(string to,string subject,string body)
        {
            return new Letter{From=demo?"preview@example.invalid":book.sender,Password=demo?null:book.password,
                To=to,Subject=Common.ProductName+" · "+subject,Body=body,Simulated=demo};
        }
        internal Reply Configure(Caller caller,Request req)
        {
            string sid=caller.Sid, address=(req.address??"").Trim();
            var now=DateTime.UtcNow;
            if(warning!=null)return Reply.Fail("mail_storage","邮件配置暂时不可用，请管理员检查。");
            try {
                switch(req.op){
                    case "mail-set":case "mail-clear":
                        if(!caller.Admin)return Reply.Fail("denied","仅提升权限的管理员可管理发件邮箱。");
                        if(demo)return Reply.Fail("demo","体验模式仅模拟发信，无需真实密码。");
                        var updated=new MailBook{recipients=book.recipients};
                        if(req.op=="mail-set"){
                            if(!Valid(address) || !address.EndsWith(".bjut.edu.cn",StringComparison.OrdinalIgnoreCase)
                                && !address.EndsWith("@bjut.edu.cn",StringComparison.OrdinalIgnoreCase))
                                return Reply.Fail("invalid","请填写完整的北京工业大学发件邮箱。");
                            if(String.IsNullOrWhiteSpace(req.mailSecret) || req.mailSecret.Length>256 || req.mailSecret.Any(Char.IsControl))
                                return Reply.Fail("invalid","请填写邮箱的客户端专用密码。");
                            updated.sender=address;updated.password=req.mailSecret;
                        }
                        Store(updated);
                        immediate.Clear();codes.Clear();test=null;testRequested=DateTime.MinValue;generation++;
                        break;
                    case "mail-test":
                        if(!caller.Admin)return Reply.Fail("denied","仅管理员可测试发件邮箱。");
                        if(!Enabled)return Reply.Fail("mail_disabled","请先配置发件邮箱。");
                        if((now-testRequested).TotalSeconds<30)return Reply.Fail("rate_limit","请在 30 秒后重试。");
                        testRequested=now;test="等待发送";
                        var probe=Create(demo?"preview@example.invalid":book.sender,"发送测试","发信设置测试。收到这封邮件表示学校邮箱已经成功发送测试邮件。");
                        probe.Feedback=message=>test=message;
                        immediate.Enqueue(probe);
                        break;
                    case "mail-code":
                        if(!Enabled)return Reply.Fail("mail_disabled","请联系管理员配置发件邮箱。");
                        if(!Valid(address))return Reply.Fail("invalid","请填写单个有效收件邮箱。");
                        DateTime last;
                        if((lastRequest.TryGetValue(sid,out last) && (now-last).TotalSeconds<60) ||
                            immediate.Count>=32 || codes.Any(kv=>String.Equals(kv.Value.Address,address,StringComparison.OrdinalIgnoreCase)
                                && (now-kv.Value.Issued).TotalSeconds<60))
                            return Reply.Fail("rate_limit","验证码发送过于频繁，请稍后再试。");
                        foreach(var key in codes.Where(x=>now>=x.Value.Issued.AddMinutes(10)).Select(x=>x.Key).ToArray())codes.Remove(key);
                        foreach(var key in lastRequest.Where(x=>now>=x.Value.AddMinutes(1)).Select(x=>x.Key).ToArray())lastRequest.Remove(key);
                        var challenge=new Challenge{Address=address,Code=NewCode(),Issued=now,Feedback="验证码等待发送"};
                        lastRequest[sid]=now;codes[sid]=challenge;
                        var letter=Create(address,"验证收件邮箱","你的邮箱验证码为 "+challenge.Code+"，10 分钟内有效。\r\n如非本人操作，请忽略此邮件。");
                        letter.Feedback=message=>{challenge.Feedback=message;challenge.Sent=message==Sent;};
                        immediate.Enqueue(letter);
                        break;
                    case "mail-confirm":
                        Challenge pending;
                        if(!codes.TryGetValue(sid,out pending) || now>=pending.Issued.AddMinutes(10))
                            return Reply.Fail("expired","验证码已过期，请重新获取。");
                        if(!pending.Sent)return Reply.Fail("mail_pending","验证码尚未发出，请检查发送状态。");
                        if(pending.Code!=req.verification){
                            if(++pending.Errors>=5){codes.Remove(sid);return Reply.Fail("expired","验证失败次数过多，请重新获取。");}
                            return Reply.Fail("invalid","验证码不正确。");
                        }
                        UpdateBinding(sid,pending.Address);break;
                    case "mail-remove":UpdateBinding(sid,null);break;
                    default:return Reply.Fail("invalid","不支持的邮件操作。");
                }
                return new Reply{mail=View(caller,true)};
            }catch{return Reply.Fail("mail_storage","保存邮件设置失败，请检查服务账户及数据目录权限。");}
        }
        string Sent {get{return demo?"已模拟发送":"发件服务器已接收";}}
        static string Beijing(string at)
        {
            return Common.Date(at).AddHours(8).ToString("yyyy-MM-dd HH:mm:ss")+"（北京时间）";
        }
        internal static string Content(Record job,MailTicket ticket,bool turn)
        {
            string head="实验名称　"+job.name+"\r\n任务编号　"+job.id+"\r\n";
            if(turn){
                if(job.status=="paused")return head+"已轮到你，GPU 名额保留至 "+Beijing(job.pauseUntil)+
                    "。任务已暂停，未自动执行。最后 "+job.renewWindowMinutes+" 分钟可手动续钟，到期后将自动冻结。";
                if(ticket.deadline!=null)return head+"已轮到你使用 GPU。请在 "+Beijing(ticket.deadline)+" 前启动实验并在看板认领进程或确认开始。";
                return head+(job.Manual?"已轮到你，自行启动的实验已登记使用 GPU。":"已轮到你，调度器已启动自动执行。")+"\r\n开始时间　"+Beijing(job.startedAt);
            }
            if(ticket.eventType!=null)
            {
                return head+"任务"+Labels.State(ticket.eventType)+"，已自动暂停。\r\n发生时间　"+Beijing(ticket.occurredAt)+
                    (ticket.exitCode.HasValue?"\r\n退出码　"+ticket.exitCode:"")+
                    "\r\n当时的 GPU 名额保留至 "+Beijing(ticket.deadline)+"，最后 "+ticket.renewWindowMinutes+" 分钟可续钟。"+
                    (ticket.commandRunning?"\r\n超时时原命令仍在运行。继续任务将取消运行时限。倒计时到期仍在运行时将强制停止命令及子进程。":
                    job.Manual?"\r\n自行启动的程序由你管理，调度器不会关闭它。":"\r\n命令和日志已保留，可在看板核对后重试。")+
                    "\r\n当前状态和截止时间请以看板为准。";
            }
            string state=job.status=="released"?"名额已释放":Labels.State(job.status);
            return head+"任务状态　"+state+"\r\n结束时间　"+Beijing(job.endedAt)+
                (job.startedAt==null?"":"\r\n运行时长　"+(job.runTicks>0?Labels.Duration(TimeSpan.FromTicks(job.runTicks)):Labels.Span(job.startedAt,job.endedAt)))+
                (job.exitCode.HasValue?"\r\n退出码　"+job.exitCode:"")+
                (job.Manual?"\r\n自行启动的程序由你管理，请在原应用中核对运行结果。":"");
        }

        // Called under the scheduler lock. A single worker owns the actual SMTP exchange outside it.
        internal Letter Take(List<Record> jobs,out bool changed)
        {
            changed=false;
            if(busy)return null;
            if(immediate.Count>0){busy=true;return immediate.Dequeue();}
            var now=DateTime.UtcNow;
            foreach(var job in jobs){
                if(job.notify==null)continue;
                int count=job.pauseMail==null?0:job.pauseMail.Count;
                for(int i=0;i<count+2;i++){
                    bool turn=i==0;
                    var item=turn?job.turnMail:i<=count?job.pauseMail[i-1]:job.endMail;
                    if(item==null || item.state!="pending")continue;
                    // Read the current deadline at delivery time, including any extensions.
                    if(turn && job.status=="paused")item.deadline=job.pauseUntil;
                    // A fast manual start keeps the turn reminder without an obsolete deadline.
                    if(turn && item.deadline!=null && job.status=="running")item.deadline=null;
                    Binding recipient;
                    if(!Enabled || !book.recipients.TryGetValue(job.sid,out recipient) || job.mailKey!=recipient.key ||
                        (turn && item.deadline!=null && ((job.status!="ready" && job.status!="paused") || now>=Common.Date(item.deadline))) ||
                        (turn && item.attempts>0 && job.endedAt!=null)){
                        item.state="skipped";changed=true;continue;
                    }
                    if(item.next!=null && Common.Date(item.next)>now)continue;
                    string subject=turn?"已轮到你":item.eventType!=null?"任务"+Labels.State(item.eventType)+" · 自动暂停":job.status=="released"?"名额已释放":"任务"+Labels.State(job.status);
                    var mail=Create(recipient.address,subject,Content(job,item,turn));
                    mail.Ticket=item;busy=true;
                    return mail;
                }
            }
            return null;
        }
        internal bool Delivering {get{return busy || immediate.Count!=0;}}
        internal bool Healthy {get{return warning==null;}}
        internal int Generation {get{return generation;}}
        internal bool Complete(Letter letter,int version,string failure,bool retry)
        {
            busy=false;
            var item=letter.Ticket;
            if(version!=generation){
                if(item!=null)item.state="skipped";
                return item!=null;
            }
            if(letter.Feedback!=null)letter.Feedback(failure??Sent);
            if(item==null)return false;
            item.attempts++;
            if(failure==null)item.state=demo?"simulated":"sent";
            else if(!retry || item.attempts>=3)item.state="failed";
            else item.next=DateTime.UtcNow.AddSeconds(item.attempts==1?15:60).ToString("o");
            return true;
        }
    }
}
