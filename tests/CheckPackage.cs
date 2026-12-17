using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace LabQueue
{
    // Read the finished archive with the same updater that runs on an installed machine.
    // The temporary pointer and staged version are isolated from all live installations.
    internal static class CheckPackage
    {
        public static int Main(string[] args)
        {
            string project=args[0],archive=args[1];
            var parent=new DirectoryInfo(Path.GetTempPath());
            string nameOfRun="gpuq-package-"+Guid.NewGuid().ToString("N");
            string tmp=Path.GetFullPath(Path.Combine(parent.FullName,nameOfRun));
            Directory.CreateDirectory(tmp);
            try{
                var store=new ReleaseStore(tmp,Path.Combine(tmp,"data"));
                Directory.CreateDirectory(store.VersionsDir);
                File.Copy(Path.Combine(project,"dist","publisher.xml"),Path.Combine(tmp,"publisher.xml"));
                ReleaseStore.Write(store.Pointer,new Versions{service="0.0.0",desktop="0.0.0"});
                string digest,staged;
                var preview=store.Inspect(archive,false,out digest);
                if(preview.version!=BuildVersion.Value || Directory.EnumerateDirectories(store.VersionsDir).Any())
                    throw new InvalidDataException("The preview version or staging state is incorrect.");
                store.Inspect(archive,true,out staged,digest);
                if(staged!=digest || store.VerifyFolder(preview.version).version!=preview.version ||
                    store.Current().service!="0.0.0" || store.Current().desktop!="0.0.0")
                    throw new InvalidDataException("Staging changed the active version or preview.");

                var expected=new[]{"dist/BoardLauncher.exe","dist/QueueHost.exe","install.ps1","Install.cmd",
                    "Uninstall.cmd","Verify.ps1","Verify.cmd","Demo.cmd","MyUsage.cmd","dist/sha256.json","dist/publisher.xml"}
                    .Concat(ReleaseStore.Metadata.Concat(ReleaseStore.Payload).Select(n=>n.EndsWith(".md")?n:"dist/"+n)).ToArray();
                using(var zip=ZipFile.OpenRead(archive)){
                    if(zip.Entries.Count!=expected.Length || expected.Any(n=>zip.GetEntry(n)==null))
                        throw new InvalidDataException("Unexpected release archive contents.");
                    foreach(var name in expected){
                        using(var input=zip.GetEntry(name).Open())
                        using(var memory=new MemoryStream()){
                            input.CopyTo(memory);
                            if(!memory.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(project,name))))
                                throw new InvalidDataException("Release archive differs from build output: "+name);
                        }
                    }
                }
                Console.WriteLine("PASS  actual ZIP v{0}: {1} files, signature, preview, staging and installed payload",preview.version,expected.Length);
                return 0;
            }catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
            finally{
                var run=new DirectoryInfo(tmp);
                if(run.Name==nameOfRun && run.Parent!=null &&
                   String.Equals(run.Parent.FullName.TrimEnd('\\'),parent.FullName.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) &&
                   (run.Attributes&FileAttributes.ReparsePoint)==0)
                    run.Delete(true);
            }
        }
    }
}
