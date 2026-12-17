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
        static string Resolve(string file,string cwd)
        {
            if(String.IsNullOrWhiteSpace(file) || file.IndexOf('"')>=0)
                throw new Problem("bad_command","请指定可执行文件。");
            var paths=new List<string>();
            if(Path.IsPathRooted(file) || file.IndexOfAny(new[]{'\\','/'})>=0) paths.Add(cwd);
            else
            {
                paths.Add(Environment.SystemDirectory);
                paths.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                paths.AddRange((Environment.GetEnvironmentVariable("PATH")??"").Split(';'));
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
        public static Reply Submit(string name,string cwd,string[] cmd,int minutes,List<string> extra,MailSelection notify=null,bool showTerminal=true)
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
            if(spec.args.Sum(a=>Native.Quote(a).Length+1)+file.Length>32000)
                throw new Problem("too_large","命令行过长。请使用配置文件。");
            return Wire.Call(new Request {op="submit",name=name.Trim(),payload=Common.Seal(spec),showTerminal=showTerminal,minutes=minutes,notify=notify});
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
            using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete))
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
