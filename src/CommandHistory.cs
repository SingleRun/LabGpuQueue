using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace LabQueue
{
    // Only the submitting Windows account accesses this file. The scheduler
    // never handles command history, decrypted command lines or storage paths.
    internal sealed class CommandHistory
    {
        internal const int Capacity=50;
        readonly string path;

        internal static CommandHistory Local
        {
            get {return new CommandHistory(Path.Combine(Common.Demo?Common.DemoDir:Common.LocalDir,
                Common.Demo?"preview-commands.dat":"commands.dat"));}
        }

        internal CommandHistory(string file){path=file;}

        static bool Valid(string line)
        {
            return !String.IsNullOrWhiteSpace(line) && line.Length<=32000 &&
                line.IndexOfAny(new[]{'\r','\n','\0'})<0;
        }

        // Coordinate submissions from other sessions, the desktop, CLI and MCP.
        FileStream Lock()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            for(int retry=0;;retry++)
            {
                try {return new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,
                    FileShare.None,1,FileOptions.DeleteOnClose);}
                catch(IOException){if(retry>=12)throw;Thread.Sleep(15);}
            }
        }
        internal string[] Read()
        {
            if(!File.Exists(path))return new string[0];
            byte[] bytes;
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                if(stream.Length>12*1024*1024)throw new InvalidDataException();
                using(var reader=new BinaryReader(stream))bytes=reader.ReadBytes((int)stream.Length);
            }
            var plain=ProtectedData.Unprotect(bytes,null,DataProtectionScope.CurrentUser);
            try
            {
                var lines=Common.Parse<string[]>(Common.Utf8.GetString(plain));
                if(lines==null || lines.Length>Capacity || !lines.All(Valid))throw new InvalidDataException();
                return lines;
            }
            finally {Array.Clear(plain,0,plain.Length);}
        }

        internal void Clear()
        {
            using(Lock())File.Delete(path);
        }

        internal void Remember(string line)
        {
            // Multi-line arguments cannot round-trip through a single-line input.
            if(!Valid(line))return;
            using(Lock())
            {
                var lines=new List<string>(Read());
                if(lines.Count>0 && lines[0]==line)return;
                lines.Remove(line);
                lines.Insert(0,line);
                if(lines.Count>Capacity)lines.RemoveAt(Capacity);
                var plain=Common.Utf8.GetBytes(Common.Json(lines));
                string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    var bytes=ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(tmp,bytes);
                    if(File.Exists(path))File.Replace(tmp,path,null);
                    else File.Move(tmp,path);
                }
                finally {Array.Clear(plain,0,plain.Length);File.Delete(tmp);}
            }
        }
    }
}
