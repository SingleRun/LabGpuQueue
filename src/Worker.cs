using System;
using System.IO;
using System.Diagnostics;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Threading.Tasks;

namespace LabQueue
{
    internal static class Submitter
    {
        static string Resolve(string file,string cwd,string savedPath=null)
        {
            if(String.IsNullOrWhiteSpace(file) || file.IndexOf('"')>=0)
                throw new Problem("bad_command","请指定可执行文件。");
            var paths=new List<string>();
            if(Path.IsPathRooted(file) || file.IndexOfAny(new[]{'\\','/'})>=0) paths.Add(cwd);
            else
            {
                paths.Add(Environment.SystemDirectory);
                paths.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                paths.AddRange((savedPath??Environment.GetEnvironmentVariable("PATH")??"").Split(';'));
            }
            foreach(string root in paths)
            {
                try
                {
                    if(String.IsNullOrWhiteSpace(root)) continue;
                    var path=Path.GetFullPath(Path.Combine(root.Trim().Trim('"'),file));
                    if(!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) path+=".exe";
                    if(File.Exists(path)) return path;
                }
                catch(ArgumentException) {}
                catch(NotSupportedException) {}
            }
            throw new Problem("bad_command","找不到可执行文件 "+file+"。请用 .exe 完整路径，脚本需显式指定解释器。");
        }
        static bool Inherit(string name)
        {
            string n=name.ToUpperInvariant();
            return n=="PATH" || n=="VIRTUAL_ENV" || n=="PYTHONPATH" || n=="PYTHONHOME" ||
                   n=="PYTHONUTF8" || n=="PYTHONIOENCODING" || n=="PYTHONNOUSERSITE" ||
                   n.StartsWith("CONDA_") || n.StartsWith("CUDA_PATH") || n=="CUDA_HOME" ||
                   n=="OMP_NUM_THREADS" || n=="MKL_NUM_THREADS";
        }
        public static Reply Submit(string name,string cwd,string[] cmd,int minutes,List<string> extra,MailSelection notify=null,bool showTerminal=true,string originalLine=null,PushSpec push=null)
        {
            var job=Prepare(name,cwd,cmd,minutes,extra,notify,showTerminal);
            var reply=Wire.Call(new Request{op="submit",kind=job.kind,name=job.name,payload=job.payload,
                showTerminal=job.showTerminal,minutes=job.minutes,notify=job.notify,push=push});
            return Remember(reply,cmd,originalLine);
        }
        internal static Submission Prepare(string name,string cwd,string[] cmd,int minutes,List<string> extra,MailSelection notify,bool showTerminal)
        {
            if(cmd==null || cmd.Length==0) throw new Problem("invalid","请在 -- 后填写实验命令。");
            if(String.IsNullOrWhiteSpace(name) || name.Trim().Length>80) throw new Problem("invalid","任务名应为 1 至 80 字。");
            cwd=Path.GetFullPath(String.IsNullOrWhiteSpace(cwd)?Environment.CurrentDirectory:cwd);
            if(!Directory.Exists(cwd)) throw new Problem("bad_directory","工作目录不存在或不可访问。");
            string file=Resolve(cmd[0],cwd);
            var env=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(DictionaryEntry v in Environment.GetEnvironmentVariables())
                if(Inherit((string)v.Key)) env[(string)v.Key]=(string)v.Value;
            foreach(string item in extra)
            {
                int i=item.IndexOf('=');
                string key=i<0?item:item.Substring(0,i);
                string value=i<0?Environment.GetEnvironmentVariable(key):item.Substring(i+1);
                if(String.IsNullOrWhiteSpace(key) || value==null || key.IndexOf('\0')>=0 || key.Equals("CUDA_VISIBLE_DEVICES",StringComparison.OrdinalIgnoreCase))
                    throw new Problem("invalid_env","环境变量无效、未定义或由调度器管理。");
                env[key]=value;
            }
            var spec=new Spec {file=file,cwd=cwd,args=cmd.Skip(1).ToArray(),env=env};
            CheckLength(spec);
            return new Submission{kind="command",name=name.Trim(),payload=Common.Seal(spec),showTerminal=showTerminal,minutes=minutes,notify=notify};
        }
        internal static Reply Batch(List<Submission> jobs,List<string> lines,PushSpec push=null)
        {
            var request=new Request{op="submit-batch",items=jobs.ToArray(),push=push};
            if(Common.Utf8.GetByteCount(Common.Json(request))>Common.MaxBytes)
                return Reply.Fail("too_large","整批未提交。加密后的批次超过 1 MiB，请拆成较小的批次。");
            var reply=Wire.Call(request);
            if(reply.ok && lines.Count>0){
                try {CommandHistory.Local.RememberBatch(lines);}
                catch(Exception){reply.message+="本机命令历史写入失败。";}
            }
            return reply;
        }
        static void CheckLength(Spec spec)
        {
            if(spec.args.Sum(a=>Native.Quote(a).Length+1)+spec.file.Length>32000)
                throw new Problem("too_large","命令行过长。请使用配置文件。");
        }
        internal static string DisplayArg(string arg)
        {
            return arg.Length==0 || arg.Any(Char.IsWhiteSpace) || arg.Contains("\"")?Native.Quote(arg):arg;
        }
        static Reply Remember(Reply reply,string[] command,string originalLine)
        {
            if(reply.ok)
            {
                // The scheduler has already accepted the request. A local storage
                // error must never cause the caller to resubmit the experiment.
                try {CommandHistory.Local.Remember(originalLine??String.Join(" ",command.Select(DisplayArg)));}
                catch(Exception){reply.message=(reply.message??"命令已保存。")+"本机命令历史写入失败。";}
            }
            return reply;
        }
        // The service only handles ciphertext. Keep the original working directory and
        // environment, even when the editor is a different client from the submitter.
        public static Reply Command(string id,string[] replacement=null,int? revision=null,string originalLine=null)
        {
            if(!Common.ValidId(id))throw new Problem("bad_id","请指定有效任务编号。");
            if(replacement!=null && (replacement.Length==0 || replacement.Any(s=>s==null || s.IndexOf('\0')>=0)))
                throw new Problem("invalid","请填写完整的实验命令。");
            var result=Wire.Query("read-command",id);
            if(!result.ok)return result;
            if(replacement!=null && result.task.commandRunning)
                return Reply.Fail("invalid_state","原命令仍在运行，暂时无法修改。");
            if(revision.HasValue && revision!=result.revision)
                return Reply.Fail("conflict","命令已在其他窗口或客户端修改。请重新读取后再编辑。");
            Spec spec;
            try {spec=Common.Open(result.payload);}
            catch(Exception){return Reply.Fail("unreadable","当前 Windows 账号无法读取原命令，任务未修改。");}
            result.payload=null;
            if(replacement==null)
            {
                result.cwd=spec.cwd;
                result.command=new[]{spec.file}.Concat(spec.args).ToArray();
                result.commandLine=String.Join(" ",result.command.Select(DisplayArg));
                return result;
            }
            if(!Directory.Exists(spec.cwd))throw new Problem("bad_directory","原工作目录不存在或不可访问。");
            var path=spec.env.FirstOrDefault(p=>String.Equals(p.Key,"PATH",StringComparison.OrdinalIgnoreCase)).Value;
            spec.file=Resolve(replacement[0],spec.cwd,path);
            spec.args=replacement.Skip(1).ToArray();
            CheckLength(spec);
            var reply=Wire.Call(new Request{op="edit-command",id=id,revision=result.revision,payload=Common.Seal(spec)});
            return Remember(reply,replacement,originalLine);
        }
    }

