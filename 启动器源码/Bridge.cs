using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

class Settings
{
    public string Desktop {get;set;}
    public string VSCode {get;set;}
    public string Cli {get;set;}
    public bool Compat {get;set;}
    public bool Cockpit {get;set;}
    public Settings(){Cockpit=true;}
    static string Config {get{return Path.Combine(Env.Root,".runtime","launcher-settings.json");}}
    public static Settings Load()
    {
        try{return Env.Read<Settings>(Config) ?? new Settings();}catch{return new Settings();}
    }
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Config));
        string temp=Config+"."+Guid.NewGuid().ToString("N");
        File.WriteAllText(temp,new JavaScriptSerializer().Serialize(this));
        try{if(File.Exists(Config)) File.Replace(temp,Config,null); else File.Move(temp,Config);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
class Ready
{
    public int port {get;set;}
    public int worker_pid {get;set;}
    public string node {get;set;}
    public string expected_ipv4 {get;set;}
    public string[] observed {get;set;}
    public string state {get;set;}
    public string last_check {get;set;}
    public string refresh {get;set;}
    public string last_error {get;set;}
}
class Policy {public string expected_ipv4 {get;set;}}
static class Env
{
    public static readonly string Root=Path.GetDirectoryName(typeof(Env).Assembly.Location);
    public static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static readonly string User=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string Cli { get {return ResolveCli(Settings.Load().Cli);} }
    public static string ResolveCli(string configured)
    {
        if(File.Exists(configured))return configured;
        string file=Path.Combine(User,".gemini","bin","agy.exe");
        return File.Exists(file)?file:Find("agy.exe")??"";
    }
    public static string Q(string s){return "\""+s+"\"";}
    public static T Read<T>(string file)
    {
        using(var r=new StreamReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete),Encoding.UTF8))
            return new JavaScriptSerializer().Deserialize<T>(r.ReadToEnd());
    }
    public static string Expected()
    {
        try{return Read<Policy>(Path.Combine(Root,"ipv4-policy.json")).expected_ipv4;}catch{return null;}
    }
    public static string Find(string name)
    {
        foreach(string item in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
            string dir=Environment.ExpandEnvironmentVariables(item.Trim().Trim('"'));
            if(dir.Length<3 || !Path.IsPathRooted(dir))continue;
            string file=Path.Combine(dir,name);
            if(File.Exists(file) && !file.EndsWith(@"\Microsoft\WindowsApps\python.exe",StringComparison.OrdinalIgnoreCase))return file;
        }
        return null;
    }
    public static string Resolve(bool code,string custom)
    {
        if(File.Exists(custom))return custom;
        var options=new List<string>();
        string exe=code?"Code.exe":"Antigravity.exe";
        string cmd=Find(code?"code.cmd":"antigravity.cmd");
        if(cmd!=null)options.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(cmd),"..",exe)));
        foreach(string hive in new[]{"HKEY_CURRENT_USER","HKEY_LOCAL_MACHINE"}){
            try {string file=Registry.GetValue(hive+@"\Software\Microsoft\Windows\CurrentVersion\App Paths\"+exe,"",null) as string;
                if(!String.IsNullOrWhiteSpace(file))options.Add(file.Trim('"'));}catch{}
        }
        foreach(string folder in new[]{Path.Combine(Local,"Programs"),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)}){
            if(!String.IsNullOrWhiteSpace(folder))options.Add(Path.Combine(folder,code?"Microsoft VS Code":"antigravity",exe));
        }
        options.Add(Find(exe));
        if(!options.Any(x=>File.Exists(x))){
            foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine}){
                foreach(string section in new[]{@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"}){
                    try{
                        using(var key=hive.OpenSubKey(section)){
                            if(key==null)continue;
                            foreach(string id in key.GetSubKeyNames())using(var app=key.OpenSubKey(id)){
                                if(app==null)continue;
                                string title=Convert.ToString(app.GetValue("DisplayName"));
                                if(title.IndexOf(code?"Visual Studio Code":"Antigravity",StringComparison.OrdinalIgnoreCase)<0)continue;
                                string folder=Convert.ToString(app.GetValue("InstallLocation")).Trim('"');
                                if(!String.IsNullOrEmpty(folder))options.Add(Path.Combine(folder,exe));
                                string icon=Convert.ToString(app.GetValue("DisplayIcon")).Split(',')[0].Trim('"');
                                if(icon.Length>0)options.Add(icon);
                            }
                        }
                    }catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
                }
            }
        }
        return options.FirstOrDefault(x=>File.Exists(x) && String.Equals(Path.GetFileName(x),exe,StringComparison.OrdinalIgnoreCase))??"";
    }
    public static string VersionOf(string exe)
    {
        try{return FileVersionInfo.GetVersionInfo(exe).FileVersion??"";}catch{return "";}
    }
    public static bool Higher(string a,string b)
    {
        Version left,right;
        return Version.TryParse(a,out left)&&Version.TryParse(b,out right)&&left>right;
    }
    public static string UpdateHint(string installed)
    {
        try{
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Antigravity","logs","main.log");
            if(!File.Exists(path)||File.GetLastWriteTimeUtc(path)<DateTime.UtcNow.AddHours(-3))return "";
            using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                stream.Seek(Math.Max(0,stream.Length-65536),SeekOrigin.Begin);
                using(var reader=new StreamReader(stream)){
                    var found=System.Text.RegularExpressions.Regex.Matches(reader.ReadToEnd(),
                        @"\[AutoUpdater\] (?:Update available: |Update downloaded: |Up to date \()(\d+\.\d+\.\d+)");
                    if(found.Count==0)return "";
                    string next=found[found.Count-1].Groups[1].Value;
                    return Higher(next,installed)?"\n\n官方更新 "+next+" 尚未安装。此时重启仍将使用 "+installed+"。建议先在应用里完成更新。":"";
                }
            }
        }catch{return "";}
    }
    public static string Python()
    {
        string embedded=Path.Combine(Root,"runtime","python.exe");
        if(File.Exists(embedded))return embedded;
        string installed=Find("python.exe");
        if(installed!=null)return installed;
        string py=Find("py.exe");
        if(py==null)return null;
        var start=Hidden(py,"-3 -I -c \"import sys;print(sys.executable)\"");
        start.RedirectStandardOutput=true;
        start.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        start.StandardOutputEncoding=Encoding.UTF8;
        using(var p=Process.Start(start)){
            if(!p.WaitForExit(5000))return null;
            string resolved=p.StandardOutput.ReadToEnd().Trim();
            return File.Exists(resolved)?resolved:null;
        }
    }
    public static ProcessStartInfo Hidden(string exe,string args)
    {
        return new ProcessStartInfo(exe,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Root};
    }
    public static ProcessStartInfo PythonStart(string args)
    {
        string python=Python();
        if(python==null)throw new Exception("找不到 Python。请先安装 Windows Python 3.12，并加入 PATH。");
        var info=Hidden(python,(Path.GetFileName(python).ToLowerInvariant()=="py.exe"?"-3 ":"")+"-B -u "+args);
        info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        info.EnvironmentVariables["PYTHONUTF8"]="1";
        return info;
    }
    public static string AppName(bool code){return code?"Code":"Antigravity";}
    public static bool IsMain(string cmd)
    {
        return cmd!=null && cmd.IndexOf("--type=",StringComparison.OrdinalIgnoreCase)<0 &&
            cmd.IndexOf("sidecar_sdk",StringComparison.OrdinalIgnoreCase)<0 &&
            cmd.IndexOf("cli.js",StringComparison.OrdinalIgnoreCase)<0 &&
            cmd.IndexOf("selected-node.cjs",StringComparison.OrdinalIgnoreCase)<0;
    }
    public static Process Matching(bool code,string file,string marker,out bool verified)
    {
        bool updated;
        return Matching(code,file,marker,null,out verified,out updated);
    }
    public static Process Matching(bool code,string file,string marker,string proxy,out bool verified,out bool updated)
    {
        updated=false;
        verified=false;
        string name=AppName(code);
        var apps=Process.GetProcessesByName(name);
        if(apps.Length==0)return null;
        try {
            using(var query=new ManagementObjectSearcher("SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name='"+name+".exe'"))
            using(var result=query.Get()){
                foreach(ManagementObject item in result){
                    string cmd=item["CommandLine"] as string;
                    if(!IsMain(cmd))continue;
                    string path=item["ExecutablePath"] as string;
                    if(file!=null&&!String.Equals(path,file,StringComparison.OrdinalIgnoreCase))continue;
                    try{
                        var p=Process.GetProcessById(Convert.ToInt32(item["ProcessId"]));
                        if(p.SessionId!=Process.GetCurrentProcess().SessionId){p.Dispose();continue;}
                        // Keep a live handle so an updater-created process retains its exit code.
                        if(p.Handle==IntPtr.Zero||p.HasExited){p.Dispose();continue;}
                        var flags=cmd.Split(' ','\t').Select(part=>part.Trim('"')).ToArray();
                        updated=flags.Contains("--updated");
                        verified=marker!=null && flags.Contains(marker) &&
                            (proxy==null||flags.Where(t=>t.StartsWith("--proxy-server=",StringComparison.OrdinalIgnoreCase))
                                .SequenceEqual(new[]{"--proxy-server="+proxy}));
                        return p;
                    }catch(ArgumentException){}
                }
            }
        }finally{foreach(var p in apps)p.Dispose();}
        return null;
    }
}
sealed class Bridge
{
    public readonly string Dir=Path.Combine(Env.Root,".runtime","launch-"+Guid.NewGuid().ToString("N"));
    public readonly string Key=Guid.NewGuid().ToString("N");
    Process worker;
    readonly object logLock=new object();
    string last="";
    public bool Alive {get{return worker!=null && !worker.HasExited;}}
    public string Last {get{lock(logLock)return last;}}
    public string Diagnostic()
    {
        string value=Last;
        if(value.IndexOf("STOPPED:",StringComparison.OrdinalIgnoreCase)>=0)
            value=value.Substring(value.IndexOf("STOPPED:",StringComparison.OrdinalIgnoreCase)+8).Trim();
        if(String.IsNullOrEmpty(value))return "代理未返回错误详情";
        if(value.Contains("://")||value.Contains("@")||value.Contains("token")||value.Contains("uuid")||value.Contains("password"))
            return Explain(value);
        return value.Length>220?value.Substring(0,220):value;
    }
    public int Port {get;private set;}
    public string Proxy {get{return "http://127.0.0.1:"+Port;}}
    public string Marker {get{return "--ag-launch-id="+Key;}}
    public void Inject(ProcessStartInfo info)
    {
        foreach(string name in new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY"})info.EnvironmentVariables[name]=Proxy;
        info.EnvironmentVariables["NO_PROXY"]="localhost,127.0.0.1,::1";
        info.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");
        info.EnvironmentVariables.Remove("VSCODE_DEV");
    }
    void Append(object sender,DataReceivedEventArgs line)
    {
        if(String.IsNullOrWhiteSpace(line.Data))return;
        lock(logLock){
            last=line.Data;
            try{File.AppendAllText(Path.Combine(Dir,"worker.log"),line.Data+Environment.NewLine,Encoding.UTF8);}catch(IOException){}
        }
    }
    [DllImport("iphlpapi.dll")]static extern uint GetExtendedTcpTable(IntPtr table,ref int size,bool order,int family,int kind,uint reserved);
    static bool OwnsPort(int pid,int port)
    {
        int size=0;
        GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,3,0);
        if(size<4)return false;
        IntPtr data=Marshal.AllocHGlobal(size);
        try{
            if(GetExtendedTcpTable(data,ref size,false,2,3,0)!=0)return false;
            int count=Marshal.ReadInt32(data);
            for(int i=0;i<count;i++){
                int at=4+24*i;
                if(Marshal.ReadInt32(data,at+4)==0x0100007f && Marshal.ReadInt32(data,at+20)==pid &&
                   Marshal.ReadByte(data,at+8)*256+Marshal.ReadByte(data,at+9)==port)return true;
            }
            return false;
        }finally{Marshal.FreeHGlobal(data);}
    }
    public Ready Status()
    {
        if(!Alive)return null;
        try {
            var status=Env.Read<Ready>(Path.Combine(Dir,"ready.json"));
            if(status==null || status.worker_pid!=worker.Id || status.port<1 || status.port>65535 ||
               (Port!=0 && Port!=status.port) || !OwnsPort(worker.Id,status.port))return null;
            if(status.state!="active")return status;
            DateTimeOffset checkedAt;
            if(!String.IsNullOrEmpty(status.last_check)&&(!DateTimeOffset.TryParse(status.last_check,out checkedAt)||
                (DateTimeOffset.UtcNow-checkedAt).TotalSeconds>=150)){
                status.state="paused";status.last_error="Verification expired";return status;
            }
            IPAddress ip;
            if(!IPAddress.TryParse(status.expected_ipv4,out ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork ||
               status.expected_ipv4!=Env.Expected()||status.observed==null||status.observed.Length<2||
               status.observed.Any(v=>v!=status.expected_ipv4))return null;
            return status;
        }catch(IOException){return null;}catch(ArgumentException){return null;}catch(InvalidOperationException){return null;}
    }
    public Ready Refresh(CancellationToken cancel)
    {
        var id=Guid.NewGuid().ToString("N");
        string file=Path.Combine(Dir,"refresh"),tmp=file+".tmp";
        File.WriteAllText(tmp,id,Encoding.ASCII);
        File.Delete(file);
        File.Move(tmp,file);
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed.TotalSeconds<90){
            cancel.ThrowIfCancellationRequested();
            if(!Alive)throw new Exception(Explain(Last));
            Ready r=Status();
            if(r!=null&&r.refresh==id)return r;
            Thread.Sleep(250);
        }
        throw new Exception("代理复检超时。请确认代理客户端在线，并使用完整的新版安装包。");
    }
    public Ready Start(string code,CancellationToken cancel)
    {
        string py=Path.Combine(Env.Root,"ipv4_worker.py");
        if(!File.Exists(py))throw new Exception("请把启动器放到原辅助文件夹，与 ipv4_worker.py 放在一起。");
        Directory.CreateDirectory(Dir);
        string args=Env.Q(py)+" --ready-file "+Env.Q(Path.Combine(Dir,"ready.json"))+
            " --stop-file "+Env.Q(Path.Combine(Dir,"stop"))+" --parent-pid "+Process.GetCurrentProcess().Id+" --listen-port 0";
        if(!String.IsNullOrEmpty(code)){
            string cmd=Path.Combine(Path.GetDirectoryName(code),"bin","code.cmd");
            if(File.Exists(cmd))args+=" --code-cmd "+Env.Q(cmd);
        }
        var info=Env.PythonStart(args);
        info.RedirectStandardOutput=info.RedirectStandardError=true;
        info.StandardOutputEncoding=info.StandardErrorEncoding=Encoding.UTF8;
        worker=new Process{StartInfo=info};
        worker.OutputDataReceived+=Append;worker.ErrorDataReceived+=Append;
        worker.Start();worker.BeginOutputReadLine();worker.BeginErrorReadLine();
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed.TotalSeconds<180){
            cancel.ThrowIfCancellationRequested();
            if(!Alive){
                worker.WaitForExit();
                throw new Exception(Explain(Last));
            }
            var r=Status();
            if(r!=null&&r.state=="active"){ Port=r.port;return r; }
            Thread.Sleep(300);
        }
        throw new Exception("线路核验超过 3 分钟。请检查本地代理和出口确认窗口，再重试。");
    }
    public static string Explain(string reason)
    {
        string s=(reason??"").ToLowerInvariant();
        if(s.Contains("no enabled local"))return "没有检测到本地代理。请在代理客户端开启系统代理，再点检查连接。";
        if(s.Contains("unsupported local"))return "未识别本地代理地址。请让客户端在本机提供 HTTP 或 SOCKS5 系统代理。";
        if(s.Contains("local proxy is not listening"))return "系统代理端口没有响应。请检查代理客户端是否正在运行。";
        if(s.Contains("local proxy settings changed")||s.Contains("local proxy process changed"))return "代理已变化。请确认网络正常后重新检查或重启。";
        if(s.Contains("unexpected address")||s.Contains("exit verification failed")||s.Contains("exit service"))return "出口不一致或发生变化，已暂停转发。请核对当前代理出口。";
        if(s.Contains("socks5")||s.Contains("refused connect"))return "本地代理拒绝连接。请确认客户端的代理协议和连接状态。";
        if(s.Contains("ipv4 check failed"))return "未能访问出口检查服务。请检查当前代理线路。";
        if(s.Contains("no healthy ipv4"))return "未找到可用的 Google IPv4 地址，TLS 连接检查未通过。";
        if(s.Contains("first setup"))return "首次使用，请在 Clash 手选美国或日本节点，再核对并确认出口。";
        if(s.Contains("declined")||s.Contains("not accepted"))return "已取消变更出口，保留原有设置。";
        if(s.Contains("node.js")||s.Contains("node runtime"))return "需要 Node.js 或 VS Code。请在设置中选择 Code.exe。";
        if(s.Contains("three app sessions"))return "三个代理端口均在使用中。请先退出多余的旧版辅助窗口。";
        if(s.Contains("slot")||s.Contains("listener")||s.Contains("ag-pin"))return "专用端口不可用。请检查 Clash 订阅扩展或退出其他辅助会话。";
        if(s.Contains("tun off"))return "请使用 Clash 系统代理模式并关闭 TUN。";
        if(s.Contains("controller")||s.Contains("pipe")||s.Contains("clash-verge"))return "无法连接 Clash 内核。请确认 Clash Verge 正在运行。";
        if(s.Contains("dns")||s.Contains("ssl"))return "代理 DNS 或 TLS 校验中断。请检查所选线路后重试。";
        if(s.Contains("no healthy")||s.Contains("no candidate"))return "没有找到可用的美国或日本节点。请检查订阅与节点名称。";
        if(s.Contains("us or jp")||s.Contains("approved ipv4"))return "暂时没有通过指定出口和 Google TLS 校验的美日线路。";
        return "本地代理未就绪。请打开诊断查看本次记录。";
    }
    public void Stop()
    {
        if(!Directory.Exists(Dir))return;
        try{File.WriteAllText(Path.Combine(Dir,"stop"),"stop");}catch(IOException){}catch(UnauthorizedAccessException){}
        if(worker!=null){
            try{
                if(!worker.WaitForExit(35000)){worker.Kill();worker.WaitForExit();}
                worker.WaitForExit();
            }catch(InvalidOperationException){}finally{worker.Dispose();worker=null;}
        }
        string log=Path.Combine(Dir,"worker.log");
        if(File.Exists(log))File.Copy(log,Path.Combine(Env.Root,"ipv4-last-start.log"),true);
        foreach(string file in new[]{"ready.json","stop","worker.log","refresh","refresh.tmp"})File.Delete(Path.Combine(Dir,file));
        if(!Directory.EnumerateFileSystemEntries(Dir).Any())Directory.Delete(Dir);
    }
    public string SyncCockpit()
    {
        string cfg=Path.Combine(Env.User,".cockpit_tools","config.json"), sync=Path.Combine(Env.Root,"sync_cockpit_config.py");
        if(!File.Exists(cfg)||!File.Exists(sync))return "";
        if(Process.GetProcessesByName("cockpit-tools").Length>0)return "Cockpit 正在运行，退出后可在设置中同步端口。";
        var info=Env.PythonStart(Env.Q(sync)+" "+Env.Q(cfg)+" "+Port+" write");
        using(var p=Process.Start(info)){
            if(!p.WaitForExit(8000)||p.ExitCode!=0)return "Cockpit 端口同步失败，请检查配置文件。";
        }
        return "";
    }
}
