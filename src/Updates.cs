using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;

namespace LabQueue
{
    public sealed class ClientView
    {
        public string user,kind,version,lastSeen;
        public int session,pid;
        public bool online;
    }
    public sealed class UpdateView
    {
        public string service,desktop,client,phase,target,due,notes,message,noticeId;
        public bool desktopOnly,managed,restart,waitingForIdle;
        public ClientView[] clients;
        public ReleaseNote[] history;
    }
    public sealed class ReleaseNote
    {
        public string version,date,notes,tip;
        // Included in both signed executables. No access to retired installation folders is required.
        internal static readonly ReleaseNote[] Catalog=ReadCatalog();
        static ReleaseNote[] ReadCatalog()
        {
            using(var stream=typeof(ReleaseNote).Assembly.GetManifestResourceStream("queue.releases")){
                if(stream==null)return new ReleaseNote[0];
                using(var reader=new StreamReader(stream,Common.Utf8))
                    return Common.Parse<ReleaseNote[]>(reader.ReadToEnd());
            }
        }
        internal static UpdateView Local()
        {
            return new UpdateView{client=BuildVersion.Value,desktop=BuildVersion.Value,phase="idle",history=Catalog};
        }
    }

    internal sealed partial class Scheduler
    {
        readonly ReleaseStore store;
        Versions versions;
        UpdatePlan plan;
        ReleaseNote[] releases;
        void RefreshReleases()
        {
            // A trial loads new code before it is published. Only include committed versions.
            var desktop=new Version(versions.desktop);
            var entries=ReleaseNote.Catalog.Where(x=>new Version(x.version)<=desktop).ToList();
            if(!entries.Any(x=>x.version==versions.desktop)){
                // A desktop-only update may be newer than the scheduler's embedded catalog.
                var notes=plan!=null && plan.phase=="completed" && plan.target==versions.desktop ? plan.notes : null;
                if(notes==null){
                    try{notes=store.VerifyManifest(versions.desktop).notes;}
                    catch(Exception){/* Optional release text must never interfere with scheduling. */}
                }
                entries.Insert(0,new ReleaseNote{version=versions.desktop,notes=notes});
            }
            releases=entries.ToArray();
        }
        bool checking,frozen;
        readonly Dictionary<string,ClientView> clients=new Dictionary<string,ClientView>();
        string ClientFile {get{return Path.Combine(store.Data,"update-clients.json");}}
        internal bool Drained {get{lock(gate)return frozen;}}
        internal bool Healthy
        {
            get{lock(gate)return !stopped && fault==null && ledger.Healthy && mail.Healthy &&
                DeviceError()==null && Running==null && !state.jobs.Any(x=>x.status=="running" || x.status=="ready");}
        }
        internal void Activate()
        {
            lock(gate){
                versions=store.Current();plan=store.Plan();
                if(versions.service!=BuildVersion.Value || plan==null || plan.phase!="completed")
                    throw new InvalidDataException("发布版本尚未提交。");
                RefreshReleases();
                checking=false;
            }
        }
        void LoadUpdates()
        {
            if(store==null)return;
            versions=store.Current();
            plan=store.Plan();
            if(checking!=(plan!=null && plan.phase=="checking") ||
                (checking?plan.target:versions.service)!=BuildVersion.Value)
                throw new InvalidDataException("调度器与安装记录不匹配。");
            RefreshReleases();
            try{
                if(File.Exists(ClientFile))foreach(var c in ReleaseStore.Read<ClientView[]>(ClientFile))
                    clients[c.session+"-"+c.pid]=c;
            }catch{clients.Clear();}
        }
        bool Due {get{return ReleaseStore.Pending(plan) && (plan.phase!="scheduled" || Common.Date(plan.due)<=DateTime.UtcNow);}}
        string UpdateBlock
        {
            get{
                if(checking || frozen)return "正在切换调度服务，队列已保存。";
                if(Due && !plan.desktopOnly)return "等待当前实验释放名额后更新，后续派发暂缓。";
                return null;
            }
        }
        UpdateView UpdateStatus(Caller c,Request r)
        {
            bool board=r.client=="desktop" || r.client=="tray",mcp=r.client=="mcp";
            string version=ReleaseStore.Valid(r.clientVersion)?r.clientVersion:null;
            var u=new UpdateView{managed=store!=null,service=versions==null?BuildVersion.Value:versions.service,
                desktop=versions==null?BuildVersion.Value:versions.desktop,client=version,phase="idle"};
            // A matching desktop already has the catalog from its local initialization packet.
            if(r.includeReleases && (!board || version!=u.service || version!=u.desktop))
                u.history=releases??ReleaseNote.Catalog;
            if(store==null)return u;
            if(plan!=null){
                u.phase=plan.phase;u.target=plan.target;u.due=plan.due;u.notes=plan.notes;
                u.message=plan.message;u.desktopOnly=plan.desktopOnly;u.noticeId=plan.noticeId;
                // Only this specific dispatch block is explained by the waiting banner.
                u.waitingForIdle=plan.phase=="waiting" && !plan.desktopOnly && !checking && !frozen && fault==null;
            }
            if((board || mcp) && version!=null && c.Session>0){
                string key=c.Session+"-"+c.Pid;
                // Presence is informational. No decision about permissions or safe cleanup depends on it.
                clients[key]=new ClientView{user=Common.Clean(c.Name,100),session=c.Session,pid=c.Pid,version=version,
                    kind=r.client,lastSeen=Common.Now()};
                if(clients.Count>128)clients.Remove(clients.OrderBy(k=>k.Value.lastSeen).First().Key);
                u.restart=(board?u.desktop:u.service)!=version;
            }
            if(c.Admin && r.updateDetails){
                var now=DateTime.UtcNow;
                u.clients=clients.Values.OrderBy(x=>x.user).ThenBy(x=>x.session).Select(x=>new ClientView{
                    user=x.user,session=x.session,kind=x.kind,pid=x.pid,version=x.version,lastSeen=x.lastSeen,
                    online=(now-Common.Date(x.lastSeen)).TotalSeconds<25}).ToArray();
            }
            return u;
        }
        internal Reply Publish(Caller c,Request r)
        {
            if(!c.Admin)return Reply.Fail("denied","仅提升权限的管理员可以发布更新。");
            if(store==null)return Reply.Fail("not_installed","请使用安装后的共享服务。");
            try{
                var manifest=store.VerifyFolder(r.target);
                lock(gate){
                    if(stopped || checking || frozen || ReleaseStore.Pending(plan))
                        return Reply.Fail("busy","已有更新正在进行。");
                    ReleaseStore.CheckTarget(versions,manifest,r.desktopOnly);
                    DateTime due;
                    if(!String.IsNullOrEmpty(r.due) && (!DateTime.TryParseExact(r.due,"yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                        CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out due)
                        || due<=DateTime.UtcNow))return Reply.Fail("invalid","请选择将来的更新时间。");
                    var next=new UpdatePlan{previous=versions,target=manifest.version,notes=manifest.notes,desktopOnly=r.desktopOnly,noticeId=Guid.NewGuid().ToString("N"),
                        due=r.due,phase=String.IsNullOrEmpty(r.due)?"waiting":"scheduled"};
                    store.Save(next);plan=next;
                    return new Reply{message=plan.phase=="scheduled"?"已安排更新。":r.desktopOnly?"正在发布新版界面。":"已发布，将在名额空闲时更新。"};
                }
            }catch(Exception ex){return Reply.Fail("invalid_update",Common.Clean(ex.Message,240));}
        }
        Reply CancelUpdate(Caller caller,string target)
        {
            if(!caller.Admin)return Reply.Fail("denied","仅管理员可以撤回更新。");
            if(store==null || !ReleaseStore.Pending(plan) || plan.target!=target || checking || frozen)
                return Reply.Fail("invalid_state","已进入切换阶段或更新计划已变更。");
            store.Finish(plan,"cancelled","管理员已撤回更新。");
            return new Reply{message=plan.message};
        }
        // Every path into a GPU slot, including adoption, observes UpdateBlock under the same gate.
        bool Maintenance()
        {
            if(frozen || checking)return true;
            if(!Due)return false;
            if(plan.phase=="scheduled"){
                plan.phase="waiting";
                try{store.Save(plan);}catch{plan.phase="scheduled";throw;}
            }
            if(plan.desktopOnly){
                try{
                    ReleaseStore.CheckTarget(versions,store.VerifyFolder(plan.target),true);
                    store.Commit(plan);versions=store.Current();RefreshReleases();
                }catch{
                    if(plan.phase!="completed")store.Finish(plan,"failed","界面校验或切换失败，继续使用原版本。");
                    else throw;
                }
                return false;
            }
            if(Running!=null)return false;
            if(mail.Delivering)return true;
            ledger.Flush(DateTime.UtcNow,true);
            if(!ledger.Healthy || !mail.Healthy){
                store.Finish(plan,"failed","用量或邮件数据异常，已取消本次更新。");return false;
            }
            Save();
            try{ReleaseStore.Write(ClientFile,clients.Values.ToArray());}catch(IOException){}
            frozen=true;
            return true;
        }
    }
}
