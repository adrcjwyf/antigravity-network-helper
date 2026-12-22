using System;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Threading;
using Forms=System.Windows.Forms;
using Drawing=System.Drawing;
using IOPath=System.IO.Path;
using Microsoft.Win32;

[assembly: AssemblyTitle("Antigravity 启动器")]
[assembly: AssemblyVersion("2.1.2.0")]
[assembly: AssemblyFileVersion("2.1.2.0")]
class Client
{
    public bool Code;
    public string Id {get{return Code?"VSCode":"Desktop";}}
    public string Label {get{return Code?"VS Code":"Antigravity";}}
    public string FileName {get{return Env.AppName(Code)+".exe";}}
    public string Path, RunningPath, RunningVersion="", HighestVersion="", LastUpdate="";
    public void RecordVersion(string version){
        RunningVersion=version;
        if(String.IsNullOrEmpty(HighestVersion)||Env.Higher(version,HighestVersion))HighestVersion=version;
    }
    public bool NeedsProxy {get{return Running&&(!Attached||Disconnected);}}
    public Process App;
    public DateTime Until;
    public bool Attached, Disconnected, FromOwned;
    // This retained handle proves succession, not proxy inheritance.
    public Process UpdateProcess;
    public bool Managed {get{return Running&&(Attached||Object.ReferenceEquals(App,UpdateProcess));}}
    public bool HasWindow {get{
        if(!Running)return false;
        try{App.Refresh();return App.MainWindowHandle!=IntPtr.Zero;}catch(InvalidOperationException){return false;}
    }}
    public string LastFile {get{return IOPath.Combine(Env.Root,".runtime","last-"+Id+".txt");}}
    public void Remember(string marker){
        try{File.WriteAllLines(LastFile,new[]{marker,App.Id.ToString(),App.StartTime.ToUniversalTime().Ticks.ToString(),RunningPath});}catch{}
    }
    public Process LostSession(){
        try{
            var record=File.ReadAllLines(LastFile);
            if(record.Length!=4||!Regex.IsMatch(record[0],@"^--ag-launch-id=[a-f0-9]{32}$")||
                !String.Equals(record[3],Path,StringComparison.OrdinalIgnoreCase))return null;
            bool verified=false;
            var p=Env.Matching(Code,Path,record[0],out verified);
            if(p==null)return null;
            if(verified&&p.Id.ToString()==record[1]&&p.StartTime.ToUniversalTime().Ticks.ToString()==record[2])return p;
            p.Dispose();
        }catch{}
        return null;
    }
    public int Exit;
    public bool Running {get{return App!=null&&!App.HasExited;}}
    public bool Waiting {get{return Until!=DateTime.MinValue;}}
    public void Clear(){if(App!=null)App.Dispose();App=UpdateProcess=null;Until=DateTime.MinValue;Attached=Disconnected=FromOwned=false;}
}

