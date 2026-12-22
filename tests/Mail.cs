using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace LabQueue
{
    internal static partial class Tests
    {
        // A duplex SMTP fixture. No socket, TLS exception, school account or real recipient.
        sealed class SmtpScript : MemoryStream
        {
            readonly StringBuilder output=new StringBuilder();
            internal SmtpScript(string input):base(Encoding.ASCII.GetBytes(input)){}
            public override void Write(byte[] buffer,int offset,int count){output.Append(Encoding.ASCII.GetString(buffer,offset,count));}
            internal string Sent {get{return output.ToString();}}
        }
        static void MailProtocol()
        {
            var msg=new Letter{From="lab@bjut.edu.cn",To="mailbox@example.invalid",Password="fake-secret",
                Subject="实验室GPU排队 · 任务已完成",Body="多行中文测试\r\n.\r\n正文"};
            string start="220 ready\r\n250-host\r\n250-AUTH LOGIN PLAIN\r\n250 AUTH=LOGIN PLAIN\r\n334 user\r\n334 pass\r\n";
            using(var script=new SmtpScript(start+"235 ok\r\n250 ok\r\n250 ok\r\n354 begin\r\n250 queued\r\n221 bye\r\n")){
                SchoolSmtp.Exchange(script,msg);
                Check(script.Sent.Contains("AUTH LOGIN\r\n"+Convert.ToBase64String(Common.Utf8.GetBytes(msg.From))+"\r\n") &&
                    script.Sent.Contains("RCPT TO:<"+msg.To+">\r\nDATA\r\n") && !script.Sent.Contains(msg.Password) &&
                    script.Sent.Contains(Convert.ToBase64String(Common.Utf8.GetBytes(msg.Body))) && script.Sent.EndsWith("\r\n.\r\nQUIT\r\n"),
                    "SMTP submission uses campus LOGIN, UTF-8 MIME and one verified recipient");
            }
            using(var script=new SmtpScript(start+"535 auth failed fake-secret\r\n")){
                try{SchoolSmtp.Exchange(script,msg);throw new Exception("expected rejection");}
                catch(MailFailure ex){Check(!ex.Retry && !ex.Message.Contains("fake-secret") && !script.Sent.Contains("MAIL FROM"),
                    "SMTP auth failures are sanitized and stop before delivery");}
            }
            using(var script=new SmtpScript("421 temporarily unavailable\r\n")){
                try{SchoolSmtp.Exchange(script,msg);throw new Exception("expected temporary error");}
                catch(MailFailure ex){Check(ex.Retry,"SMTP 4xx errors are retryable");}
            }
            Check(!MailCenter.Valid("x@b.cn\r\nBcc: other@b.cn") && !MailCenter.Valid("a@b.cn,c@b.cn") &&
                !MailCenter.Valid("bad..x@a.cn") && MailCenter.Valid("lab+gpu@emails.bjut.edu.cn"),
                "reject address lists and header injection, allow personal subaddresses");
        }
        static void MailTimeout(Scheduler q,Caller me,Caller other)
        {
            var request=Manual("SMTP timeout");request.notify=MailSelection.From(false,false,new[]{"cancelled"});
            var waiting=q.Handle(me,request).task;
            Op(q,me,"cancel",waiting.id);
            var ticket=q.state.jobs.Single(x=>x.id==waiting.id).endMail;
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start();
            try{
                // This loopback peer accepts a TCP connection but withholds its TLS reply.
                // Exercise the production timeouts while independently dispatching another SID.
                var address=(IPEndPoint)server.LocalEndpoint;
                var accept=server.AcceptTcpClientAsync();
                var elapsed=Stopwatch.StartNew();
                var worker=Task.Run(()=>q.DeliverOne(m=>SchoolSmtp.SendConnected(m,c=>c.Connect(address))));
                if(!accept.Wait(3000))throw new Exception("Loopback SMTP test never connected");
                using(var peer=accept.Result){
                    q.Observe(Gpu.Simulation());
                    var dispatch=Stopwatch.StartNew();
                    var next=q.Handle(other,Manual("next during SMTP timeout")).task;
                    q.Tick();
                    dispatch.Stop();
                    Check(q.Running.id==next.id && !worker.IsCompleted && dispatch.ElapsedMilliseconds<2000,
                        "next user receives a slot before the stalled TLS connection times out");
                    Op(q,other,"finish",next.id);
                    Check(worker.Wait(26000) && elapsed.ElapsedMilliseconds>=5000 && ticket.state=="pending" && ticket.attempts==1,
                        "real socket timeout schedules a retry without blocking the scheduler");
                    Console.WriteLine("Loopback SMTP timeout {0} ms, next account dispatch {1} ms",elapsed.ElapsedMilliseconds,dispatch.ElapsedMilliseconds);
                }
            }finally{server.Stop();}
            Check(!q.DeliverOne(m=>{}) && Common.Date(ticket.next)>DateTime.UtcNow.AddSeconds(10),"first delayed retry has a 15-second backoff");
            ticket.next=Common.Now();
            q.DeliverOne(m=>{throw new IOException("transient");});
            Check(ticket.attempts==2 && !q.DeliverOne(m=>{}) && Common.Date(ticket.next)>DateTime.UtcNow.AddSeconds(55),
                "second delayed retry has a 60-second backoff");
            ticket.next=Common.Now();
            q.DeliverOne(m=>{throw new IOException("transient");});
            Check(ticket.attempts==3 && ticket.state=="failed" && !q.DeliverOne(m=>{}),
                "failed SMTP delivery stops after a maximum of three attempts");
        }
        static void MailTests(string root)
        {
            MailProtocol();
            var dir=Path.Combine(root,"mail");
            var me=User("student");var other=User("second");var admin=User("root");admin.Admin=true;
            me.Sid=Common.Sid;
            var sender=new Request{op="mail-set",address="lab@bjut.edu.cn",mailSecret="test-password-not-real"};
            var options=MailSelection.From(true,true,null);
            var req=Manual("测试实验");req.notify=options;
            string id;
            var details=new Request{op="status",mailDetails=true};
            Check(options.ready && options.Includes("succeeded") && options.Includes("released") && options.Includes("interrupted")
                && options.Includes("failed") && options.Includes("timed_out") && !options.Includes("cancelled"),
                "finish defaults cover success, release, failure, interruption and timeout, excluding cancellation");
            using(var q=new Scheduler(dir,new Options())){
                Check(q.Handle(me,req).code=="mail_disabled" && q.Waiting().Count==0,"notifications fail explicitly when the sender is unavailable");
                Check(q.Handle(me,sender).code=="denied" && Op(q,me,"mail-test").code=="denied" && Op(q,me,"mail-clear").code=="denied",
                    "only administrators can set, test or clear the sender");
                var wrong=new Request{op="mail-set",address="lab@bjut.edu.cn.invalid",mailSecret="x"};
                Check(q.Handle(admin,wrong).code=="invalid","sender restricted to campus addresses");
                var saved=q.Handle(admin,sender);
                Check(saved.ok && saved.mail.sender==sender.address && !Common.Json(saved).Contains(sender.mailSecret) &&
                    q.Handle(me,details).mail.sender==null,"no password echo or sender disclosure to members");
                Check(Op(q,admin,"mail-test").ok,"administrator test message accepted");
                Letter sent=null;
                q.DeliverOne(m=>sent=m);
                Check(sent.To==sender.address && sent.From==sender.address && sent.Password==sender.mailSecret,"administrator test is addressed only to the sender");
                Check(q.Handle(me,req).code=="mail_unbound" && q.Waiting().Count==0,"unverified requests cannot reserve queue capacity");
                var code=new Request{op="mail-code",address="student@example.invalid"};
                Check(q.Handle(me,code).ok && q.Handle(me,code).code=="rate_limit","verification messages have a per-account cooldown");
                q.DeliverOne(m=>sent=m);
                string pin=Regex.Match(sent.Body,@"\d{6}").Value;
                Check(sent.To==code.address && pin.Length==6 && q.Handle(me,details).mail.demoCode==null &&
                    q.Handle(other,details).mail.challenge==null,"one-time code never returned by the real service");
                var confirm=new Request{op="mail-confirm",verification=pin};
                Check(!q.Handle(other,confirm).ok && !q.Handle(me,new Request{op="mail-confirm",verification="0000000"}).ok,
                    "code verification is isolated by Windows SID");
                var verified=q.Handle(me,confirm);
                Check(verified.ok && verified.mail.bound && verified.mail.address=="stud***@example.invalid" && !q.Handle(me,confirm).ok,
                    "bound recipient is masked, verification is single-use");
                var raw=File.ReadAllBytes(Path.Combine(dir,"mail.dat"));
                Check(!Encoding.UTF8.GetString(raw).Contains(sender.mailSecret) && !Encoding.UTF8.GetString(raw).Contains(code.address),
                    "SMTP credentials and recipient book are DPAPI protected");
                id=q.Handle(me,req).task.id;
                Check(!File.ReadAllText(Path.Combine(dir,"queue.json")).Contains("@") &&
                    !q.Handle(other,details).mail.bound && Op(q,other,"get",id).task.notify==null &&
                    Op(q,admin,"get",id).task.notify==null,"queue file and other users cannot see recipient addresses or reminder choices");
                q.Observe(Gpu.Simulation());q.Tick();
                Check(q.Running.id==id && q.Running.turnMail.state=="pending","a manual turn persists an outbox entry with the reservation");
            }
            using(var q=new Scheduler(dir,new Options())){
                q.Observe(Gpu.Simulation());
                Check(q.Handle(me,details).mail.bound && q.Handle(admin,details).mail.sender==sender.address,"service restart retains sender and address bindings");
                Letter turn=null;
                var entered=new ManualResetEventSlim(false);var complete=new ManualResetEventSlim(false);
                var worker=Task.Run(()=>q.DeliverOne(m=>{turn=m;entered.Set();complete.Wait(5000);}));
                try{
                    Check(entered.Wait(2000) && turn.To=="student@example.invalid" && turn.Body.Contains("北京时间") && turn.Body.Contains("确认开始"),
                        "turn email contains the manual start deadline, including after a restart");
                    var run=Task.Run(()=>{Op(q,me,"start",id);Op(q,me,"finish",id);q.Handle(other,Manual("next"));q.Tick();return q.Running.sid;});
                    Check(run.Wait(2000) && run.Result==other.Sid,"a stalled SMTP transaction does not delay the next GPU user");
                }finally{complete.Set();worker.Wait();}
                Letter end=null;
                q.DeliverOne(m=>end=m);
                Check(end.Body.Contains("名额已释放") && !end.Body.Contains("实验成功") && !end.Body.Contains("退出码") &&
                    !q.DeliverOne(m=>{}) && Op(q,me,"get",id).task.finishDelivery=="sent","manual release sends one accurate result and no duplicate turn");
                var cancel=q.Handle(me,req).task;
                Op(q,me,"cancel",cancel.id);
                Check(!q.DeliverOne(m=>{}),"cancelled is opt-in");
                var picked=Manual("取消提醒");picked.notify=MailSelection.From(false,false,new[]{"cancelled"});
                var opted=q.Handle(me,picked).task;
                Op(q,admin,"cancel",opted.id);
                q.DeliverOne(m=>{throw new IOException("temporary");});
                var record=q.state.jobs.Single(j=>j.id==opted.id);
                Check(record.endMail.attempts==1 && record.endMail.state=="pending" && !q.DeliverOne(m=>{}),"transient error uses delayed retry without re-enqueueing the job");
                record.endMail.next=Common.Now();
                q.DeliverOne(m=>{throw new MailFailure("permanent");});
                Check(record.endMail.state=="failed" && record.status=="cancelled","permanent failure ends delivery without changing the experiment outcome");
                Op(q,other,"finish",q.Running.id);
                var late=q.Handle(me,req).task;
                q.Tick();q.Running.readyUntil=DateTime.UtcNow.AddMinutes(-1).ToString("o");q.Tick();
                Letter expired=null;q.DeliverOne(m=>expired=m);
                Check(expired.Body.Contains("超时") && Op(q,me,"get",late.id).task.readyDelivery=="skipped" && !q.DeliverOne(m=>{}),
                    "expired reservation suppresses stale turn mail but still sends selected timeout");
                Check(expired.Body.Contains("自动暂停") && expired.Body.Contains("续钟") && !expired.Body.Contains("结束时间"),
                    "timeout mail reports a reservation instead of announcing completion");
                Op(q,me,"cancel",late.id);
                var later=q.Handle(me,req).task;
                q.Tick();q.Running.readyUntil=DateTime.UtcNow.AddSeconds(-1).ToString("o");q.Tick();
                Op(q,me,"resume-task",later.id);Op(q,me,"finish",later.id);
                Letter firstEvent=null,lastEvent=null;
                q.DeliverOne(m=>firstEvent=m);q.DeliverOne(m=>lastEvent=m);
                Check(firstEvent.Body.Contains("自动暂停") && firstEvent.Subject.Contains("超时") &&
                    lastEvent.Subject.Contains("名额已释放") && !q.DeliverOne(m=>{}),
                    "retry before SMTP delivery preserves both the original timeout event and the later result");
                var quick=q.Handle(me,req).task;
                q.Tick();Op(q,me,"start",quick.id);
                Letter fast=null;q.DeliverOne(m=>fast=m);
                Check(fast.Body.Contains("已轮到你") && !fast.Body.Contains("确认开始"),"fast manual start retains one turn reminder without an obsolete deadline");
                Op(q,me,"finish",quick.id);q.DeliverOne(m=>{});
                using(var current=Process.GetCurrentProcess()){
                    var candidate=Native.DescribeProcess(current.Id,null);
                    Warm(q,candidate);
                    var claim=Adopt(candidate);claim.notify=options;
                    var adopted=q.Handle(me,claim).task;
                    Letter first=null,final=null;
                    q.DeliverOne(m=>first=m);
                    Op(q,me,"finish",adopted.id);
                    q.DeliverOne(m=>final=m);
                    Check(first.Body.Contains("已轮到你") && final.Body.Contains("名额已释放") && !q.DeliverOne(m=>{}),
                        "a direct claim triggers a single turn and release notification without controlling the external process");
                }
                MailTimeout(q,me,other);
                var next=q.Handle(me,picked).task;
                Op(q,me,"cancel",next.id);Op(q,me,"mail-remove");
                Check(!q.DeliverOne(m=>{}) && Op(q,me,"get",next.id).task.finishDelivery=="skipped",
                    "removing a binding prevents forwarding queued notifications");
                Check(Op(q,admin,"mail-clear").ok && !q.Handle(me,details).mail.enabled,"clearing global credentials disables new notifications");
            }
            File.WriteAllText(Path.Combine(dir,"mail.dat"),"damaged");
            using(var q=new Scheduler(dir,new Options())){
                Check(!q.Handle(me,details).mail.enabled && q.Handle(admin,details).mail.warning!=null && q.Handle(me,Manual("no email")).ok,
                    "damaged mail settings never block ordinary queue submissions");
            }
        }
    }
}
