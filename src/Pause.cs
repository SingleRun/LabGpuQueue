using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LabQueue
{
    internal sealed partial class Scheduler
    {
        static bool ValidPolicy(int minutes,int window)
        {
            return minutes>=1 && minutes<=1440 && window>=1 && window<=minutes;
        }

        // Called under the scheduler lock. Publish the pair only after the file is durable.
        Reply SetPolicy(Caller caller,Request req)
        {
            if(!caller.Admin)return Reply.Fail("denied","仅提升权限的管理员可以修改调度设置。");
            if(!ValidPolicy(req.pauseMinutes,req.renewWindowMinutes))
                return Reply.Fail("invalid","保留时长为 1 至 1440 分钟。续钟窗口至少 1 分钟且不得超过保留时长。");
            if(req.personalLimit.HasValue && (req.personalLimit<1 || req.personalLimit>Options.MaxPersonalLimit))
                return Reply.Fail("invalid","个人队列上限应为 1 至 200。");
            if(req.previousPauseMinutes!=config.pauseMinutes || req.previousRenewWindowMinutes!=config.renewWindowMinutes ||
                (req.personalLimit.HasValue && req.previousPersonalLimit!=config.personalLimit))
                return Reply.Fail("conflict","另一位管理员已修改设置，请重新读取后再编辑。");
            var file=Path.Combine(Path.GetDirectoryName(path),"config.json");
            var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                var data=Common.Parse<Dictionary<string,object>>(File.Exists(file)?File.ReadAllText(file,Common.Utf8):Common.Json(config));
                data["pauseMinutes"]=req.pauseMinutes;
                data["renewWindowMinutes"]=req.renewWindowMinutes;
                if(req.personalLimit.HasValue)data["personalLimit"]=req.personalLimit.Value;
                var bytes=Common.Utf8.GetBytes(Common.Json(data));
                using(var writer=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {writer.Write(bytes,0,bytes.Length);writer.Flush(true);}
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
            }
            catch {return Reply.Fail("storage_error","调度设置未保存，请检查配置文件和服务写入权限。");}
            finally {try {File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}}
            config.pauseMinutes=req.pauseMinutes;
            config.renewWindowMinutes=req.renewWindowMinutes;
            if(req.personalLimit.HasValue)config.personalLimit=req.personalLimit.Value;
            return new Reply{pauseMinutes=config.pauseMinutes,renewWindowMinutes=config.renewWindowMinutes,message="调度设置已保存"};
        }

        static void StartSegment(Record j)
        {
            if(j.startedAt==null || j.runTicks==0)j.startedAt=Common.Now();
            else j.segmentAt=Common.Now();
            j.reason=j.pauseCause=null;
            j.exitCode=null;
        }
        void AccountSegment(Record j,DateTime now)
        {
            if(j.status!="running" && j.status!="paused")return;
            ledger.Account(j,now);
            ledger.Flush(now,true);
            if(j.Executing)j.runTicks=j.RunTicks(now);
            j.segmentAt=null;
        }
        static void ClearPause(Record j)
        {
            j.pauseUntil=j.pauseStartedAt=null;
            j.pauseOnTurn=j.pauseExpired=j.timeoutRunning=false;
            j.pauseMinutes=j.renewWindowMinutes=j.extensionCount=0;
            j.pauseLeftTicks=0;
        }
        // A failed write must not stop a live worker or turn an unstarted command
        // into an interrupted one. Slot transitions leave the list order unchanged.
        void SaveSlot(Record j,Record before,string previousSid)
        {
            try {Save();}
            catch
            {
                state.jobs[state.jobs.IndexOf(j)]=before;
                state.lastSid=previousSid;
                throw;
            }
        }
        void BeginPause(Record j)
        {
            var before=j.Copy();
            string previousSid=state.lastSid;
            var now=DateTime.UtcNow;
            bool newTurn=j.status=="queued";
            AccountSegment(j,now);
            if(j.status=="ready" && j.runTicks==0)j.startedAt=null;
            if(j.pauseLeftTicks==0)
            {
                j.pauseMinutes=config.pauseMinutes;
                j.renewWindowMinutes=config.renewWindowMinutes;
                j.pauseLeftTicks=TimeSpan.FromMinutes(j.pauseMinutes).Ticks;
            }
            j.status="paused";j.pauseOnTurn=false;j.pauseExpired=false;
            j.pauseStartedAt=now.ToString("o");
            j.pauseUntil=now.AddTicks(j.pauseLeftTicks).ToString("o");
            j.pauseLeftTicks=0;
            j.readyUntil=j.yieldTo=j.reason=null;
            j.terminalPid=null;j.claim=null;
            if(!j.Manual)j.pid=null;
            state.lastSid=j.sid;
            if(newTurn)j.NotifyTurn();
            SaveSlot(j,before,previousSid);
            if(!newTurn)Release(); // Stops the confirmed command tree, or closes just our manual process handle.
        }
        static string FailureReason(int code)
        {
            return "实验退出码 "+code+"，请查看个人日志。";
        }
        // Keep the original command and log. Only reaching a managed runtime limit
        // keeps the live Job Object. A later exit consumes the same reservation.
        void PauseForIssue(Record j,string cause,int? exit,string reason,bool keepRunning=false)
        {
            var now=DateTime.UtcNow;
            bool alreadyReserved=j.status=="paused";
            AccountSegment(j,now);
            if(j.status=="ready" && j.runTicks==0)j.startedAt=null;
            if(!alreadyReserved)
            {
                ClearPause(j);
                j.pauseMinutes=config.pauseMinutes;
                j.renewWindowMinutes=config.renewWindowMinutes;
                j.pauseStartedAt=now.ToString("o");
                j.pauseUntil=now.AddMinutes(j.pauseMinutes).ToString("o");
            }
            j.status="paused";j.pauseCause=cause;j.reason=reason;j.exitCode=exit;
            j.readyUntil=j.yieldTo=null;j.claim=null;
            j.timeoutRunning=keepRunning;
            // A later retry gets a fresh runtime budget, without erasing total usage.
            j.limitStartTicks=j.runTicks;
            if(keepRunning)j.segmentAt=now.ToString("o");
            else
            {
                Release();
                if(!j.Manual)j.pid=null;
                j.terminalPid=null;
            }
            if(j.turnMail!=null && j.turnMail.state=="pending")j.turnMail.state="skipped";
            if(j.notify!=null && j.notify.Includes(cause))
            {
                // Snapshot the event before a retry, extension or successful exit can change it.
                var ticket=new MailTicket{eventType=cause,occurredAt=now.ToString("o"),deadline=j.pauseUntil,
                    commandRunning=keepRunning,exitCode=exit,renewWindowMinutes=j.renewWindowMinutes};
                j.pauseMail=j.pauseMail==null?new List<MailTicket>():j.pauseMail.Where(t=>t.state=="pending").ToList();
                j.pauseMail.Add(ticket);
            }
        }
        bool PollPause()
        {
            var j=Running;
            if(j==null || j.status!="paused")return false;
            if(j.timeoutRunning && (process==null || process.Exited))
            {
                if(process==null)PauseForIssue(j,"interrupted",null,"原命令已中断，未自动重跑。");
                else
                {
                    int exit=process.ExitCode;
                    if(exit==0)
                    {
                        End(j,"succeeded",exit,null);Release();Save();return true;
                    }
                    PauseForIssue(j,"failed",exit,FailureReason(exit));
                }
                Save();
            }
            return ExpirePause();
        }
        void Freeze(Record j,bool expired)
        {
            bool stoppedCommand=j.timeoutRunning;
            if(expired)PauseFollowing(j);
            if(j.status=="paused")
            {
                AccountSegment(j,DateTime.UtcNow);
                Release();
                if(stoppedCommand)j.limitStartTicks=j.runTicks;
            }
            ClearPause(j);
            j.pid=j.terminalPid=null;j.instance=j.program=null;j.claim=null;
            j.turnMail=null;
            j.pauseExpired=expired;
            j.reason=(expired?"保留时间已到，":"")+(stoppedCommand?"已停止超时命令及子进程，":"")+"已冻结在个人队列中。";
            if(j.personal)j.status="held";
            else {j.personal=true;ToBack(j,"held");}
        }
        bool ExpirePause()
        {
            var j=Running;
            if(j==null || j.status!="paused" || DateTime.UtcNow<Common.Date(j.pauseUntil))return false;
            Freeze(j,true);Save();return true;
        }
        Reply ManageTask(Caller caller,Record j,Request req,Reply reply)
        {
            if(j==null)return Reply.Fail("not_found","没有该任务，或记录已过期。");
            if(j.sid!=caller.Sid)return Reply.Fail("denied","只能调整自己的任务。");
            var invalid=Reply.Fail("invalid_state","任务状态已变化，请刷新后再操作。");
            if(req.expectedPersonal.HasValue && j.personal!=req.expectedPersonal.Value)return invalid;
            if(req.expectedAttempt.HasValue && j.attempt!=req.expectedAttempt)return invalid;
            if(req.expectedCommandRunning.HasValue && req.expectedCommandRunning!=j.CommandRunning)return invalid;
            if(req.expectedPauseUntil!=null && req.expectedPauseUntil!=j.pauseUntil)return invalid;
            switch(req.op)
            {
                case "move-to":return Reorder(caller,j,req,reply);
                case "move-last":
                    if(j.personal && j.Pending){
                        req.position=PrivateJobs(caller.Sid).Count;
                        return Reorder(caller,j,req,reply);
                    }
                    if(j.status!="queued")return invalid;
                    ToBack(j,"queued");break;
                case "hold":case "freeze":
                    if(j.status!="queued" && (j.status!="paused" || req.op=="hold"))return invalid;
                    if(j.timeoutRunning && !req.confirmStop)
                        return Reply.Fail("confirm_stop","冻结将停止仍在运行的超时命令及子进程。请先确认已保存进度。");
                    Freeze(j,false);reply.message="已冻结到个人队列，调度会跳过该任务。";break;
                case "unhold":case "unfreeze":
                    if(j.status!="held")return invalid;
                    j.reason=j.pauseCause=null;j.exitCode=null;j.pauseExpired=false;
                    if(!j.Manual && caller.Session>0)j.session=caller.Session;
                    j.status="queued";
                    reply.message=PausedFor(j.sid)?"已解冻，个人队列仍暂停补位。":"已解冻，将按队列顺序补位。";break;
                case "pause-task":
                    if(j.status=="queued" && !j.pauseOnTurn)
                    {
                        j.pauseOnTurn=true;
                        reply.message="已暂停自动启动。轮到你时才开始倒计时。";
                        break;
                    }
                    if(j.status!="running" && j.status!="ready")return invalid;
                    if(!j.Manual && !req.confirmStop)
                        return Reply.Fail("confirm_stop","暂停会停止当前命令及子进程。请确认已保存训练进度，再明确确认停止。");
                    if(CheckCurrent(j) || j.status=="paused")return invalid;
                    BeginPause(j);
                    reply.message="已暂停并保留 GPU 名额。";
                    return null;
                case "extend":
                case "resume-task":
                    if(req.op=="resume-task" && j.status=="queued" && j.pauseOnTurn)
                    {
                        j.pauseOnTurn=false;
                        reply.message="已恢复正常排队。";break;
                    }
                    if(j.status!="paused")return invalid;
                    var now=DateTime.UtcNow;
                    var until=Common.Date(j.pauseUntil);
                    if(now>=until){ExpirePause();return invalid;}
                    if(req.op=="extend")
                    {
                        if(until-now>TimeSpan.FromMinutes(j.renewWindowMinutes))
                            return Reply.Fail("too_early","仅在最后 "+j.renewWindowMinutes+" 分钟内可以续钟。");
                        var previous=j.Copy();
                        j.pauseUntil=until.AddMinutes(j.pauseMinutes).ToString("o");j.extensionCount++;
                        SaveSlot(j,previous,state.lastSid);
                        reply.message="已续钟 "+j.pauseMinutes+" 分钟。";
                        return null;
                    }
                    var paused=j.Copy();
                    if(j.timeoutRunning)
                    {
                        // Keep the worker, children, output console, claim and attempt untouched.
                        if(process==null || process.Exited){PollPause();return invalid;}
                        AccountSegment(j,now);
                        j.pauseLeftTicks=(until-now).Ticks;
                        j.pauseUntil=j.pauseStartedAt=null;
                        j.minutes=0;j.timeoutRunning=false;
                        j.status="running";StartSegment(j);
                        SaveSlot(j,paused,state.lastSid);
                        reply.message="已取消运行时限，原命令继续运行。";
                        return null;
                    }
                    if(DeviceError()!=null)return Reply.Fail("gpu_error",DeviceError());
                    ProcessWatch watch=null;
                    if(j.Manual && j.pid.HasValue)watch=Native.Watch(j.pid.Value,j.sid,j.instance);
                    // Within one turn, toggling pause/resume never replenishes the budget.
                    AccountSegment(j,now);
                    j.pauseLeftTicks=(until-now).Ticks;
                    j.pauseUntil=j.pauseStartedAt=null;
                    if(j.Manual)
                    {
                        if(watch==null){j.pid=null;j.program=j.instance=null;}
                        StartManual(j,watch);
                        try {SaveSlot(j,paused,state.lastSid);}
                        catch {Release();throw;}
                        reply.message=watch==null?"已开始手动计时，请自行运行实验或认领进程。":"已恢复原进程的空闲检测。";
                    }
                    else
                    {
                        // The owner may have signed back in after an interrupted session.
                        if(caller.Session>0)j.session=caller.Session;
                        Launch(j,paused);
                        reply.message=j.status=="running"?"已启动保存的实验命令。":j.reason;
                    }
                    return null;
                default:return invalid;
            }
            Save();return null;
        }
    }
}
