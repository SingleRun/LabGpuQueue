using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LabQueue
{
    public sealed class PersonalPolicy
    {
        public bool paused,continueOnFailure;
    }
    public sealed class PersonalQueueView
    {
        public int count,limit,available;
        public bool paused,continueOnFailure;
    }

    internal sealed partial class Scheduler
    {
        const int PublicCapacity=96;
        // jobs is the durable order. Each SID's subsequence is its own list. Promotion
        // removes just its first eligible row and appends it AFTER all public waiters.
        List<Record> PrivateJobs(string sid)
        {
            return state.jobs.Where(j=>j.sid==sid && j.personal && j.Pending).ToList();
        }
        bool PausedFor(string sid)
        {
            PersonalPolicy policy;
            return state.personalPolicies.TryGetValue(sid,out policy) && policy.paused;
        }
        bool MustWaitPrivately(string sid)
        {
            var slot=Running;
            return (slot!=null && slot.sid==sid) || PausedFor(sid) ||
                state.jobs.Any(j=>j.sid==sid && j.status=="queued") ||
                state.jobs.Count(j=>j.status=="queued" && !j.personal)>=PublicCapacity;
        }
        // A public task can return to a full private list on freeze or timeout.
        // Never discard it, but do not let repeated freezing create unlimited slots.
        int Available(int count,bool mustWaitPrivately)
        {
            return Math.Max(0,config.personalLimit-count+(mustWaitPrivately?0:1));
        }
        void UpgradeQueues()
        {
            // v1 could store an extra waiter for the slot holder. Preserve the old
            // effective public order once, including explicit moves to the back.
            var slot=Running;
            foreach(var j in state.jobs)
                if(j.status=="held" || (slot!=null && j.sid==slot.sid && j.status=="queued"))j.personal=true;
            var pending=Waiting();
            if(pending.Count>1 && pending[0].sid==state.lastSid){
                var next=pending.Skip(1).FirstOrDefault(j=>j.yieldTo!=pending[0].id);
                if(next!=null){
                    state.jobs.Remove(next);
                    state.jobs.Insert(state.jobs.IndexOf(pending[0]),next);
                }
            }
            state.version=2;
        }
        void FillPublicQueue()
        {
            var publicJobs=Waiting();
            int free=PublicCapacity-publicJobs.Count;
            if(free<=0)return;
            var occupied=new HashSet<string>(publicJobs.Select(j=>j.sid));
            var slot=Running;
            if(slot!=null)occupied.Add(slot.sid);
            var promote=new List<Record>();
            foreach(var j in state.jobs){
                if(!j.personal || j.status!="queued" || PausedFor(j.sid) || !occupied.Add(j.sid))continue;
                promote.Add(j);
                if(promote.Count==free)break;
            }
            foreach(var j in promote){
                j.personal=false;
                ToBack(j,"queued");
            }
        }
        PersonalQueueView PersonalView(string sid,int count)
        {
            PersonalPolicy p;
            state.personalPolicies.TryGetValue(sid,out p);
            return new PersonalQueueView{limit=config.personalLimit,count=count,available=Available(count,MustWaitPrivately(sid)),
                paused=p!=null && p.paused,continueOnFailure=p!=null && p.continueOnFailure};
        }
        TaskInfo Positioned(Caller c,Record j,List<Record> pending,List<Record> own)
        {
            var item=j.View(c,config);
            if(j.personal && j.Pending)item.personalPosition=own.IndexOf(j)+1;
            else if(j.status=="queued")item.position=pending.IndexOf(j)+1;
            return item;
        }
        void PauseFollowing(Record j)
        {
            PersonalPolicy p;
            if(!state.personalPolicies.TryGetValue(j.sid,out p))p=new PersonalPolicy();
            if(j.pauseCause!=null && p.continueOnFailure)return;
            if(!state.jobs.Any(x=>x.sid==j.sid && x.personal && x.status=="queued"))return;
            p.paused=true;
            state.personalPolicies[j.sid]=p;
        }
        Reply ConfigurePersonal(Caller caller,Request req,Reply reply)
        {
            var sid=caller.Sid;
            if(req.queuePaused.HasValue || req.continueOnFailure.HasValue){
                PersonalPolicy old;
                state.personalPolicies.TryGetValue(sid,out old);
                var p=new PersonalPolicy{paused=req.queuePaused??(old!=null && old.paused),
                    continueOnFailure=req.continueOnFailure??(old!=null && old.continueOnFailure)};
                state.personalPolicies[sid]=p;
                var before=state.jobs.ToList();
                var saved=PrivateJobs(sid);
                try {Save();}
                catch(IOException){
                    if(old==null)state.personalPolicies.Remove(sid);else state.personalPolicies[sid]=old;
                    foreach(var row in saved)row.personal=true;
                    state.jobs=before;
                    return Reply.Fail("storage_error",fault);
                }
                reply.message=req.queuePaused.HasValue?(p.paused?"已暂停个人队列补位，已进入公共队列的实验不受影响。":"已恢复个人队列自动补位。"):"已保存异常处理设置。";
            }
            var own=PrivateJobs(sid);
            reply.personalQueue=PersonalView(sid,own.Count);
            reply.tasks=own.Select((j,i)=>{var item=j.View(caller,config);item.personalPosition=i+1;return item;}).ToList();
            return reply;
        }
        Reply Batch(Caller caller,Submission[] items,Reply reply,PushSpec group)
        {
            if(items==null || items.Length<1 || items.Length>50 || items.Any(x=>x==null))
                return Reply.Fail("invalid","一次请提交 1 至 50 个实验。");
            var accepted=new List<Record>();
            int originalCount=state.pushes.Count;
            bool committed=false;
            try{
                foreach(var item in items){
                    Record job;
                    var error=Enqueue(caller,item,out job);
                    if(error!=null){
                        error.message="第 "+(accepted.Count+1)+" 项未通过，整批未提交。"+error.message;
                        return error;
                    }
                    accepted.Add(job);
                    if(item.push!=null)AttachPush(caller,item.push,new[]{job},null);
                }
                if(group!=null)AttachPush(caller,group,accepted.ToArray(),reply,true);
                Save();committed=true;
            }catch(IOException){return Reply.Fail("storage_error",fault);}
            catch(Problem p){return Reply.Fail(p.Code,p.Message);}
            finally{if(!committed){foreach(var j in accepted)state.jobs.Remove(j);RollbackPushes(originalCount);}}
            var own=PrivateJobs(caller.Sid);
            var pending=Waiting();
            reply.tasks=accepted.Select(j=>Positioned(caller,j,pending,own)).ToList();
            foreach(var t in reply.tasks)t.pushIds=PushIds(caller.Sid,t.id);
            reply.personalQueue=PersonalView(caller.Sid,own.Count);
            reply.message="已按顺序提交 "+accepted.Count+" 个实验，"+accepted.Count(j=>j.personal)+" 个进入个人队列。";
            return reply;
        }
        Reply Reorder(Caller caller,Record j,Request req,Reply reply)
        {
            if(!j.personal || !j.Pending)return Reply.Fail("invalid_state","只能调整个人队列中任务的顺序。");
            var rows=PrivateJobs(caller.Sid);
            int from=rows.IndexOf(j),to=req.position-1;
            if(req.expectedPosition.HasValue && req.expectedPosition!=from+1)
                return Reply.Fail("conflict","个人队列顺序已变化，请刷新后再移动。");
            if(to<0 || to>=rows.Count)return Reply.Fail("invalid","目标位置须在当前个人队列范围内。");
            if(from!=to){
                int old=state.jobs.IndexOf(j),target=state.jobs.IndexOf(rows[to]);
                state.jobs.RemoveAt(old);state.jobs.Insert(target,j);
                try{Save();}catch{state.jobs.Remove(j);state.jobs.Insert(old,j);throw;}
            }
            reply.message="已移到个人队列第 "+req.position+" 项。";
            return null;
        }
    }
}
