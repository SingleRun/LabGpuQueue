using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
namespace LabQueue
{
    // This executable is compiled only by CodexPush.py. It never accepts a
    // thread ID from the user's profile, nor arbitrary messages on the CLI.
    internal static class CodexTransport
    {
        static int Main(string[] args)
        {
            Console.OutputEncoding=new UTF8Encoding(false);
            string home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(args.Length!=3 || String.IsNullOrEmpty(home) || !PushSpec.ValidTarget(args[0]) ||
                !Common.ValidId(args[1]) || !new[]{"pending","checking","processing"}.Contains(args[2]))return 3;
            var dir=new DirectoryInfo(home);
            if(dir.Name!="home" || !dir.Parent.Name.StartsWith("codex-push-") ||
               !File.Exists(Path.Combine(home,"fixture-"+args[0])) ||
               !File.ReadAllText(Path.Combine(home,"config.toml")).Contains("http://127.0.0.1:"))return 3;
            var packet=new PushPacket{target=args[0],id=args[1],state=args[2],wake=true,
                text="[实验室GPU排队 · "+args[1]+"] 本地验证\n测试 \"引号\"、中文、反斜杠\\、& 和 %PATH%"};
            return CodexDelivery.Send(packet,(state,message,receipt)=>{
                Console.WriteLine(Common.Json(new{state,message,receipt}));
                return new Reply();
            });
        }
    }
}
