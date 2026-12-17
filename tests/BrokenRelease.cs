using System;
using System.IO;

// Deliberately fail startup in a private demo queue after modifying its saved state.
internal static class BrokenRelease
{
    static int Main(string[] args)
    {
        string id=Environment.GetEnvironmentVariable("GPUQ_TEST_ID");
        if(args.Length!=2 || args[0]!="--demo" || args[1]!="__host" ||
            !System.Text.RegularExpressions.Regex.IsMatch(id??"",@"\A[a-f0-9]{16}\z"))return 2;
        string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LabGpuQueue","test-"+id,"preview");
        File.WriteAllText(Path.Combine(root,"queue.json"),"broken");
        File.WriteAllText(Path.Combine(root,"bad-start.marker"),"tried");
        return 99;
    }
}