class Launcher
{
    internal readonly Window Win;
    readonly Client desktop=new Client(), code=new Client{Code=true};
    readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
    readonly List<string> history=new List<string>();
    readonly List<EventWaitHandle> signals=new List<EventWaitHandle>();
    static readonly string[] verbs={"Home","Desktop","VSCode","Models"};
    static readonly string scope=@"Local\AntigravityBridge."+BitConverter.ToString(
        System.Security.Cryptography.SHA256.Create().ComputeHash(Encoding.UTF8.GetBytes(Env.Root.ToUpperInvariant())),0,12);
    Settings settings=Settings.Load();
    Forms.NotifyIcon tray;
    Bridge bridge;
    Ready ready;
    CancellationTokenSource cancel;
    DateTime idleEnd;
    bool busy, watching, quitting, diagnostics, syncNeeded, exitRequested;
    Action action;
    int page;
    const int GraceSeconds=90;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int how);

    [STAThread] public static void Main(string[] args)
    {
        var verb=verbs.FirstOrDefault(v=>args.Length>0 && String.Equals(args[0],v,StringComparison.OrdinalIgnoreCase))??"Home";
        bool first;
        using(var singleton=new Mutex(true,scope,out first)){
            if(!first){
                for(int n=0;n<20;n++){
                    try{using(var sig=EventWaitHandle.OpenExisting(scope+"."+verb)){sig.Set();return;}}
                    catch(WaitHandleCannotBeOpenedException){Thread.Sleep(100);}
                }
                MessageBox.Show("启动器正在退出，请稍后再试。");return;
            }
            try{
                var app=new Application();
                System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
                var view=new Launcher();
                app.DispatcherUnhandledException+=(s,e)=>{e.Handled=true;view.Fail(e.Exception);};
                view.Open(verb);
                app.Run(view.Win);
            }catch(Exception ex){MessageBox.Show(ex.GetBaseException().Message,"Antigravity 启动器");}
            finally{singleton.ReleaseMutex();}
        }
    }
    T Get<T>(string name) where T:class {return (T)Win.FindName(name);}
    Button Btn(string name){return Get<Button>(name);}
    TextBlock Txt(string name){return Get<TextBlock>(name);}
    public Launcher()
    {
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
            Win=(Window)XamlReader.Load(stream);
        var logo=Artwork.Logo(128);
        Win.Icon=logo; Get<Image>("Brand").Source=logo;
        Artwork.Paint(Get<Canvas>("Sky"),false);
        ReloadPaths();
        foreach(var c in new[]{desktop,code}){
            Client client=c;
            Btn(c.Id).Click+=(s,e)=>Run(client,false);
            Btn("Restart"+c.Id).Click+=(s,e)=>Run(client,true);
            Btn("Force"+c.Id).Click+=(s,e)=>StartRun(client,true,true);
            Btn("Pick"+c.Id).Click+=(s,e)=>Pick(client.Id,client.FileName);
            Btn("Locate"+c.Id).Click+=(s,e)=>Locate(client.Id);
        }
        Btn("PickCLI").Click+=(s,e)=>Pick("CLI","agy.exe");
        Btn("LocateCLI").Click+=(s,e)=>Locate("CLI");
        Btn("Check").Click+=(s,e)=>{if(cancel!=null)cancel.Cancel();else Run(null,false);};
        Btn("Action").Click+=(s,e)=>{if(action!=null)action();else Panel(true);};
        Btn("Prefs").Click+=(s,e)=>Panel(false);
        Btn("Diagnostics").Click+=(s,e)=>Panel(true);
        Btn("Back").Click+=(s,e)=>Home();
        Btn("Save").Click+=(s,e)=>Save();
        Btn("Reset").Click+=(s,e)=>{if(diagnostics)Panel(true);else FillPaths(true);};
        Btn("Stay").Click+=(s,e)=>DismissClose();
        Btn("HideTray").Click+=(s,e)=>{DismissClose();tray.Visible=true;Win.Hide();};
        Btn("ExitAll").Click+=(s,e)=>ExitTogether();
        Win.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape){DismissClose();Home();}};
        Draw();
    }
    void Open(string verb)
    {
        tray=new Forms.NotifyIcon {Icon=Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),Text="Antigravity 启动器"};
        tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)Win.Dispatcher.BeginInvoke(new Action(Show));};
        tray.ContextMenuStrip=new Forms.ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add("打开启动器",null,(s,e)=>Show());
        tray.ContextMenuStrip.Items.Add("退出…",null,(s,e)=>{Show();Win.Close();});
        Win.Closing+=(s,e)=>{
            if(quitting)return;
            e.Cancel=true;
            if(exitRequested)return;
            if(busy||desktop.Running||code.Running||desktop.Waiting||code.Waiting){
                ConfirmClose();return;
            }
            if(watching){ConfirmClose();return;}
            Quit();
        };
        Win.Closed+=(s,e)=>{tray.Visible=false;tray.Dispose();foreach(var evt in signals)evt.Dispose();};
        foreach(var op in verbs)signals.Add(new EventWaitHandle(false,EventResetMode.AutoReset,scope+"."+op));
        timer.Tick+=(s,e)=>{
            for(int i=0;i<signals.Count;i++)if(signals[i].WaitOne(0)){Dispatch(verbs[i]);break;}
            Watch();
        };
        Win.ContentRendered+=(s,e)=>{if(!timer.IsEnabled){timer.Start();Dispatch(verb);}};
    }
    void DismissClose(){Get<Grid>("ClosePage").Visibility=Visibility.Collapsed;}
    void ConfirmClose()
    {
        var names=String.Join(" 和 ",new[]{desktop,code}.Where(x=>x.Managed).Select(x=>x.Label));
        bool active=names.Length>0;
        Txt("CloseHint").Text=active?
            "强制退出将同时关闭本次启动的 "+names+" 和代理，未保存的内容可能丢失。挂到托盘可继续运行。":
            "强制退出将取消本次操作，并关闭由启动器打开的应用。未保存的内容可能丢失。挂到托盘可继续运行。";
        Btn("ExitAll").Content="一并强制退出";
        Get<Grid>("ClosePage").Visibility=Visibility.Visible;
        Btn("HideTray").Focus();
    }
    async void ExitTogether()
    {
        if(exitRequested||quitting)return;
        string targets=String.Join(" 和 ",new[]{desktop,code}.Where(x=>x.Managed).Select(x=>x.Label));
        string warning=targets.Length>0?"将强制结束 "+targets+"、代理和启动器。未保存的内容会丢失。":"将取消本次操作并退出代理和启动器。";
        if(new[]{desktop,code}.Any(x=>x.Running&&!x.Managed))warning+="\n不会关闭无法确认归属的进程。";
        if(MessageBox.Show(Win,warning+"\n\n确定强制退出吗？","确认强制退出",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        DismissClose();exitRequested=true;
        if(cancel!=null)cancel.Cancel();
        try{
            while(busy||watching)await Task.Delay(100);
            busy=true;Draw();Home();
            foreach(var client in new[]{desktop,code}){
                if(!client.Running)continue;
                if(!client.Managed){Log(client.Label+" 未确认归属，退出时保留该进程。");continue;}
                if(!await ForceOwned(client)){
                    Notice("退出尚未完成","应用未退出。已保留代理，请检查应用窗口后重试。",true);return;
                }
            }
            Quit();
        }catch(Exception ex){Fail(ex);}
        finally{exitRequested=false;busy=false;Draw();}
    }
    static async Task<bool> ForceOwned(Client client)
    {
        if(!client.Running)return true;
        if(!client.Managed)return false;
        // Only terminate the tracked main process by its retained handle.
        var owned=client.App;
        try{if(!owned.HasExited)owned.Kill();}catch(InvalidOperationException){if(!owned.HasExited)throw;}
        if(!await Task.Run(()=>owned.WaitForExit(6000)))return false;
        client.Clear();return true;
    }
    async void Quit()
    {
        if(quitting)return;
        quitting=true;timer.Stop();Win.Hide();
        await Stop();
        await Win.Dispatcher.InvokeAsync(Win.Close);
    }
    void Show()
    {
        if(quitting)return;
        Win.Show();Win.WindowState=WindowState.Normal;Win.Activate();
        if(tray!=null)tray.Visible=false;
    }
    void Dispatch(string verb)
    {
        Show();Home();
        if(verb!="Home")Run(verb=="VSCode"?code:verb=="Desktop"?desktop:null,false);
    }
    void ReloadPaths()
    {
        desktop.Path=Env.Resolve(false,settings.Desktop);code.Path=Env.Resolve(true,settings.VSCode);
        foreach(var c in new[]{desktop,code}){
            var icon=Get<Image>(c.Id+"Icon");
            icon.Source=Win.Icon;
            try{
                if(File.Exists(c.Path))using(var appIcon=Drawing.Icon.ExtractAssociatedIcon(c.Path)){
                    icon.Source=System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                }
            }catch{}
        }
    }
    void Log(string line)
    {
        string msg=DateTime.Now.ToString("HH:mm:ss")+"  "+line;
        history.Add(msg);if(history.Count>48)history.RemoveAt(0);
        try{
            string dir=IOPath.Combine(Env.Root,".runtime"); Directory.CreateDirectory(dir);
            string f=IOPath.Combine(dir,"launcher.log");
            if(File.Exists(f)&&new FileInfo(f).Length>65536)File.WriteAllText(f,"");
            File.AppendAllText(f,DateTime.Now.ToString("yyyy-MM-dd ")+msg+Environment.NewLine,Encoding.UTF8);
        }catch{}
    }
    void Notice(string title,string detail,bool bad=false,string link="查看详情",Action onClick=null)
    {
        Txt("Mark").Text=bad?"\uE7BA":"\uE946";
        Txt("Mark").Foreground=Artwork.Ink(bad?"#BF572E":"#395EC2");
        Txt("Notice").Text=title;Txt("Detail").Text=detail;Txt("Detail").ToolTip=detail;
        Btn("Action").Content=link;action=onClick;
        Log(title+"   "+detail);
        if(bad&&!Win.IsVisible&&tray!=null)Show();
    }
    void Fail(Exception ex)
    {
        string message=ex.GetBaseException().Message;
        Notice("操作未完成",message,true);
        Draw();
    }
    void Draw()
    {
        bool ok=ready!=null&&ready.state=="active";
        bool detached=desktop.NeedsProxy||code.NeedsProxy;
        string goal=Env.Expected();
        Txt("State").Text=cancel!=null?"正在核验连接":ok?(detached?"代理可用 · 应用待接入":"代理可用 · 出口已核验"):ready!=null?"连接暂停 · 正在复检":String.IsNullOrWhiteSpace(goal)?"尚未核验":"目标 IPv4 · 待核验";
        Txt("Address").Text=ok?ready.expected_ipv4:(String.IsNullOrWhiteSpace(goal)?"首次启动需确认出口":goal);
        string node=ok?ready.node:null;
        string line=String.IsNullOrWhiteSpace(node)?"仅 IPv4":node.Split('.')[0].ToUpperInvariant();
        Txt("Route").Text=ok?line+"    ·    本地端口 "+ready.port:"仅 IPv4";
        Get<System.Windows.Shapes.Ellipse>("Dot").Fill=Artwork.Ink(cancel!=null?"#97BDFF":ok?(detached?"#FFBE73":"#68EAC6"):ready!=null?"#FFBE73":"#97BDFF");
        Txt("CheckLabel").Text=cancel!=null?"取消核验":"检查连接";
        Btn("Check").IsEnabled=cancel!=null||!busy;
        Btn("Prefs").IsEnabled=!busy;
        foreach(var c in new[]{desktop,code}){
            bool live=c.Running,waiting=c.Waiting,hidden=live&&!c.HasWindow;
            string v=live&&!String.IsNullOrEmpty(c.RunningVersion)?c.RunningVersion:Env.VersionOf(c.Path);
            Txt(c.Id+"Info").Text=live?((v==""?"":v+"  ·  ")+(hidden?(c.NeedsProxy?"后台 · 待接入":"后台运行"):c.Disconnected?"代理已断开":c.Attached?"运行中":"待接入")):waiting?"保留端口 · "+Math.Max(0,(int)Math.Ceiling((c.Until-DateTime.UtcNow).TotalSeconds))+" 秒":
                !File.Exists(c.Path)?"请选择程序位置":(c.Code?"编辑器插件":"独立客户端")+(v==""?"":"  ·  "+v);
            Btn(c.Id).Content=live?(hidden?(c.Code||!c.Managed?"后台详情":"恢复窗口"):"回到窗口"):waiting?"重新打开":!File.Exists(c.Path)?"选择位置":c.Code?"启动 VS Code":"启动独立版";
            Btn(c.Id).IsEnabled=!busy;
            Btn("Restart"+c.Id).Content=c.NeedsProxy?"重连":"重启";
            Btn("Restart"+c.Id).IsEnabled=!busy&&(live||waiting||c.Exit!=0);
            Btn("Force"+c.Id).IsEnabled=!busy&&File.Exists(c.Path)&&!(live&&!c.Managed);
        }
    }
    void Home(){page++;Get<FrameworkElement>("Overlay").Visibility=Visibility.Collapsed;}
    void FillPaths(bool reset){
        Get<TextBox>("CLIPath").Text=Env.ResolveCli(reset?null:settings.Cli);
        foreach(var c in new[]{desktop,code})Get<TextBox>(c.Id+"Path").Text=reset?Env.Resolve(c.Code,null):c.Path;
    }
    void Pick(string id,string filename){
        var dialog=new OpenFileDialog{Title="选择 "+filename,Filter=filename+"|"+filename,CheckFileExists=true};
        if(dialog.ShowDialog(Win)==true && String.Equals(IOPath.GetFileName(dialog.FileName),filename,StringComparison.OrdinalIgnoreCase)){
            Get<TextBox>(id+"Path").Text=dialog.FileName;
            Txt("SettingsNote").Text="";
        }
    }
    void Locate(string id){
        string file=Get<TextBox>(id+"Path").Text;
        if(!File.Exists(file)){Txt("SettingsNote").Text="尚未找到该程序。请点击「选择…」指定位置。";return;}
        Process.Start("explorer.exe","/select,"+Env.Q(file));
    }
    async void Panel(bool report)
    {
        int current=++page;
        diagnostics=report;
        Get<FrameworkElement>("Overlay").Visibility=Visibility.Visible;
        Txt("PageTitle").Text=report?"连接与启动诊断":"启动设置";
        Get<Grid>("SettingsPage").Visibility=report?Visibility.Collapsed:Visibility.Visible;
        Get<TextBox>("Report").Visibility=report?Visibility.Visible:Visibility.Collapsed;
        Btn("Reset").Content=report?"刷新记录":"重新检测位置";Btn("Save").Content=report?"复制诊断摘要":"保存设置";
        if(!report){
            FillPaths(false);Get<CheckBox>("Compat").IsChecked=settings.Compat;Get<CheckBox>("Cockpit").IsChecked=settings.Cockpit;
            Txt("SettingsNote").Text="";return;
        }
        string summary="Antigravity 启动器  2.1.2     "+DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+"\r\n\r\n"+
            "独立版   "+Version(desktop)+"      VS Code   "+Version(code)+"\r\n"+
            "Python   "+(Env.Python()!=null?"可用":"未找到")+"      agy.exe   "+(File.Exists(Env.Cli)?"已安装":"未找到")+"      兼容模式   "+(settings.Compat?"开":"关")+"\r\n"+
            "线路    "+(ready==null?"自动识别":ready.node??"当前代理")+
            "      代理   "+Txt("State").Text+"\r\n"+
            "本次记录\r\n"+(history.Count>0?String.Join("\r\n",history.Skip(Math.Max(0,history.Count-10))):"尚无启动记录")+"\r\n\r\n";
        var box=Get<TextBox>("Report");box.Text=summary+"正在读取最近的故障记录…";
        string result=await Task.Run(()=>Reports());
        if(current==page)box.Text=summary+result;
    }
    static string Version(Client c){return c.Running?(c.RunningVersion+(c.NeedsProxy?"（待接入）":"（运行中）")):!File.Exists(c.Path)?"未找到":Env.VersionOf(c.Path);}
    static string Reports()
    {
        var report=new StringBuilder("Windows 应用程序错误 · 最近 7 天\r\n");
        try{
            var q=new EventLogQuery("Application",PathType.LogName,"*[System[Provider[@Name='Application Error'] and EventID=1000 and TimeCreated[timediff(@SystemTime) <= 604800000]]]");
            q.ReverseDirection=true;
            int count=0;
            using(var reader=new EventLogReader(q)){
                for(int i=0;i<200&&count<4;i++)using(EventRecord ev=reader.ReadEvent()){
                    if(ev==null)break;
                    var list=ev.Properties;
                    if(list.Count<7)continue;
                    string app=Convert.ToString(list[0].Value);
                    if(!Regex.IsMatch(app,@"^(Antigravity|Code|agy|pythonw?|language_server[\w.-]*)\.exe$",RegexOptions.IgnoreCase))continue;
                    report.AppendFormat("{0:MM-dd HH:mm}   {1}   {2}   {3}   {4}\r\n",ev.TimeCreated,app,list[1].Value,IOPath.GetFileName(Convert.ToString(list[3].Value)),list[6].Value);
                    count++;
                }
            }
            if(count==0)report.AppendLine("未发现匹配记录。");
        }catch{report.AppendLine("Windows 事件不可用，可通过 perfmon /rel 查看可靠性历史记录。");}
        try{
            string f=IOPath.Combine(Env.Root,".runtime","launcher.log");
            if(File.Exists(f))report.AppendLine("\r\n启动器最近记录\r\n"+String.Join("\r\n",File.ReadLines(f).Reverse().Take(6).Reverse()));
        }catch{}
        report.AppendLine("\r\n0x80000003 是断点异常。更新重启时先等新窗口，持续闪退可尝试兼容模式。");
        return Regex.Replace(report.ToString(),Regex.Escape(Env.User),"%USERPROFILE%",RegexOptions.IgnoreCase);
    }
    async void Save(){
        if(diagnostics){
            try{
                string text=Get<TextBox>("Report").Text;
                text=Regex.Replace(text,Regex.Escape(Env.User),"%USERPROFILE%",RegexOptions.IgnoreCase);
                Clipboard.SetText(text);Btn("Save").Content="已复制";
            }catch{Btn("Save").Content="复制失败，请手动选取";}
            return;
        }
        var next=new Settings{Cli=Get<TextBox>("CLIPath").Text,Desktop=Get<TextBox>("DesktopPath").Text,VSCode=Get<TextBox>("VSCodePath").Text,
            Compat=Get<CheckBox>("Compat").IsChecked==true,Cockpit=Get<CheckBox>("Cockpit").IsChecked==true};
        try{next.Save();}catch(Exception e){Txt("SettingsNote").Text=e.Message;return;}
        settings=next;ReloadPaths();Home();Draw();
        Notice("设置已保存","下次启动或手动重启时使用新设置。");
        if(settings.Cockpit&&bridge!=null&&ready!=null&&ready.state=="active"&&!busy){
            busy=true;Draw();
            try{await Sync();}catch(Exception e){Fail(e);}finally{busy=false;Draw();}
        }
    }
    async Task Sync()
    {
        if(!settings.Cockpit)return;
        string note=await Task.Run(()=>bridge.SyncCockpit());
        syncNeeded=note!="";
        if(syncNeeded)Notice("代理已就绪 · Cockpit 待同步",note,false,"设置",()=>Panel(false));
    }
    async Task Ensure(bool refresh)
    {
        if(bridge!=null&&!bridge.Alive)await Stop();
        if(bridge==null){
            bridge=new Bridge();cancel=new CancellationTokenSource();Draw();
            Notice("正在核验代理线路","通过两家 HTTPS 服务检查出口，再验证 Google API 的 TLS 连接。");
            Exception failure=null;
            try{ready=await Task.Run(()=>bridge.Start(code.Path,cancel.Token));syncNeeded=true;}
            catch(Exception ex){failure=ex;}
            finally{cancel.Dispose();cancel=null;Draw();}
            if(failure!=null){Log(bridge.Diagnostic());await Stop();throw failure;}
        }
        else if(refresh){
            cancel=new CancellationTokenSource();Draw();
            Notice("正在重新检查连接","通过当前代理重新核验出口和 Google TLS，保留已打开的窗口。");
            try{ready=await Task.Run(()=>bridge.Refresh(cancel.Token));}
            finally{cancel.Dispose();cancel=null;Draw();}
        }
        ready=bridge.Status();
        if(ready==null||ready.state!="active")throw new Exception(ready!=null&&!String.IsNullOrEmpty(ready.last_error)?Bridge.Explain(ready.last_error):"代理正在复检或出口不匹配。恢复后再试。");
        idleEnd=DateTime.UtcNow.AddSeconds(90);Draw();
    }
    async Task Stop()
    {
        var old=bridge;bridge=null;ready=null;
        if(old!=null)try{await Task.Run(()=>old.Stop());}catch(Exception ex){Log("代理收尾 "+ex.Message);}
    }
    async Task Models()
    {
        if(!File.Exists(Env.Cli)){
            Notice("网络校验通过","已验证 IPv4 和 Google TLS。未安装 agy.exe，跳过模型列表检查。");return;
        }
        Notice("正在检查模型列表","已通过出口校验，等待官方 agy.exe 返回。");
        var info=Env.Hidden(Env.Cli,"models");bridge.Inject(info);
        info.RedirectStandardOutput=info.RedirectStandardError=true;
        using(var proc=Process.Start(info)){
            var output=proc.StandardOutput.ReadToEndAsync();var err=proc.StandardError.ReadToEndAsync();
            if(!await Task.Run(()=>proc.WaitForExit(45000))){
                try{proc.Kill();}catch{}
                throw new Exception("agy.exe 获取模型列表超时。请在诊断页查看客户端状态。");
            }
            string response=await output;await err;
            if(proc.ExitCode!=0)throw new Exception("agy.exe 退出 "+Hex(proc.ExitCode)+"，请检查客户端登录或更新状态。");
            if(String.IsNullOrWhiteSpace(response))throw new Exception("agy.exe 未返回模型列表，请检查登录状态。");
            Notice("连接检查通过","出口一致，Google TLS 正常，官方客户端已返回模型列表。");
        }
    }
    static string Hex(int value){return "0x"+value.ToString("X8");}
    static void Focus(Process p)
    {
        p.Refresh();var h=p.MainWindowHandle;
        if(h==IntPtr.Zero)return;
        if(IsIconic(h))ShowWindowAsync(h,9);
        SetForegroundWindow(h);
    }
    async Task<bool> CloseOwned(Client c)
    {
        string description=c.Running?
            "请先保存工作。将请求应用正常退出，再检查代理并重新打开。\n如有保存提示，请在应用中处理。未能正常退出时将取消重启。":
            "原窗口已经退出。将检查代理连接并尝试重新打开应用。";
        if(!c.Code)description+=Env.UpdateHint(Env.VersionOf(c.Path));
        if(c.NeedsProxy)description="将通过启动器重新打开 "+c.Label+" "+c.RunningVersion+"，接回辅助代理。\n"+description;
        if(MessageBox.Show(Win,"确定重启 "+c.Label+" 吗？\n\n"+description,"重启 "+c.Label,MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return false;
        if(!c.Running)return true;
        if(c.Running&&!c.App.CloseMainWindow()&&c.Running){
            if(c.Managed&&!c.HasWindow)return await Recover(c,ConfirmForced);
            Pending(c);return false;
        }
        Notice("等待 "+c.Label+" 正常退出","请处理保存提示。如有多个窗口，请在应用内选择「文件 → 退出」。");
        if(!await WaitClosed(c)){
            if(c.Managed&&!c.HasWindow)return await Recover(c,ConfirmForced);
            throw new Exception("应用仍在运行。请处理保存提示，若窗口卡死可点「强制重启」。");
        }
        c.Clear();
        await Task.Delay(900);return true;
    }
    void Run(Client c,bool restart){StartRun(c,restart,false);}
    bool ConfirmForced(Client c){
        string msg=c.Running?"将直接结束 "+c.Label+"（PID "+c.App.Id+"）的所有窗口，不会等待保存。未保存的内容可能丢失。\n\n":"没有检测到本次启动的运行中窗口。\n\n";
        if(c.Running&&!c.HasWindow)msg="应用仍在后台，没有可关闭的窗口。\n"+msg;
        var other=c.Code?desktop:code;
        msg+=other.Running||other.Waiting?"保留另一个应用的代理，检查连接后重新启动 "+c.Label+"。":"将重新建立本地代理，核验出口后再启动 "+c.Label+"。";
        if(!c.Code)msg+=Env.UpdateHint(Env.VersionOf(c.Path));
        return MessageBox.Show(Win,msg+"\n\n确定强制重启吗？","强制重启 "+c.Label,MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)==MessageBoxResult.OK;
    }
    async Task<bool> Recover(Client c,Func<Client,bool> confirm){
        if(!c.Managed){
            Process prior=await Task.Run(()=>c.LostSession());
            if(prior!=null){
                c.Clear();c.App=prior;c.Attached=true;c.Disconnected=true;c.RunningPath=c.Path;
            }else if(c.Running){
                Notice("无法确认该窗口的归属","请先保存并退出 "+c.Label+"，再从这里打开。没有强制结束外部窗口。",true);return false;
            }else if(await Existing(c)){
                if(!c.Managed)return false;
            }
        }
        if(exitRequested||!confirm(c))return false;
        Notice("正在强制重启 "+c.Label,"正在等待原进程退出，随后核验代理连接。");
        if(!await ForceOwned(c))throw new Exception("未能结束原进程，已取消重启。");
        c.Clear();
        var other=c.Code?desktop:code;
        if(!other.Running&&!other.Waiting)await Stop();
        await Task.Delay(750);
        return true;
    }
    async void StartRun(Client c,bool restart,bool force)
    {
        while(watching&&!quitting)await Task.Delay(80);
        if(busy||quitting||exitRequested||Get<Grid>("ClosePage").IsVisible)return;
        busy=true;Draw();
        try{
            ReloadPaths();
            if(c!=null){
                if(restart&&c.Running&&!c.Attached&&!String.IsNullOrEmpty(c.RunningPath))c.Path=c.RunningPath;
                if(restart)CheckVersion(c);
                if(!File.Exists(c.Path)){Panel(false);Txt("SettingsNote").Text="请选择 "+c.FileName+" 的安装位置。";return;}
                if(c.Running&&!restart&&!c.HasWindow){
                    if(!c.Code&&c.Managed&&await Wake(c)){
                        if(c.NeedsProxy)Pending(c);else Notice("已恢复 "+c.Label+" 窗口","原进程已响应，继续使用本次会话。");
                    }else Pending(c);
                    return;
                }
                if(c.Running&&!restart){Focus(c.App);if(c.Disconnected)Notice("原代理已断开","请先保存工作，再重启 "+c.Label+"。",true,"重启",()=>Run(c,true));return;}
                if(restart&&c.Managed&&!c.HasWindow)force=true;
                if(force){if(!await Recover(c,ConfirmForced))return;}
                else if(restart&&!await CloseOwned(c))return;
                if(exitRequested)return;
                if(await Existing(c))return;
            }
            await Ensure(force||c==null||restart);
            if(exitRequested)return;
            if(c==null){await Models();return;}
            if(syncNeeded&&settings.Cockpit)await Sync();
            if(await Existing(c))return;
            if(exitRequested)return;
            LaunchClient(c);
            Notice("已启动 "+c.Label,settings.Cockpit&&syncNeeded?"Cockpit 仍在运行，退出后可在设置中保存并同步。":force?"连接已重新核验，应用已重新启动。":"点 × 可选择挂到托盘。退出启动器时会一并关闭应用。");
        }catch(OperationCanceledException){Notice("核验已取消","可以重新检查连接或选择应用。");}
        catch(Exception ex){Fail(ex);}
        finally{busy=false;Draw();}
    }
    static void CheckVersion(Client c)
    {
        if(c.Code)return;
        string previous=Env.Higher(c.HighestVersion,c.RunningVersion)?c.HighestVersion:c.RunningVersion;
        if(String.IsNullOrEmpty(previous))return;
        string v=Env.VersionOf(c.Path);
        if(String.IsNullOrWhiteSpace(v)||Env.Higher(previous,v))
            throw new Exception("已停止启动，避免打开旧版。先前版本 "+previous+"，当前文件 "+(v==""?"正在替换":v)+"。请待官方更新完成后再试。");
    }
    Process StartWithProxy(Client c)
    {
        CheckVersion(c);
        var validated=bridge==null||!bridge.Alive?null:bridge.Status();
        if(validated==null||validated.state!="active")throw new Exception("启动前代理状态发生变化，请等待复检。");
        var args=(c.Code?"--new-window ":"")+"--proxy-server="+bridge.Proxy+" "+bridge.Marker+(settings.Compat?" --disable-gpu":"");
        var info=new ProcessStartInfo(c.Path,args){UseShellExecute=false,WorkingDirectory=IOPath.GetDirectoryName(c.Path)};
        bridge.Inject(info);
        return Process.Start(info);
    }
    void LaunchClient(Client c)
    {
        string version=Env.VersionOf(c.Path);
        var child=StartWithProxy(c);
        c.Clear();c.Exit=0;c.RunningPath=c.Path;c.RecordVersion(version);
        c.App=child;c.Attached=true;c.Remember(bridge.Marker);
        Log(c.Label+" "+version+" · 已传入代理端口 "+bridge.Port+" · PID "+child.Id);
    }
    async Task<bool> Existing(Client c)
    {
        bool verified=false,updated=false;
        Process other=await Task.Run(()=>Env.Matching(c.Code,null,bridge==null?null:bridge.Marker,bridge==null?null:bridge.Proxy,out verified,out updated));
        if(other==null)return false;
        if(verified&&bridge!=null&&bridge.Alive){
            c.Clear();c.App=other;c.Attached=true;c.RunningPath=other.MainModule.FileName;c.RecordVersion(Env.VersionOf(c.RunningPath));c.Remember(bridge.Marker);Focus(other);
            Notice("已找到原来的 "+c.Label+" 窗口","继续使用现有的代理会话。");return true;
        }
        other.Refresh();
        if(!other.HasExited&&other.MainWindowHandle==IntPtr.Zero){
            int id=other.Id;
            other.Dispose();
            using(var prior=c.Code?null:c.LostSession())if(prior!=null){
                Notice(c.Label+" 仍在后台","上次启动的会话没有窗口。可确认强制重启并重新核验代理。",true,"强制重启",()=>StartRun(c,true,true));
            }else Notice(c.Label+" 仍在后台","无法确认进程归属。请从托盘退出应用，或在任务管理器核对 PID "+id+"。",true);
            return true;
        }
        other.Dispose();
        Notice(c.Label+" 已在运行","已有窗口的代理无法确认。请保存工作，从应用的「文件 → 退出」关闭后重试。",true,"重试",()=>Run(c,false));return true;
    }
    void Pending(Client c)
    {
        if(!c.HasWindow){
            if(c.Managed)Notice(c.Label+" 仍在后台",c.Code?"没有可关闭的窗口。确认强制重启可重新接入。":"没有可关闭的窗口。可先恢复窗口，或确认强制重启以重新接入。",true,"强制重启",()=>StartRun(c,true,true));
            else Notice(c.Label+" 仍在后台","无法确认进程归属。请从应用托盘退出，或在任务管理器核对 PID "+c.App.Id+"。",true);
        }else Notice(c.Label+" "+c.RunningVersion+" 尚未确认接入","请先保存工作，点击重连。若应用留在后台，会另行询问是否强制重启。",true,"重连",()=>Run(c,true));
    }
    async Task<bool> WaitClosed(Client c)
    {
        // WM_CLOSE may hide the last window while the tray process stays alive.
        int hidden=0;
        for(int i=0;i<60;i++){
            if(!c.Running)return true;
            if(exitRequested||quitting)return false;
            hidden=c.HasWindow?0:hidden+1;
            if(hidden>=16)return !c.Running;
            await Task.Delay(250);
        }
        return !c.Running;
    }
    async Task<bool> Wake(Client c)
    {
        if(c.Code||!c.Managed||c.HasWindow||exitRequested||quitting||
            !String.Equals(c.RunningPath,c.Path,StringComparison.OrdinalIgnoreCase)||
            bridge==null||!bridge.Alive)return false;
        var status=bridge.Status();
        if(status==null||status.state!="active"||!c.Running)return false;
        // Electron forwards the second launch to the old process. Its flags do
        // not change the original process's proxy membership.
        using(var signal=StartWithProxy(c)){
            Log("请求唤回 "+c.Label+" · PID "+c.App.Id+" · 保留原接入状态");
            for(int i=0;i<24&&!exitRequested&&!quitting&&c.Running;i++){
                if(c.HasWindow)return true;
                await Task.Delay(200);
            }
        }
        return false;
    }
    // Distinguish a successor of our own process from a verified proxy session.
    async Task<bool> ReconnectUpdate(Client c,string previous,bool updated)
    {
        if(c.Code||!updated||!c.FromOwned||String.IsNullOrWhiteSpace(previous)||Env.Higher(c.HighestVersion,c.RunningVersion)||
            !Env.Higher(c.RunningVersion,previous)||!c.Running||!String.Equals(c.RunningPath,c.Path,StringComparison.OrdinalIgnoreCase))return false;
        var child=c.App;
        double age=(DateTime.UtcNow-child.StartTime.ToUniversalTime()).TotalSeconds;
        if(age<0||age>10||!String.Equals(child.MainModule.FileName,c.RunningPath,StringComparison.OrdinalIgnoreCase))return false;
        c.UpdateProcess=child;
        if(c.LastUpdate==c.RunningVersion||bridge==null||!bridge.Alive)return false;
        c.LastUpdate=c.RunningVersion;
        var status=bridge.Status();
        if(status==null||status.state!="active")return false;
        Log("检测到官方更新 "+previous+" → "+c.RunningVersion+" · PID "+child.Id+" · 等待新版窗口");
        int stable=0;
        IntPtr previousWindow=IntPtr.Zero;
        for(int n=0;n<55;n++){
            if(exitRequested||quitting||child.HasExited)return false;
            child.Refresh();
            IntPtr window=child.MainWindowHandle;
            stable=window!=IntPtr.Zero&&window==previousWindow?stable+1:0;
            previousWindow=window;
            if(stable>=20)break;
            await Task.Delay(200);
        }
        if(child.HasExited||exitRequested||quitting)return false;
        if(!c.HasWindow){await Wake(c);return false;}
        if(stable<20||child.MainWindowHandle!=previousWindow||!child.Responding||
           (DateTime.UtcNow-child.StartTime.ToUniversalTime()).TotalSeconds>12||
           !String.Equals(child.MainModule.FileName,c.RunningPath,StringComparison.OrdinalIgnoreCase)||
           Env.VersionOf(c.RunningPath)!=c.RunningVersion||exitRequested||quitting)return false;
        status=bridge.Status();
        if(status==null||status.state!="active")return false;
        Notice("正在接回 Antigravity "+c.RunningVersion,"更新窗口没有继承代理。正在正常重开新版，保留端口 "+status.port+"。");
        CheckVersion(c);
        if(!child.CloseMainWindow()||!await WaitClosed(c)){
            if(c.Running&&!c.HasWindow&&!exitRequested)await Wake(c);
            if(c.Running)return false;
        }
        c.Clear();c.Exit=0;c.Until=DateTime.UtcNow.AddSeconds(GraceSeconds);
        await Task.Delay(900);
        if(exitRequested||quitting)return true;
        if(await Existing(c))return true;
        if(exitRequested||quitting)return true;
        LaunchClient(c);
        Notice("已通过辅助重新打开 "+c.Label+" "+c.RunningVersion,"保留原端口 "+status.port+"，没有切换安装目录。");
        return true;
    }
    async Task Track(Client c)
    {
        if(c.App!=null&&!c.Running){
            try{c.Exit=c.App.ExitCode;}catch(InvalidOperationException){c.Exit=0;Log(c.FileName+" 的替换进程已结束，Windows 未提供退出码。");}
            c.FromOwned=c.Attached||Object.ReferenceEquals(c.App,c.UpdateProcess);
            c.App.Dispose();c.App=c.UpdateProcess=null;c.Attached=false;
            c.Until=DateTime.UtcNow.AddSeconds(GraceSeconds);
            Notice(c.Label+" 已退出"+(c.Exit==0?"":" · "+Hex(c.Exit)), "保留原端口 90 秒，等待更新重启。窗口没回来时可手动重开。",c.Exit!=0,"重新打开",()=>Run(c,false));
        }
        if(!c.Waiting)return;
        bool verified=false,updated=false;
        string marker=bridge==null?null:bridge.Marker;
        var replacement=await Task.Run(()=>Env.Matching(c.Code,c.RunningPath,marker,bridge==null?null:bridge.Proxy,out verified,out updated));
        if(replacement!=null){
            string previous=c.RunningVersion;
            c.RecordVersion(Env.VersionOf(c.RunningPath));
            Log(c.Label+" "+c.RunningVersion+" · 接替进程 "+replacement.Id+" · updated="+updated+" · 代理参数匹配="+verified);
            if(verified&&bridge!=null&&bridge.Alive){
                c.App=replacement;c.Attached=true;c.Disconnected=false;c.Remember(bridge.Marker);c.Exit=0;c.Until=DateTime.MinValue;
                Notice(c.Label+" 已重新连接","检测到同一会话的新进程，继续使用原端口。");
            }else{
                c.App=replacement;c.Attached=false;c.Until=DateTime.MinValue;
                if(await ReconnectUpdate(c,previous,updated))return;
                if(c.Running)Pending(c);
            }
        }else if(DateTime.UtcNow>=c.Until){
            c.Until=DateTime.MinValue;
            if(c.Exit!=0)Notice(c.FileName+" 未重新启动 · "+Hex(c.Exit),"可手动重开。若重复闪退，请查看诊断或开启兼容模式。",true,"重新打开",()=>Run(c,false));
            else Notice(c.Label+" 已关闭","已结束重启等待，可以随时重新打开。");
            idleEnd=DateTime.UtcNow;
        }
    }
    async void Watch()
    {
        if(busy||watching||quitting||exitRequested)return;
        watching=true;
        try{
            if(bridge!=null){
                if(!bridge.Alive){
                    foreach(var c in new[]{desktop,code})if(c.Running)c.Disconnected=true;
                    string detail=Bridge.Explain(bridge.Last);Log(bridge.Diagnostic());
                    await Stop();Notice("代理进程已退出",detail+" 请保存并重启受影响的应用。",true);
                }else{
                    var fresh=bridge.Status();
                    if(fresh!=null){
                        bool changed=ready==null||fresh.state!=ready.state;
                        ready=fresh;
                        if(changed)Notice(fresh.state=="active"?"代理已恢复":"转发已暂停",fresh.state=="active"?"出口复检通过。":"正在重新检查代理和已确认的出口。",fresh.state!="active");
                    }else if(ready!=null){ready=null;Notice("暂时无法确认代理状态","请查看诊断记录，等待复检。",true);}
                }
            }
            await Track(desktop);await Track(code);
            if(!desktop.Running&&!code.Running&&!desktop.Waiting&&!code.Waiting&&DateTime.UtcNow>=idleEnd){
                if(bridge!=null)await Stop();
                if(!Win.IsVisible)Quit();
            }
            Draw();
        }catch(Exception e){Fail(e);}finally{watching=false;}
    }
}
