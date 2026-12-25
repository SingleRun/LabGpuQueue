using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace LabQueue
{
    // This small on-disk contract is also compiled into the fixed service bootstrap.
    public sealed class Versions
    {
        public string service,desktop;
    }
    public sealed class ReleaseManifest
    {
        public string product,version,notes;
        public int format,protocol;
        public bool desktopCompatible;
        public Dictionary<string,string> files;
    }
    public sealed class UpdatePlan
    {
        public string target,notes,phase,due,message,noticeId;
        public bool desktopOnly;
        public Versions previous;
    }
    internal sealed class ReleaseStore
    {
        internal const string Product="实验室GPU排队";
        internal static readonly string[] Payload={"gpuq.exe",Product+".exe","Microsoft.Web.WebView2.Core.dll",
            "Microsoft.Web.WebView2.WinForms.dll","WebView2Loader.dll","ThirdPartyNotices.txt","README.md","AGENT.md"};
        internal static readonly string[] Metadata={"release.json","release.sig"};
        static readonly string[] StateFiles={"queue.json","config.json","usage.json","mail.dat"};
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        internal readonly string Root,Data,VersionsDir,Pointer,PlanFile;
        readonly string backup;
        internal ReleaseStore(string root,string data)
        {
            Root=Path.GetFullPath(root);Data=Path.GetFullPath(data);
            VersionsDir=Path.Combine(Root,"versions");
            Pointer=Path.Combine(Root,"current.json");
            PlanFile=Path.Combine(Data,"update.json");
            backup=Path.Combine(Data,"update-backup");
        }
        internal static bool Valid(string v)
        {
            Version parsed;
            return v!=null && v.Length<=24 && Regex.IsMatch(v,@"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")
                && Version.TryParse(v,out parsed) && parsed.ToString()==v &&
                parsed.Major<65535 && parsed.Minor<65535 && parsed.Build<65535;
        }
        internal string Folder(string v)
        {
            if(!Valid(v))throw new InvalidDataException("版本号格式无效。");
            return Path.Combine(VersionsDir,v);
        }
        static void Regular(string path)
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("更新目录不允许使用链接。");
        }
        internal static T Read<T>(string path)
        {
            using(var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            using(var r=new StreamReader(s,Utf8)){
                if(s.Length>65536)throw new InvalidDataException("更新描述文件超出限制。");
                return new JavaScriptSerializer().Deserialize<T>(r.ReadToEnd());
            }
        }
        internal static void Write(string path,object value)
        {
            byte[] bytes=Utf8.GetBytes(new JavaScriptSerializer().Serialize(value));
            Atomic(path,bytes);
        }
        static void Atomic(string path,byte[] bytes)
        {
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    f.Write(bytes,0,bytes.Length);f.Flush(true);
                }
                if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        internal Versions Current()
        {
            var v=Read<Versions>(Pointer);
            if(v==null || !Valid(v.service) || !Valid(v.desktop))throw new InvalidDataException("安装版本记录异常。");
            return v;
        }
        internal UpdatePlan Plan()
        {
            return File.Exists(PlanFile)?Read<UpdatePlan>(PlanFile):null;
        }
        internal void Save(UpdatePlan p){Write(PlanFile,p);}
        internal static bool Pending(UpdatePlan p)
        {
            return p!=null && (p.phase=="scheduled" || p.phase=="waiting" || p.phase=="checking");
        }
        internal static string Hash(byte[] data)
        {
            using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(data)).Replace("-","");
        }
        ReleaseManifest Authenticate(byte[] json,byte[] signature)
        {
            var cp=new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey};
            using(var rsa=new RSACryptoServiceProvider(cp)){
                rsa.PersistKeyInCsp=false;
                rsa.FromXmlString(File.ReadAllText(Path.Combine(Root,"publisher.xml"),Utf8));
                if(rsa.KeySize<2048 || !rsa.VerifyData(json,"SHA256",signature))
                    throw new InvalidDataException("更新包签名无效或发布者与首次安装不一致。");
            }
            var m=new JavaScriptSerializer().Deserialize<ReleaseManifest>(Utf8.GetString(json));
            if(m==null || m.format!=1 || m.product!=Product || m.protocol!=1 || !Valid(m.version) ||
                m.files==null || m.files.Count!=Payload.Length || Payload.Any(x=>!m.files.ContainsKey(x)) ||
                m.notes==null || m.notes.Length>1800)
                throw new InvalidDataException("更新包不兼容当前程序或缺少必需文件。");
            return m;
        }
        internal static void CheckTarget(Versions v,ReleaseManifest m,bool desktopOnly)
        {
            if(desktopOnly && !m.desktopCompatible)throw new InvalidDataException("此版本需要一起更新调度服务。");
            Version target=new Version(m.version);
            if(target<=new Version(desktopOnly?v.desktop:v.service) || target<new Version(v.desktop))
                throw new InvalidDataException("请使用比当前版本更新的安装包。");
        }
        internal ReleaseManifest VerifyManifest(string v)
        {
            string dir=Folder(v);Regular(VersionsDir);Regular(dir);
            foreach(string name in Metadata)Regular(Path.Combine(dir,name));
            var m=Authenticate(File.ReadAllBytes(Path.Combine(dir,"release.json")),File.ReadAllBytes(Path.Combine(dir,"release.sig")));
            if(m.version!=v)throw new InvalidDataException("目录与签名版本不一致。");
            return m;
        }
        internal ReleaseManifest VerifyFolder(string v)
        {
            var m=VerifyManifest(v);
            string dir=Folder(v);
            foreach(string name in Payload)Regular(Path.Combine(dir,name));
            foreach(string name in Payload){
                string file=Path.Combine(dir,name);
                if(Hash(File.ReadAllBytes(file))!=m.files[name])throw new InvalidDataException("完整性检查失败 "+name);
                if(name.EndsWith(".exe") && AssemblyName.GetAssemblyName(file).Version.ToString(3)!=v)
                    throw new InvalidDataException("可执行文件版本不一致。");
            }
            return m;
        }
        static byte[] Bytes(ZipArchive zip,string name,int max)
        {
            var entry=zip.GetEntry(name);
            if(entry==null || entry.Length<1 || entry.Length>max)throw new InvalidDataException("更新包文件缺失或大小异常 "+name);
            var data=new byte[(int)entry.Length];
            using(var s=entry.Open()){
                int n=0;
                while(n<data.Length){int got=s.Read(data,n,data.Length-n);if(got==0)throw new EndOfStreamException();n+=got;}
                if(s.ReadByte()!=-1)throw new InvalidDataException("解压内容超出限制。");
            }
            return data;
        }
        // Only open a local file selected by the elevated desktop. The service never opens a client path.
        // Fixed destinations, bounded reads and a pinned signing key exclude arbitrary ZIP contents.
        internal ReleaseManifest Inspect(string file,bool stage,out string digest,string expected=null)
        {
            if(new FileInfo(file).Length>64*1024*1024)throw new InvalidDataException("压缩包过大。");
            using(var zip=ZipFile.OpenRead(file)){
                if(zip.Entries.Count>64 || zip.Entries.Any(e=>e.FullName.Contains("\\") || e.FullName.Contains(":") ||
                    e.FullName.StartsWith("/") || e.FullName.Split('/').Contains("..")) ||
                    zip.Entries.GroupBy(e=>e.FullName,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()!=1))
                    throw new InvalidDataException("更新包内的路径无效或重复。");
                var json=Bytes(zip,"dist/release.json",65536);
                var sig=Bytes(zip,"dist/release.sig",1024);
                var m=Authenticate(json,sig);
                digest=Hash(json);
                if(expected!=null && digest!=expected)throw new InvalidDataException("所选更新包已变更，请重新选择。");
                CheckTarget(Current(),m,false);
                string temp=null;
                try{
                    if(stage){
                        Regular(VersionsDir);
                        temp=Path.Combine(VersionsDir,".stage-"+Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(temp);
                        File.WriteAllBytes(Path.Combine(temp,"release.json"),json);
                        File.WriteAllBytes(Path.Combine(temp,"release.sig"),sig);
                    }
                    int left=48*1024*1024;
                    foreach(string name in Payload){
                        var b=Bytes(zip,name.EndsWith(".md")?name:"dist/"+name,Math.Min(16*1024*1024,left));
                        left-=b.Length;
                        if(Hash(b)!=m.files[name])throw new InvalidDataException("更新包文件校验失败 "+name);
                        if(stage)File.WriteAllBytes(Path.Combine(temp,name),b);
                    }
                    if(stage){
                        var dest=Folder(m.version);
                        if(!Directory.Exists(dest))Directory.Move(temp,dest);
                        var existing=VerifyFolder(m.version);
                        if(Hash(File.ReadAllBytes(Path.Combine(dest,"release.json")))!=Hash(json))
                            throw new InvalidDataException("该版本号已对应另一份发布内容。");
                        return existing;
                    }
                    return m;
                }finally{if(temp!=null && Directory.Exists(temp))RemoveKnown(temp,Metadata.Concat(Payload));}
            }
        }
        static void RemoveKnown(string dir,IEnumerable<string> names)
        {
            Regular(dir);
            foreach(var name in names)File.Delete(Path.Combine(dir,name));
            Directory.Delete(dir,false);
        }
        internal void Snapshot()
        {
            if(Directory.Exists(backup))RemoveKnown(backup,StateFiles);
            Directory.CreateDirectory(backup);
            foreach(string file in StateFiles){
                string from=Path.Combine(Data,file);
                if(File.Exists(from)){Regular(from);File.Copy(from,Path.Combine(backup,file));}
            }
            if(!File.Exists(Path.Combine(backup,"queue.json")))throw new InvalidDataException("没有可恢复的队列副本。");
        }
        internal void Restore(UpdatePlan plan)
        {
            Regular(backup);
            if(!File.Exists(Path.Combine(backup,"queue.json")))throw new InvalidDataException("队列备份缺失。");
            foreach(string file in StateFiles){
                string from=Path.Combine(backup,file),to=Path.Combine(Data,file);
                if(File.Exists(from))Atomic(to,File.ReadAllBytes(from));else File.Delete(to);
            }
            Write(Pointer,plan.previous);
        }
        internal void CheckSnapshot()
        {
            // Protocol 1 requires a read-only trial. No submissions, migrations or mail deliveries
            // can be acknowledged before the new scheduler is committed.
            foreach(string file in StateFiles){
                string a=Path.Combine(backup,file),b=Path.Combine(Data,file);
                if(File.Exists(a)!=File.Exists(b) || (File.Exists(a) && Hash(File.ReadAllBytes(a))!=Hash(File.ReadAllBytes(b))))
                    throw new InvalidDataException("新版在健康检查期间改写了共享数据。");
            }
        }
        internal void Finish(UpdatePlan p,string phase,string message)
        {
            string previous=p.phase;
            p.phase=phase;p.message=message;
            try{Save(p);}catch{p.phase=previous;throw;}
            try{if(Directory.Exists(backup))RemoveKnown(backup,StateFiles);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        internal void Commit(UpdatePlan p)
        {
            var v=new Versions{service=p.desktopOnly?p.previous.service:p.target,desktop=p.target};
            Write(Pointer,v);
            try{Finish(p,"completed",p.desktopOnly?"界面已发布，调度服务继续运行。":"健康检查通过，已恢复原派发设置。");}
            catch{Write(Pointer,p.previous);throw;}
        }
        internal void Clean()
        {
            var current=Current();var plan=Plan();
            Regular(VersionsDir);
            foreach(var dir in Directory.GetDirectories(VersionsDir)){
                var name=Path.GetFileName(dir);
                if(!Valid(name) || name==current.desktop || name==current.service ||
                    (Pending(plan) && (name==plan.target || name==plan.previous.desktop || name==plan.previous.service)))continue;
                // Leave unannounced stages alone while an admin is publishing.
                if(new Version(name)>new Version(current.desktop) && (plan==null || plan.target!=name))continue;
                try{
                    Regular(dir);
                    var allowed=Metadata.Concat(Payload).ToArray();
                    if(Directory.EnumerateFileSystemEntries(dir).Any(f=>!allowed.Contains(Path.GetFileName(f))))continue;
                    foreach(var f in Directory.GetFiles(dir)){
                        Regular(f);
                        using(File.Open(f,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
                    }
                    // Renaming first prevents fresh launches from entering a partially deleted version.
                    string retired=dir+".retired";
                    Directory.Move(dir,retired);
                    try{RemoveKnown(retired,allowed);}
                    catch{if(Directory.Exists(retired))Directory.Move(retired,dir);throw;}
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
