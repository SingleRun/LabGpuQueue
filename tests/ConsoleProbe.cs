// Reads only a test viewer launched in our own isolated queue. The probe
// detaches from its inherited console, attaches to that viewer, then exits.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

class ConsoleProbe
{
    [StructLayout(LayoutKind.Sequential)] struct Coord {public short x,y;}
    [StructLayout(LayoutKind.Sequential)] struct Info
    {
        public Coord size, cursor;
        public short attr, left, top, right, bottom;
        public Coord max;
    }
    [DllImport("kernel32.dll")] static extern bool FreeConsole();
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr attrs,uint create,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetConsoleScreenBufferInfo(SafeFileHandle file,out Info info);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool ReadConsoleOutputCharacter(SafeFileHandle file,StringBuilder text,int count,Coord pos,out int read);

    static int Main(string[] args)
    {
        FreeConsole();
        if(!AttachConsole(int.Parse(args[0]))) return 2;
        try
        {
            using(var file=CreateFile("CONOUT$",0x80000000,3,IntPtr.Zero,3,0,IntPtr.Zero))
            {
                Info i;
                if(file.IsInvalid || !GetConsoleScreenBufferInfo(file,out i)) return 3;
                var text=new StringBuilder();
                text.AppendLine("visible="+IsWindowVisible(GetConsoleWindow()));
                text.AppendLine("title="+Console.Title);
                for(short y=0;y<=Math.Min((int)i.cursor.y,100);y++)
                {
                    int read;
                    StringBuilder buffer=new StringBuilder(i.size.x+1);
                    if(!ReadConsoleOutputCharacter(file,buffer,i.size.x,new Coord{x=0,y=y},out read)) return 4;
                    text.AppendLine(buffer.ToString().TrimEnd());
                }
                File.WriteAllText(args[1],text.ToString(),Encoding.UTF8);
                return 0;
            }
        }
        finally {FreeConsole();}
    }
}