    internal static class Worker
    {
        static async Task Copy(StreamReader reader,TextWriter output)
        {
            var buf=new char[4096];
            int n;
            while((n=await reader.ReadAsync(buf,0,buf.Length).ConfigureAwait(false))>0)
            {
                output.Write(buf,0,n);
                output.Flush();
            }
        }
        public static int Run(string id)
        {
            if(!Common.ValidId(id)) return 125;
            Reply reply=Wire.Query("fetch",id);
            if(!reply.ok) return 125;
            string path=Common.LogPath(id);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            int attempt=reply.task==null?1:reply.task.attempt;
            using(var stream=new FileStream(path,attempt>1?FileMode.Append:FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete))
            using(var log=TextWriter.Synchronized(new StreamWriter(stream,new UTF8Encoding(false)) {AutoFlush=true}))
            {
                try
                {
                    var spec=Common.Open(reply.payload);
                    var si=new ProcessStartInfo(spec.file,String.Join(" ",spec.args.Select(Native.Quote)))
                    {
                        WorkingDirectory=spec.cwd, UseShellExecute=false,CreateNoWindow=true,
                        RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,
                        StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
                    };
                    foreach(var kv in spec.env) si.EnvironmentVariables[kv.Key]=kv.Value;
                    if(!si.EnvironmentVariables.ContainsKey("PYTHONUNBUFFERED")) si.EnvironmentVariables["PYTHONUNBUFFERED"]="1";
                    if(!si.EnvironmentVariables.ContainsKey("PYTHONIOENCODING")) si.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
                    si.EnvironmentVariables["CUDA_VISIBLE_DEVICES"]=Common.Demo?"-1":reply.gpuUuid;
                    si.EnvironmentVariables["GPUQ_JOB_ID"]=id;
                    if(attempt>1)log.WriteLine("\r\n[GPUQ] ── 第 {0} 次执行 ──",attempt);
                    log.WriteLine("[GPUQ] {0}  {1}  {2}",DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),id,Common.Demo?"demo / CPU":reply.gpuUuid);
                    using(var child=Process.Start(si))
                    {
                        child.StandardInput.Close();
                        var stdout=Copy(child.StandardOutput,log);var stderr=Copy(child.StandardError,log);
                        child.WaitForExit();
                        // A detached child can hold the output pipes open. The scheduler reaps it.
                        Task.WaitAll(new[]{stdout,stderr},3000);
                        return child.ExitCode;
                    }
                }
                catch(Exception ex) {log.WriteLine("[GPUQ] "+ex.Message);return 125;}
            }
        }
    }
}
