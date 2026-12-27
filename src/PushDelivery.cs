using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace LabQueue
{
    internal sealed partial class Scheduler
    {
        sealed class DeliveryLease
        {
            public string id,sid,key,route;
            public int session,pid;
            public bool finished;
        }
        readonly Dictionary<string,DeliveryLease> deliveries=new Dictionary<string,DeliveryLease>();
        bool IsDelivering(string id){return deliveries.ContainsKey(id);}
        internal void WaitDeliveries()
        {
            var until=DateTime.UtcNow.AddSeconds(3);
            lock(gate)while(deliveries.Count>0 && DateTime.UtcNow<until)Monitor.Wait(gate,150);
        }
        PushTicket Ticket(DeliveryLease lease)
        {
            return state.pushes.Where(r=>r.sid==lease.sid).SelectMany(r=>r.events).FirstOrDefault(t=>t.id==lease.id);
        }
        static void Mark(PushTicket item,string status,string detail=null,int delay=0)
        {
            item.state=status;item.detail=detail;item.updatedAt=Common.Now();
            item.nextAt=delay>0?DateTime.UtcNow.AddSeconds(delay).ToString("o"):null;
        }
        // Only a helper launched for this delivery, under the owner's login, can
        // cross the send boundary. Persist "sending" before starting codex queue.
        Reply WorkerPush(Caller caller,Request req)
        {
            DeliveryLease lease;
            if(req.ticketId==null || !deliveries.TryGetValue(req.ticketId,out lease) || lease.sid!=caller.Sid ||
               lease.key!=req.deliveryKey || lease.finished)return Reply.Fail("denied","投递凭据无效。");
            if(lease.pid==0)return Reply.Fail("starting","等待投递进程就绪。");
            if(caller.Pid!=lease.pid)return Reply.Fail("denied","投递进程不匹配。");
            var item=Ticket(lease);
            if(item==null)return Reply.Fail("not_found","消息不存在。");
            var status=req.deliveryState;
            if(status=="fetch")return new Reply{delivery=item.Open()};
            var detail=Common.Clean(req.target,160);
            switch(status){
                case "sending":
                    if(state.pushes.Any(r=>r.paused && r.events.Contains(item)))return Reply.Fail("paused","该推送已暂停。");
                    if(item.state!="pending" || item.receipt!=null)return Reply.Fail("invalid_state","消息已处理。");
                    Mark(item,status);break;
                case "queued":
                    if(item.state!="sending" || String.IsNullOrWhiteSpace(req.receipt) || req.receipt.Length>80)
                        return Reply.Fail("invalid_state","回执无效。");
                    item.receipt=req.receipt;item.tries=0;
                    Mark(item,status,detail,30);break;
                case "offline":
                    Backoff(item,detail);lease.finished=true;break;
                case "uncertain":case "failed":case "delivered":case "wake_failed":
                    Mark(item,status,detail);lease.finished=true;break;
                case "processing":case "waking":case "waiting":
                    if(item.receipt==null && status!="processing")return Reply.Fail("invalid_state","缺少会话回执。");
                    item.tries++;
                    if(status=="waking" && item.tries>=6)Mark(item,"wake_failed","已入队，自动唤醒未成功。重试只会恢复会话。");
                    else Mark(item,status=="waiting"?"queued":status,detail,Math.Min(300,15*Math.Min(20,item.tries)));
                    lease.finished=true;break;
                default:return Reply.Fail("invalid","未知投递状态。");
            }
            Save();
            return new Reply();
        }
        static void Backoff(PushTicket item,string reason)
        {
            // Once launched, a lost response is ambiguous. Only reconcile in
            // this case, never automatically launch another queue command.
            if(item.state=="sending")item.state="checking";
            item.tries++;
            int delay=Math.Min(300,5*(1<<Math.Min(item.tries,6)));
            Mark(item,item.state,reason,delay);
        }
        internal bool StartDelivery()
        {
            lock(gate){
                if(stopped || frozen || checking || fault!=null || deliveries.Count>=4 || state.pushes.Count==0)return false;
                var occupied=new HashSet<string>(deliveries.Values.Select(d=>d.route));
                var now=DateTime.UtcNow;
                var open=state.pushes.Where(r=>!r.paused).SelectMany(r=>r.events.Where(t=>t.Pending).Select(t=>new{rule=r,ticket=t}))
                    .OrderBy(x=>x.ticket.createdAt).ToList();
                foreach(var x in open){
                    var t=x.ticket;
                    if(IsDelivering(t.id) || t.state=="sending")continue;
                    string route=x.rule.sid+"|"+t.Route;
                    if(occupied.Contains(route))continue;
                    if(t.nextAt!=null && Common.Date(t.nextAt)>now){
                        if(t.state=="pending" || t.state=="checking")occupied.Add(route);
                        continue;
                    }
                    var lease=new DeliveryLease{id=t.id,key=PushId(),sid=x.rule.sid,session=x.rule.session,route=route};
                    deliveries.Add(t.id,lease);
                    if(!ThreadPool.QueueUserWorkItem(Deliver,lease)){deliveries.Remove(t.id);return false;}
                    return true;
                }
                return false;
            }
        }
        void Deliver(object work)
        {
            var lease=(DeliveryLease)work;
            string problem="投递程序暂时不可用，将自动重试。";
            try{
                if(Common.Demo){
                    lock(gate){
                        if(stopped || frozen || checking || fault!=null)return;
                        var ticket=Ticket(lease);
                        if(ticket!=null){Mark(ticket,"simulated","体验模式仅模拟推送，没有向 Codex 发送消息。");lease.finished=true;Save();}
                    }
                    return;
                }
                using(var helper=Experiment.StartPush(lease.sid,lease.session,lease.id,lease.key)){
                    lock(gate)lease.pid=helper.Pid;
                    // The helper owns a headless turn until it finishes. Never kill
                    // a healthy long-running turn merely because an hour passed.
                    while(!helper.Exited){
                        lock(gate)if(stopped || frozen || checking)break;
                        Thread.Sleep(200);
                    }
                }
            }catch(Problem p){
                problem=p.Code=="session"?"等待本人重新登录 Windows。":"请使用普通用户的 Windows 登录会话。";
            }catch(Exception){/* The parent never receives command output or model content. */}
            finally{
                lock(gate){
                    deliveries.Remove(lease.id);
                    Monitor.PulseAll(gate);
                    if(!stopped && !checking && !frozen && !lease.finished){
                        var t=Ticket(lease);
                        if(t!=null && t.Pending){
                            Backoff(t,problem);
                            try{Save();}catch(System.IO.IOException){}
                        }
                    }
                }
            }
        }
    }
}
