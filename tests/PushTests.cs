using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;

namespace LabQueue
{
    internal sealed partial class Scheduler
    {
        // Test-only seam for durable lifecycle transitions, without real experiments
        // or a user-token worker. The shipping binary contains none of this code.
        internal void PersistFixture(){Save();}
        internal void LeaseFixture(Caller c,PushTicket t,string key)
        {
            deliveries[t.id]=new DeliveryLease{id=t.id,key=key,sid=c.Sid,pid=c.Pid,session=c.Session,route=c.Sid+"|"+t.Route};
        }
        internal void DropFixture(PushTicket t){deliveries.Remove(t.id);}
    }
    internal static partial class Tests
    {
        static PushSpec PushOptions()
        {
            return new PushSpec{target=AgentTargets.DemoTarget,title="private-group-secret",success="success-action",
                failure="failure-action",timeout="timeout-action",cancelled="cancel-action",released="release-action",alert="alert-action"};
        }
        static void PushTests(string root)
        {
            string dir=Path.Combine(root,"push");
            var a=User("alice");a.Pid=412;
            var admin=User("admin");admin.Admin=true;admin.Pid=412;
            var other=User("other");
            var bogus=new PushSpec{target=AgentTargets.DemoTarget,success="   "};
            string group,one,two,three,marker,receipt="received-123";
            using(var q=new Scheduler(dir,new Options())){
                q.Observe(Gpu.Simulation());
                var batch=Series("batch-",3);batch.push=PushOptions();batch.push.indexes=new[]{1,1};
                batch.items[0].push=PushOptions();
                Check(q.Handle(a,batch).code=="invalid" && q.state.jobs.Count==0 && q.state.pushes.Count==0,"invalid group indexes roll back all jobs and item rules");
                batch.push.indexes=new[]{1,3};batch.items[2].push=bogus;
                Check(q.Handle(a,batch).code=="invalid" && q.state.jobs.Count==0 && q.state.pushes.Count==0,"blank instruction never uses placeholder or partially submits");
                batch.items[2].push=null;batch.items[0].push=null;batch.items[1].push=PushOptions();
                var submitted=q.Handle(a,batch);
                one=submitted.tasks[0].id;two=submitted.tasks[1].id;three=submitted.tasks[2].id;
                group=submitted.pushView.id;
                Check(submitted.tasks.All(t=>t.pushIds.Length==1) && submitted.tasks[1].pushIds[0]!=group &&
                    submitted.pushView.members.Select(m=>m.id).SequenceEqual(new[]{one,three}),"atomic batch combines single rule and selected 1-based group");
                foreach(var c in new[]{admin,other}){
                    Check(Op(q,c,"status").pushCounts.waiting==0 && Op(q,c,"get",one).task.pushIds==null &&
                        Op(q,c,"push-list").pushes.Count==0 && Op(q,c,"push-cancel",group).code=="not_found" &&
                        Op(q,c,"push-update",group).code=="not_found" && Op(q,c,"push-preview",group).code=="not_found" &&
                        q.Handle(c,new Request{op="push-create",taskIds=new[]{one},push=PushOptions()}).code=="not_found",
                        c.Name+" cannot read, edit or attach to another SID's public experiments");
                }
                Check(Op(q,User("alice",7),"push-list").pushes.Count==2,"same owner can manage rules from another login session");
                var disk=File.ReadAllText(Path.Combine(dir,"queue.json"));
                Check(!disk.Contains("private-group-secret") && !disk.Contains("failure-action") && !disk.Contains(AgentTargets.DemoTarget),
                    "protected settings and route are absent from plaintext snapshot");
                var update=new Request{op="push-update",id=group,revision=1,pushPaused=true};
                Check(q.Handle(a,update).pushView.paused && q.Handle(a,update).code=="conflict","stale revision cannot overwrite a newer rule");
                Check(q.Handle(a,new Request{op="push-update",id=group,revision=2,rearm=true}).code=="invalid_state",
                    "active rule cannot be cloned through rearm");
                Op(q,a,"cancel",one);Op(q,a,"cancel",three);
                var paused=Op(q,a,"push-list",group).pushes.Single();
                Check(paused.paused && paused.events.Count==0 && paused.members.All(m=>m.result=="cancelled"),
                    "paused rule still tracks results without scheduling delivery");
                update.revision=2;update.pushPaused=false;
                Check(q.Handle(a,update).code=="confirm_immediate" && Op(q,a,"push-list",group).pushes.Single().paused,
                    "resuming completed group requires explicit send confirmation");
                update.confirmImmediate=true;
                var completed=q.Handle(a,update).pushView;
                Check(completed.outcome=="cancelled" && completed.events.Single().kind=="cancelled","cancelled tasks use only selected cancellation instructions");
                var ticket=q.state.pushes.Single(r=>r.id==group).events.Single();
                marker=ticket.id;
                Check(ticket.Open().text.Contains(marker) && ticket.Open().text.Contains(one) && ticket.Open().text.Contains(three) &&
                    !ticket.Open().text.Contains(two) && !File.ReadAllText(Path.Combine(dir,"queue.json")).Contains("cancel-action"),
                    "immutable protected packet includes membership, trace marker and selected prompt only");
                q.LeaseFixture(a,ticket,"secret");
                var worker=new Request{op="push-worker",ticketId=marker,deliveryState="fetch",deliveryKey="secret"};
                var impostor=User("alice");impostor.Pid=451;
                Check(q.Handle(impostor,worker).code=="denied" && q.Handle(admin,worker).code=="denied" && q.Handle(a,worker).delivery.id==marker,
                    "delivery requires correct user SID, helper PID and per-send key");
                worker.deliveryKey="wrong";
                Check(q.Handle(a,worker).code=="denied" && Op(q,a,"push-cancel",group).code=="busy","wrong worker nonce denied and active lease guarded");
                worker.deliveryKey="secret";worker.deliveryState="sending";
                Check(q.Handle(a,worker).ok && q.Handle(a,worker).code=="invalid_state","only one helper may cross the send boundary");
                q.DropFixture(ticket);
            }
            using(var q=new Scheduler(dir,new Options())){
                var ticket=q.state.pushes.Single(r=>r.id==group).events.Single();
                Check(ticket.id==marker && ticket.state=="checking" && ticket.Open().target==AgentTargets.DemoTarget,
                    "restart during send reconciles protected original marker instead of resending");
                q.LeaseFixture(a,ticket,"k");
                Func<string,Reply> report=s=>q.Handle(a,new Request{op="push-worker",ticketId=marker,deliveryState=s,deliveryKey="k",receipt=receipt});
                Check(report("sending").code=="invalid_state" && report("uncertain").ok && Op(q,a,"status").pushCounts.attention==1,
                    "ambiguous send waits for manual review");
                q.DropFixture(ticket);
                var retry=new Request{op="push-retry",id=group,ticketId=marker};
                Check(q.Handle(a,retry).code=="confirm_duplicate" && q.Handle(admin,retry).code=="not_found","retry requires owner and explicit duplicate risk consent");
                retry.confirmDuplicate=true;
                Check(q.Handle(a,retry).pushView.events.Single().state=="pending","confirmed retry reuses original marker");
                ticket=q.state.pushes.Single(r=>r.id==group).events.Single();q.LeaseFixture(a,ticket,"k");
                Check(report("offline").ok && ticket.nextAt!=null && ticket.state=="pending" && !q.StartDelivery(),
                    "offline login delays retry without dispatching before deadline");
                q.DropFixture(ticket);ticket.nextAt=null;q.LeaseFixture(a,ticket,"k");
                Check(report("sending").ok && report("queued").ok && report("wake_failed").ok && ticket.receipt==receipt,
                    "queue receipt is durable even when resume fails");
                q.DropFixture(ticket);
                var wake=q.Handle(a,retry).pushView.events.Single();
                Check(wake.state=="waking" && wake.receipt==receipt,"retry after receipt is wake-only");
                ticket=q.state.pushes.Single(r=>r.id==group).events.Single();q.LeaseFixture(a,ticket,"k");
                Check(report("sending").code=="invalid_state" && report("delivered").ok && !report("queued").ok,
                    "receipt forbids re-enqueue and duplicate final reports");
                q.DropFixture(ticket);
                var rearm=new Request{op="push-update",id=group,revision=Op(q,a,"push-list",group).pushes.Single().revision,rearm=true};
                Check(q.Handle(a,rearm).code=="confirm_immediate","rearm completed results asks before sending");
                rearm.confirmImmediate=true;
                var another=q.Handle(a,rearm).pushView;
                Check(another.id!=group && another.events.Single().id!=marker && Op(q,a,"push-list",group).pushes.Single().events.Single().id==marker,
                    "rearming creates a new group and preserves old receipt");
                Check(Op(q,a,"push-cancel",another.id).pushView.events.Single().state=="cancelled" && Op(q,a,"get",two).task.status=="queued",
                    "cancelling a notification leaves experiments untouched");
            }
            using(var q=new Scheduler(dir,new Options())){
                Check(Op(q,a,"push-list",group).pushes.Single().events.Single().state=="delivered" &&
                    Op(q,a,"status").pushCounts.pending==0,"second restart preserves final result without a duplicate");
            }
            PushResults(root,a);
            PushLoad(root,a,other);
        }

