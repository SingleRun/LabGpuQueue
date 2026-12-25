using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace LabQueue
{
    internal static partial class Tests
    {
        static Request Series(string prefix,int count)
        {
            return new Request{op="submit-batch",items=Enumerable.Range(1,count).Select(i=>(Submission)Manual(prefix+i)).ToArray()};
        }
        static void PersonalQueueTests(string root)
        {
            var a=User("alice");var b=User("bob");var c=User("charlie");var d=User("dave");d.Admin=true;
            string dir=Path.Combine(root,"personal");
            using(var q=new Scheduler(dir,new Options())){
                q.Observe(Gpu.Simulation());
                var batch=q.Handle(a,Series("A",3));
                Check(batch.ok && batch.tasks[0].position==1 && batch.tasks[1].personalPosition==1 &&
                    batch.tasks[2].personalPosition==2 && batch.personalQueue.limit==50,"batch reserves one public place and private FIFO positions");
                var id=batch.tasks[1].id;
                Check(Op(q,b,"status").tasks.Count==1 && Op(q,d,"get",id).code=="not_found" && Op(q,b,"cancel",id).code=="not_found" &&
                    Op(q,d,"status").personalQueue.count==0 && !Common.Json(Op(q,b,"status")).Contains(id),
                    "private task names, identifiers and counts stay invisible across accounts, including elevated clients");
                q.Tick();q.Handle(b,Series("B",3));q.Handle(c,Series("C",3));
                Check(q.Running.name=="A1" && String.Join(",",q.Waiting().Select(x=>x.name))=="B1,C1",
                    "new users never see or wait behind the slot holder's private queue");
                var order=new List<string>();
                for(int i=0;i<9;i++){
                    var j=q.Running;order.Add(j.name);
                    var owner=j.sid==a.Sid?a:j.sid==b.Sid?b:c;
                    Check(q.Waiting().All(x=>x.sid!=j.sid) && q.Waiting().GroupBy(x=>x.sid).All(x=>x.Count()==1),
                        "only one public position or slot per account at turn "+(i+1));
                    Op(q,owner,"finish",j.id);q.Tick();
                }
                Check(q.Running==null && String.Join(",",order)=="A1,B1,C1,A2,B2,C2,A3,B3,C3","three competing users rotate in public FIFO order");
                var solo=q.Handle(a,Series("solo",4)).tasks;
                q.Tick();Op(q,a,"finish",solo[0].id);q.Tick();
                Check(q.Running.id==solo[1].id && q.Waiting().Count==0,"an uncontested user runs the next task on the next tick");
                q.Handle(b,Manual("B"));q.Handle(c,Manual("C"));Op(q,a,"finish",solo[1].id);q.Tick();q.Handle(d,Manual("D"));
                Check(q.Running.name=="B" && String.Join(",",q.Waiting().Select(x=>x.name))=="C,solo3,D",
                    "the next experiment joins behind existing waiters and keeps its place ahead of later arrivals");
            }
            using(var q=new Scheduler(Path.Combine(root,"all-held"),new Options{personalLimit=1})){
                var held=q.Handle(a,Manual("held")).task;
                Op(q,a,"freeze",held.id);
                var status=Op(q,a,"status").personalQueue;
                var adminView=Op(q,d,"status");
                Check(adminView.hasUnfinishedTasks==true && !adminView.tasks.Any() && Op(q,b,"status").hasUnfinishedTasks==null,
                    "elevated uninstall can detect unfinished work without disclosing another account's frozen items");
                var next=q.Handle(a,Manual("next")).task;
                Check(status.count==1 && status.available==1 && next.position==1 && !next.personal &&
                    q.Handle(a,Manual("overflow")).code=="personal_full","a full frozen list leaves just the free public place available");
                var frozen=Op(q,a,"freeze",next.id);
                Check(frozen.personalQueue.available==0 && frozen.personalQueue.count==2 &&
                    q.Handle(a,Manual("overflow")).code=="personal_full" && Op(q,a,"unfreeze",held.id).task.position==1,
                    "freezing keeps the returned job without creating unlimited extra places");
            }
            dir=Path.Combine(root,"batch-atomic");
            using(var q=new Scheduler(dir,new Options{personalLimit=Options.MaxPersonalLimit})){
                q.Observe(Gpu.Simulation());Op(q,d,"pause");
                using(var locked=new FileStream(Path.Combine(dir,"queue.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
                    Check(q.Handle(a,Series("failed",3)).code=="storage_error" && !q.state.jobs.Any(),
                        "disk write failure rolls back every batch row and the public position");
                q.Tick();
                q.Handle(a,new Request{op="personal-queue",queuePaused=true});
                for(int i=0;i<4;i++)Check(q.Handle(a,Series("batch"+i+"-",50)).ok,"accept a full batch while promotion is paused");
                var status=Op(q,a,"status");
                Check(status.tasks.Count==200 && status.tasks[199].personalPosition==200 && status.personalQueue.available==0 &&
                    Common.Utf8.GetByteCount(Common.Json(status))<Common.MaxBytes && !Op(q,b,"status").tasks.Any() &&
                    q.Handle(a,Manual("extra")).code=="personal_full","the maximum personal queue fits a status reply and stays private");
                using(var locked=new FileStream(Path.Combine(dir,"queue.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
                    Check(q.Handle(a,new Request{op="personal-queue",queuePaused=false}).code=="storage_error" &&
                        !q.Waiting().Any() && Op(q,a,"status").personalQueue.paused,"failed resume cannot partially expose a private job");
                q.Tick();
                Check(q.Handle(a,new Request{op="personal-queue",queuePaused=false}).personalQueue.count==199 &&
                    q.Waiting().Single().name=="batch0-1","resuming a full list promotes just its first eligible job");
            }
            dir=Path.Combine(root,"personal-edit");
            string first,second,third;
            using(var q=new Scheduler(dir,new Options())){
                q.Observe(Gpu.Simulation());Op(q,d,"pause");
                var invalid=q.Handle(a,new Request{op="submit-batch",items=new Submission[]{Manual("valid"),Add("")}});
                Check(invalid.code=="invalid" && q.state.jobs.Count==0,"invalid item rolls back the whole batch including the public place");
                first=q.Handle(a,Manual("first")).task.id;second=q.Handle(a,Add("second")).task.id;third=q.Handle(a,Manual("third")).task.id;
                var move=new Request{op="move-to",id=third,position=1,expectedPosition=2};
                Check(q.Handle(b,move).code=="not_found" && q.Handle(a,move).task.personalPosition==1 &&
                    q.Handle(a,move).code=="conflict" && Op(q,a,"get",second).task.personalPosition==2,
                    "owner reorders privately and stale drag requests fail without moving another row");
                Check(q.Handle(a,new Request{op="edit-command",id=second,payload="new",revision=0}).task.personalPosition==2 &&
                    Op(q,b,"read-command",second).code=="not_found","private edits keep position and reject other accounts");
                Check(Op(q,a,"move-last",third).task.personalPosition==2 && Op(q,a,"freeze",second).task.status=="held",
                    "private move-last and freeze preserve the public position");
                var policy=new Request{op="set-pause-policy",pauseMinutes=20,renewWindowMinutes=5,previousPauseMinutes=20,previousRenewWindowMinutes=5,
                    personalLimit=2,previousPersonalLimit=50};
                Check(q.Handle(a,policy).code=="denied" && q.Handle(d,policy).ok && q.Handle(d,policy).code=="conflict" &&
                    Common.Parse<Options>(File.ReadAllText(Path.Combine(dir,"config.json"))).personalLimit==2,
                    "only administrators change the persistent private limit and stale writes are rejected");
                Check(q.Handle(a,Manual("full")).code=="personal_full" && q.Handle(b,Series("other",4)).code=="personal_full" &&
                    Op(q,b,"status").personalQueue.count==0 && q.Waiting().Count==1,"the private cap includes frozen items and capacity errors are atomic");
                q.Handle(b,Manual("other"));
                q.Tick();Check(q.Running==null,"global pause suppresses launches across both queues");
            }
            using(var q=new Scheduler(dir,Common.Parse<Options>(File.ReadAllText(Path.Combine(dir,"config.json"))))){
                q.Observe(Gpu.Simulation());
                Check(Op(q,a,"personal-queue").tasks.Select(j=>j.id).SequenceEqual(new[]{second,third}) &&
                    Op(q,a,"read-command",second).payload=="new" && q.state.paused,"private order, edits, frozen state and public pause survive restart");
                Op(q,a,"cancel",first);
                Check(q.Waiting().Last().id==third && q.Waiting().First().sid==b.Sid && Op(q,a,"get",second).task.personal,
                    "cancelling a public job skips a frozen private head and appends behind other users");
                Op(q,a,"cancel",second);
                Check(Op(q,b,"status").tasks.All(j=>j.id!=second) && Op(q,a,"get",second).task.status=="cancelled",
                    "private cancellation creates only an owner-visible history item");
            }
            foreach(bool keepGoing in new[]{false,true}){
                dir=Path.Combine(root,"failure-policy-"+keepGoing);
                using(var q=new Scheduler(dir,new Options())){
                    q.Observe(Gpu.Simulation());
                    q.Handle(a,new Request{op="personal-queue",continueOnFailure=keepGoing});
                    var batch=q.Handle(a,Series("fail",2));first=batch.tasks[0].id;second=batch.tasks[1].id;
                    q.Tick();q.Running.readyUntil=DateTime.UtcNow.AddMinutes(-1).ToString("o");q.Tick();
                    Check(q.Running.status=="paused" && q.Running.pauseCause=="timed_out" && q.Waiting().Count==0,
                        "personal failure policy never skips the reservation countdown");
                    q.Running.pauseUntil=DateTime.UtcNow.AddMinutes(-1).ToString("o");q.Tick();
                    Check(Op(q,a,"get",first).task.status=="held" && (keepGoing?q.Running.id==second:q.Running==null),
                        "expiry freezes the original and respects continueOnFailure="+keepGoing);
                }
                using(var q=new Scheduler(dir,new Options())){
                    var p=Op(q,a,"status").personalQueue;
                    Check(p.continueOnFailure==keepGoing && p.paused==!keepGoing,"failure preference and automatic pause are durable");
                    if(!keepGoing){
                        q.Handle(a,new Request{op="personal-queue",queuePaused=false});
                        Check(q.Waiting().Single().id==second,"resuming promotes only the next unfrozen item");
                    }
                }
            }
            dir=Directory.CreateDirectory(Path.Combine(root,"legacy")).FullName;
            var old=new QueueState{version=1,lastSid=a.Sid};
            old.jobs.Add(new Record{sid=a.Sid,id="1",status="ready",kind="manual",readyUntil=DateTime.UtcNow.AddMinutes(2).ToString("o")});
            old.jobs.Add(new Record{sid=a.Sid,id="2",status="queued",payload="saved"});
            old.jobs.Add(new Record{sid=b.Sid,id="3",status="queued",payload="other"});
            old.jobs.Add(new Record{sid=c.Sid,id="4",status="held",payload="frozen"});
            File.WriteAllText(Path.Combine(dir,"queue.json"),Common.Json(old));
            using(var q=new Scheduler(dir,new Options())){
                Check(q.state.version==2 && q.Waiting().Single().id=="3" && Op(q,a,"get","2").task.personalPosition==1 &&
                    Op(q,c,"get","4").task.personal && Op(q,a,"read-command","2").payload=="saved","v1 migration preserves the slot and moves the owner's extra waiter and frozen items into private lists");
            }
        }
    }
}
