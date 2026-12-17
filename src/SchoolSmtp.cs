using System;
using System.Globalization;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;

namespace LabQueue
{
    internal sealed class MailFailure : Exception
    {
        internal readonly bool Retry;
        internal MailFailure(string message,bool retry=false):base(message){Retry=retry;}
    }

    // One campus submission endpoint. Never negotiate plaintext or forward credentials to a caller-supplied host.
    internal static class SchoolSmtp
    {
        internal const string Server="smtp.bjut.edu.cn";
        internal const int Port=465;
        static string Encoded(string value){return Convert.ToBase64String(Common.Utf8.GetBytes(value));}
        static string Header(string value){return "=?UTF-8?B?"+Encoded(value)+"?=";}
        static string ReadLine(Stream channel)
        {
            var line=new StringBuilder();
            for(int n=0;n<2048;n++){
                int b=channel.ReadByte();
                if(b<0)throw new EndOfStreamException();
                if(b=='\n')return line.ToString().TrimEnd('\r');
                line.Append((char)b);
            }
            throw new MailFailure("发件服务器响应异常。");
        }
        static string Expect(Stream channel,int expected,string command=null)
        {
            if(command!=null){
                byte[] bytes=Encoding.ASCII.GetBytes(command+"\r\n");
                channel.Write(bytes,0,bytes.Length);
                channel.Flush();
            }
            var result=new StringBuilder();
            for(int i=0;i<64;i++){
                string line=ReadLine(channel);
                int code;
                if(line.Length<3 || !Int32.TryParse(line.Substring(0,3),out code))
                    throw new MailFailure("发件服务器响应异常。");
                if(code!=expected && !(expected==250 && code==251)){
                    if(code==535 || code==534 || code==530)throw new MailFailure("学校邮箱认证失败，请检查地址和客户端专用密码。");
                    throw new MailFailure("邮件服务器返回 SMTP "+code+"。",code>=400 && code<500);
                }
                if(line.Length>4)result.AppendLine(line.Substring(4));
                if(line.Length==3 || line[3]==' ')return result.ToString();
                if(line[3]!='-')break;
            }
            throw new MailFailure("发件服务器响应异常。");
        }
        internal static void Exchange(Stream channel,Letter letter)
        {
            if(!MailCenter.Valid(letter.From) || !MailCenter.Valid(letter.To))throw new MailFailure("邮件地址格式无效。");
            Expect(channel,220);
            var caps=Expect(channel,250,"EHLO [127.0.0.1]");
            if(!System.Text.RegularExpressions.Regex.IsMatch(caps,@"(?im)^AUTH[ =][^\r\n]*\bLOGIN\b"))
                throw new MailFailure("学校邮箱未提供 LOGIN 认证。");
            Expect(channel,334,"AUTH LOGIN");
            Expect(channel,334,Encoded(letter.From));
            Expect(channel,235,Encoded(letter.Password));
            Expect(channel,250,"MAIL FROM:<"+letter.From+">");
            Expect(channel,250,"RCPT TO:<"+letter.To+">");
            Expect(channel,354,"DATA");
            var body=Convert.ToBase64String(Common.Utf8.GetBytes(letter.Body),Base64FormattingOptions.InsertLineBreaks);
            string data="From: "+Header(Common.ProductName)+" <"+letter.From+">\r\nTo: <"+letter.To+">\r\n"+
                "Date: "+DateTime.UtcNow.ToString("ddd, dd MMM yyyy HH:mm:ss +0000",CultureInfo.InvariantCulture)+"\r\n"+
                "Message-ID: <"+Guid.NewGuid().ToString("N")+"@"+letter.From.Split('@')[1]+">\r\n"+
                "Subject: "+Header(letter.Subject)+"\r\nMIME-Version: 1.0\r\n"+
                "Content-Type: text/plain; charset=UTF-8\r\nContent-Transfer-Encoding: base64\r\n\r\n"+body+"\r\n.";
            Expect(channel,250,data);
            // The DATA acknowledgement commits the message. A dropped QUIT must not cause a resend.
            try{Expect(channel,221,"QUIT");}catch{}
        }
        internal static void Send(Letter letter)
        {
            if(letter.Simulated)return;
            SendConnected(letter,client=>client.Connect(Server,Port));
        }
        internal static void SendConnected(Letter letter,Action<TcpClient> connect)
        {
            using(var client=new TcpClient())
            using(var timeout=new Timer(_=>{try{client.Close();}catch{}},null,20000,Timeout.Infinite)){
                client.ReceiveTimeout=8000;client.SendTimeout=8000;
                connect(client);
                using(var tls=new SslStream(client.GetStream(),false)){
                    tls.ReadTimeout=8000;tls.WriteTimeout=8000;
                    tls.AuthenticateAsClient(Server,null,SslProtocols.Tls12,true);
                    Exchange(tls,letter);
                }
            }
        }
    }
}
