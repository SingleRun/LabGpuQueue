using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LabQueue
{
    public sealed partial class Board
    {
        sealed class ResumeWindow
        {
            public string draft,created;
            public int x,y,w,h;
            public bool tray,zoom,mini;
        }
        bool updateVisible,releasesVisible,relaunch,allowRestart;
        // WebView profiles are per session. Keep these two markers in the Windows user's
        // own directory so a new login can restore them without sharing them with the queue.
        sealed class NoticeMarkers
        {
            public string seen,hidden;
        }
        static string NoticePath
        {
            get{return Common.Demo?Path.Combine(Common.DemoDir,"preview-notices.json"):Path.Combine(Common.LocalDir,"release-notices.json");}
        }
        static NoticeMarkers ReadNotices()
        {
            try{
                if(File.Exists(NoticePath))return ReleaseStore.Read<NoticeMarkers>(NoticePath)??new NoticeMarkers();
            }catch(Exception){/* A damaged preference must not block startup. */}
            return new NoticeMarkers();
        }
        static void MarkNotice(string kind,string id)
        {
            if(String.IsNullOrEmpty(id) || id.Length>160 || (kind!="seen" && kind!="hidden"))return;
            try{
                var marks=ReadNotices();
                if(kind=="seen")marks.seen=id;else marks.hidden=id;
                ReleaseStore.Write(NoticePath,marks);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        DateTime retryRestart;
        string updateZip,manifestDigest;
        ResumeWindow restored;
        static string ResumePath
        {
            get{
                using(var p=Process.GetCurrentProcess())
                    return Path.Combine(Common.LocalDir,"resume-"+p.SessionId+(Common.Elevated()?".admin":"")+".dat");
            }
        }
        static ReleaseStore Installed()
        {
            var root=Common.InstallRoot;
            var expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"LabGpuQueue");
            if(Common.Demo || root==null || !root.Equals(expected,StringComparison.OrdinalIgnoreCase))
                throw new Problem("not_installed","请从安装后的公共桌面快捷方式打开看板。");
            return new ReleaseStore(root,Common.StateDir);
        }
        static void RequireAdministrator()
        {
            if(!Common.Elevated() || Common.Demo)throw new Problem("denied","请以管理员身份打开已安装的看板。");
        }
        async Task<Reply> ChooseRelease()
        {
            RequireAdministrator();
            var store=Installed();
            await Task.Yield();
            if(closed)return Reply.Fail("closed","窗口已关闭。");
            using(var dlg=new OpenFileDialog{Title="选择签名发布包",Filter="实验室GPU排队更新包 (*.zip)|*.zip",
                CheckFileExists=true,Multiselect=false,RestoreDirectory=true}){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return new Reply();
                var path=dlg.FileName;
                string digest=null;
                var m=await Task.Run(()=>store.Inspect(path,false,out digest));
                updateZip=path;manifestDigest=digest;
                return new Reply{message=Path.GetFileName(path),update=new UpdateView{
                    target=m.version,notes=m.notes,desktopOnly=m.desktopCompatible}};
            }
        }
        Reply PublishRelease(DesktopAction a)
        {
            RequireAdministrator();
            var store=Installed();
            if(updateZip==null || manifestDigest==null)throw new Problem("missing","请先选择更新包。");
            string digest;
            var m=store.Inspect(updateZip,true,out digest,manifestDigest);
            ReleaseStore.CheckTarget(store.Current(),m,a.desktopOnly);
            if(m.version!=a.id)throw new Problem("changed","版本已变更，请重新选择更新包。");
            return Wire.Call(new Request{op="update-publish",target=m.version,due=a.due,desktopOnly=a.desktopOnly});
        }
        void UpdateAvailable(Reply result)
        {
            if(!result.ok)return;
            var u=result.update;
            allowRestart=u!=null && u.managed && u.restart && !Common.Demo && Common.InstallRoot!=null;
            if(allowRestart && !Visible && !editing && !exiting && !relaunch && tray!=null && tray.Visible && DateTime.UtcNow>=retryRestart){
                retryRestart=DateTime.UtcNow.AddSeconds(30);
                Post(new{type="prepareUpdate"});
            }
        }
        void PrepareRestart(string draft)
        {
            if(!allowRestart || String.IsNullOrEmpty(draft) || draft.Length>180000)
                throw new Problem("invalid","当前无法重启更新，请刷新后重试。");
            var store=Installed();
            string target=store.Current().desktop;
            if(target==BuildVersion.Value)throw new Problem("changed","更新版本已变更，请刷新后重试。");
            store.VerifyFolder(target);
            if(!File.Exists(Path.Combine(store.Root,Common.ProductName+".exe")))throw new FileNotFoundException("找不到桌面启动器。");
            var b=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
            var state=new ResumeWindow{created=Common.Now(),draft=draft,x=b.X,y=b.Y,w=b.Width,h=b.Height,
                zoom=maximized,mini=WindowState==FormWindowState.Minimized,tray=!Visible};
            var bytes=Common.Utf8.GetBytes(Common.Json(state));
            Directory.CreateDirectory(Common.LocalDir);
            try{File.WriteAllBytes(ResumePath,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));}
            finally{Array.Clear(bytes,0,bytes.Length);}
            relaunch=true;
            BeginInvoke(new Action(ExitBoard));
        }
        void ReadResume(bool restore)
        {
            if(Common.Demo || Common.InstallRoot==null)return;
            try{
                var path=ResumePath;
                if(!File.Exists(path) || new FileInfo(path).Length>1024*1024)return;
                var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
                ResumeWindow r;
                try{r=Common.Parse<ResumeWindow>(Common.Utf8.GetString(bytes));}
                finally{Array.Clear(bytes,0,bytes.Length);}
                if((DateTime.UtcNow-Common.Date(r.created)).TotalMinutes>15){File.Delete(path);return;}
                restored=r;
                var b=new Rectangle(r.x,r.y,r.w,r.h);
                if(b.Width>0 && b.Height>0 && Screen.FromRectangle(b).WorkingArea.Contains(b)){
                    StartPosition=FormStartPosition.Manual;Bounds=b;
                }
                if(r.zoom)WindowState=FormWindowState.Maximized;
                if(restore && r.mini)WindowState=FormWindowState.Minimized;
                if(restore && r.tray)Shown+=(s,e)=>Close();
            }catch{}
        }
        void StartReplacement()
        {
            try{
                var root=Installed().Root;
                using(Process.Start(new ProcessStartInfo(Path.Combine(root,Common.ProductName+".exe"),"ui --restore")
                    {UseShellExecute=false,WorkingDirectory=root})){}
            }catch(Exception e){
                MessageBox.Show("请从桌面快捷方式重新打开看板。\n"+e.Message,Common.ProductName,MessageBoxButtons.OK,MessageBoxIcon.Error);
            }
        }
    }
}