        static void PushResults(string root,Caller a)
        {
            using(var q=new Scheduler(Path.Combine(root,"push-results"),new Options())){
                var submit=Series("outcome",3);submit.push=PushOptions();
                var group=q.Handle(a,submit).pushView.id;
                var first=q.state.jobs[0];var second=q.state.jobs[1];var last=q.state.jobs[2];
                first.status="paused";first.pauseCause="failed";first.exitCode=9;
                q.PersistFixture();q.PersistFixture();
                Func<PushView> current=()=>Op(q,a,"push-list",group).pushes.Single();
                Check(current().events.Single().kind=="alert" && current().closedAt==null,"group sends a single first-exception alert while others are waiting");
                first.attempt++;first.status="running";first.pauseCause=null;first.exitCode=null;
                q.PersistFixture();
                Check(current().members.First().result==null,"retry before group close invalidates earlier failure");
                first.status="succeeded";first.endedAt=Common.Now();first.exitCode=0;
                second.status="paused";second.timeoutRunning=true;second.pauseCause="timed_out";
                last.status="succeeded";last.endedAt=Common.Now();q.PersistFixture();
                Check(current().closedAt==null && current().events.Count==1 && current().members[1].status=="timeout_running",
                    "live timeout never prematurely closes the group");
                second.status="held";second.timeoutRunning=false;q.PersistFixture();
                Check(current().outcome=="timeout" && current().events.Last().kind=="timeout" && current().events.Count==2,
                    "deadline termination with frozen command produces one timeout summary");
                var request=new Request{op="push-create",taskIds=new[]{first.id,last.id},push=PushOptions()};
                Check(q.Handle(a,request).code=="confirm_immediate","post-submission selection of completed history requires confirmation");
                request.confirmImmediate=true;
                var success=q.Handle(a,request).pushView;
                Check(success.outcome=="success" && success.events.Single().kind=="success","all-success history produces exactly one summary");
                var manual=Manual("released");manual.push=new PushSpec{target=AgentTargets.DemoTarget,success="never"};
                var id=q.Handle(a,manual).pushView.id;var released=q.state.jobs.Last();
                released.status="released";released.endedAt=Common.Now();q.PersistFixture();
                var result=Op(q,a,"push-list",id).pushes.Single();
                Check(result.outcome=="released" && result.events.Count==0,"release is never misreported as success");
                var item=Add("interrupted");item.push=PushOptions();id=q.Handle(a,item).pushView.id;
                var timed=q.state.jobs.Last();timed.status="paused";timed.timeoutRunning=true;timed.pauseCause="timed_out";
                q.PersistFixture();q.PersistFixture();
                Check(Op(q,a,"push-list",id).pushes.Single().events.Single().kind=="timeout","one live timeout warning per single rule");
                timed.status="held";timed.timeoutRunning=false;timed.pauseCause="interrupted";q.PersistFixture();
                result=Op(q,a,"push-list",id).pushes.Single();
                Check(result.events.Count==2 && result.events.Last().kind=="failure","interruption uses failure prompt after a live timeout");
                var early=Manual("retained");early.push=PushOptions();var accepted=q.Handle(a,early);
                var mixed=q.Handle(a,new Request{op="push-create",taskIds=new[]{first.id,accepted.task.id},push=PushOptions()}).pushView;
                for(int i=0;i<155;i++)q.state.jobs.Add(new Record{id=Guid.NewGuid().ToString("N").Substring(0,16),sid=a.Sid,
                    name="history",status="succeeded",endedAt=Common.Now()});
                q.PersistFixture();
                Check(!q.state.jobs.Contains(first) && Op(q,a,"push-list",mixed.id).pushes.Single().members.First().result=="succeeded",
                    "group snapshots survive ordinary history pruning");
                Op(q,a,"cancel",accepted.task.id);
                Check(Op(q,a,"push-list",mixed.id).pushes.Single().outcome=="cancelled","cross-batch group settles after oldest job is pruned");
            }
        }
        static void PushLoad(string root,Caller a,Caller b)
        {
            using(var q=new Scheduler(Path.Combine(root,"push-load"),new Options())){
                q.Observe(Gpu.Simulation());
                var batch=Series("load",50);
                foreach(var job in batch.items)job.push=PushOptions();
                var accepted=q.Handle(a,batch);
                Check(accepted.tasks.Count==50 && Op(q,a,"push-list").nextOffset==16 && q.Handle(a,new Request{op="push-list",offset=48}).pushes.Count==2,
                    "50 per-experiment rules remain individually addressable and paginated");
                var first=q.state.jobs[0];first.status="succeeded";first.endedAt=Common.Now();q.PersistFixture();
                var ticket=q.state.pushes[0].events.Single();q.LeaseFixture(a,ticket,"slow");
                var next=q.Handle(b,Manual("next")).task;
                var timer=Stopwatch.StartNew();
                q.Tick();
                if(q.Running.sid==a.Sid){Op(q,a,"finish",q.Running.id);q.Tick();}
                timer.Stop();
                Check(q.Running!=null && q.Running.id==next.id && ticket.state=="pending" && timer.ElapsedMilliseconds<2500,
                    "slow delivery does not block the next GPU reservation ("+timer.ElapsedMilliseconds+" ms with 50 rules)");
                q.DropFixture(ticket);
            }
        }
    }
}
