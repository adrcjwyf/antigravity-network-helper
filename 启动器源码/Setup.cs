using System;
using System.IO;
using System.IO.Compression;
using System.Diagnostics;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Drawing;
using System.Security.Cryptography;
using System.Threading.Tasks;

[assembly: AssemblyTitle("Antigravity 启动器安装程序")]
[assembly: AssemblyVersion("2.1.2.0")]
class Setup : Form
{
    readonly TextBox folder=new TextBox {Left=25,Top=133,Width=386,ReadOnly=true,BackColor=Color.White};
    readonly Button install=new Button {Text="安装并打开",Left=345,Top=238,Width=150,Height=38,BackColor=Color.FromArgb(49,93,230),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
    readonly Button browse=new Button {Text="选择…",Left=420,Top=130,Width=75,Height=32};
    readonly Label status=new Label{Left=25,Top=175,Width=470,Height=58,Text="自动识别本机系统代理，内置 Python。",ForeColor=Color.FromArgb(75,90,118)};
    readonly CheckBox shortcut=new CheckBox{Left=25,Top=243,Width=205,Height=28,Checked=true,Text="创建桌面快捷方式"};
    const string AppFile="AntigravityLauncher.exe";
    static string DefaultFolder {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","Antigravity Network Helper");}}
    static readonly Version Release=typeof(Setup).Assembly.GetName().Version;
    static Version VersionAt(string root){
        string file=Path.Combine(root,AppFile);
        if(!File.Exists(file))return null;
        var name=AssemblyName.GetAssemblyName(file);
        if(name.Name!="AntigravityLauncher"||!File.Exists(Path.Combine(root,"ipv4_worker.py")))
            throw new IOException("未能确认该目录是启动器安装目录。");
        Version found;
        return Version.TryParse(FileVersionInfo.GetVersionInfo(file).FileVersion,out found)?found:name.Version;
    }
    internal static string Discover(string desktop,string fallback){
        try{
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            foreach(string n in new[]{"Antigravity 启动器","Antigravity（代理辅助）","VS Code（Antigravity代理）"}){
                string entry=Path.Combine(desktop,n+".lnk");
                if(!File.Exists(entry))continue;
                string file=(string)shell.CreateShortcut(entry).TargetPath;
                if(String.IsNullOrEmpty(file)||file.StartsWith(@"\\")||!Path.IsPathRooted(file)||
                   !String.Equals(Path.GetFileName(file),AppFile,StringComparison.OrdinalIgnoreCase))continue;
                string dir=Path.GetDirectoryName(file);
                if(VersionAt(dir)!=null)return dir;
            }
        }catch{}
        return fallback;
    }
    void Describe(string root){
        folder.Text=root;status.ForeColor=Color.FromArgb(75,90,118);
        try{
            var version=VersionAt(root);
            if(version==null){
                install.Text="安装并打开";
                status.Text="新安装  "+Release.ToString(3)+"   ·   已内置 Python，自动识别本机系统代理。";
            }else{
                install.Text=version<Release?"更新并打开":"检查并打开";
                status.Text="已安装 "+version.ToString(3)+"    →    安装包 "+Release.ToString(3)+"\n保留出口和个人设置。请先保存工作，退出旧启动器。";
                if(version>Release)status.Text="已安装 "+version.ToString(3)+"，高于安装包 "+Release.ToString(3)+"。不会降级。";
            }
        }catch{status.Text="无法识别版本，请选择原启动器所在的文件夹。";}
    }
    [STAThread] static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new Setup());
    }
    Setup()
    {
        Text="Antigravity 启动器  ·  安装与更新";
        Icon=Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",10);
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=false;MinimizeBox=false;
        BackColor=Color.FromArgb(246,248,253);
        ClientSize=new Size(520,298);
        Describe(Discover(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),DefaultFolder));
        install.FlatAppearance.BorderSize=0;
        Controls.AddRange(new Control[]{
            new Label{Text="Antigravity 启动器",Font=new Font(Font.FontFamily,17,FontStyle.Bold),Top=22,Left=23,Width=450,Height=40},
            new Label{Text="独立版与 VS Code 共用一个启动器。首次使用需确认出口。",Top=65,Left=25,Height=27,Width=482},
            new Label{Text="安装位置",Top=103,Left=25,Height=25,Width=150},folder,install,browse,status,shortcut});
        browse.Click+=(s,e)=>{using(var dialog=new FolderBrowserDialog{Description="选择原启动器目录，或选择新安装的父文件夹。"}){
            if(dialog.ShowDialog(this)==DialogResult.OK)Describe(File.Exists(Path.Combine(dialog.SelectedPath,AppFile))?dialog.SelectedPath:Path.Combine(dialog.SelectedPath,"Antigravity Network Helper"));
        }};
        FormClosing+=(s,e)=>{if(!install.Enabled)e.Cancel=true;};
        install.Click+=async(s,e)=>{
            install.Enabled=browse.Enabled=shortcut.Enabled=false;
            try{
                status.Text="正在解包并检查文件…";
                string root=folder.Text;
                string exe=await Task.Run(()=>Extract(root));
                if(shortcut.Checked)Link(exe,Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                Process.Start(new ProcessStartInfo(exe){WorkingDirectory=root});
                install.Enabled=true;Close();
            }catch(Exception ex){
                status.Text=ex.GetBaseException().Message;status.ForeColor=Color.Firebrick;
                install.Enabled=browse.Enabled=shortcut.Enabled=true;
            }
        };
    }
    static bool Same(Stream s,string dest)
    {
        if(!File.Exists(dest))return false;
        using(var hash=SHA256.Create())using(var existing=File.OpenRead(dest))
            return hash.ComputeHash(s).SequenceEqual(hash.ComputeHash(existing));
    }
    internal static string Extract(string target)
    {
        if(!Environment.Is64BitOperatingSystem)throw new Exception("该安装包需要 64 位 Windows。");
        target=Path.GetFullPath(target);
        string stage=target+".install-"+Guid.NewGuid().ToString("N");
        bool exists=Directory.Exists(target);
        if(exists && !File.Exists(Path.Combine(target,AppFile)) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new Exception("目标文件夹已包含其他文件，请另选安装位置。");
        if(exists && !Directory.EnumerateFileSystemEntries(target).Any())
            throw new Exception("安装目录已存在且为空。请另选一个父文件夹，安装程序会建立专用子目录。");
        Version previous=exists?VersionAt(target):null;
        if(previous!=null && previous>Release)throw new IOException("已安装更新的版本，本次不会降级。");
        var changes=new List<string>();
        if(exists){
            if((File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)throw new IOException("请直接选择真实安装目录。");
            foreach(var p in Process.GetProcessesByName("AntigravityLauncher"))using(p){
                try{if(String.Equals(p.MainModule.FileName,Path.Combine(target,AppFile),StringComparison.OrdinalIgnoreCase))
                    throw new IOException("旧启动器仍在运行。请保存工作并退出旧启动器（包括托盘），然后重试。");}
                catch(InvalidOperationException){}
            }
        }
        try{
            using(var payload=Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using(var zip=new ZipArchive(payload,ZipArchiveMode.Read)){
                foreach(var item in zip.Entries){
                    var file=Path.GetFullPath(Path.Combine(stage,item.FullName));
                    if(!file.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("压缩包路径异常。");
                    if(exists){
                        var name=item.FullName.Replace('/','\\');
                        string destination=Path.Combine(target,name);
                        if(File.Exists(destination)){
                            if(name=="ipv4-policy.json")continue;
                            // Preserve locally edited integration scripts and subscription settings.
                            if(name!=AppFile && name!="ipv4_worker.py" && name!="ipv4_proxy.py" &&
                               name!="auto_proxy.py" && name!="使用说明.txt" && !name.StartsWith("runtime\\"))continue;
                            using(var stream=item.Open())if(Same(stream,destination))continue;
                        }
                        if(name.StartsWith("runtime\\")&&Directory.Exists(Path.Combine(target,"runtime"))&&
                           (File.GetAttributes(Path.Combine(target,"runtime"))&FileAttributes.ReparsePoint)!=0)
                            throw new IOException("运行环境目录是链接，未更新。");
                        changes.Add(name);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using(var stream=item.Open())using(var output=new FileStream(file,FileMode.CreateNew))stream.CopyTo(output);
                }
            }
            if(!exists){
                if(!File.Exists(Path.Combine(stage,AppFile))||!File.Exists(Path.Combine(stage,"runtime","python.exe")))throw new IOException("安装文件不完整。");
                Directory.Move(stage,target);
            }else if(changes.Count>0){
                string backup=Path.Combine(target,".local-backups");
                if(Directory.Exists(backup)&&(File.GetAttributes(backup)&FileAttributes.ReparsePoint)!=0)throw new IOException("备份目录是链接，未更新。");
                backup=Path.Combine(backup,"update-"+previous.ToString(3)+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
                var completed=new Stack<string>();
                try{
                    foreach(string name in changes.OrderBy(n=>n==AppFile?1:0)){
                        string dest=Path.Combine(target,name), prior=Path.Combine(backup,name);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        if(File.Exists(dest)){
                            if((File.GetAttributes(dest)&FileAttributes.ReparsePoint)!=0)throw new IOException("目标文件是链接，已停止更新。");
                            Directory.CreateDirectory(Path.GetDirectoryName(prior));
                            File.Replace(Path.Combine(stage,name),dest,prior);
                        }else File.Move(Path.Combine(stage,name),dest);
                        completed.Push(name);
                    }
                }catch{
                    while(completed.Count>0){
                        string name=completed.Pop(),dest=Path.Combine(target,name),prior=Path.Combine(backup,name);
                        if(File.Exists(prior))File.Replace(prior,dest,null);else File.Delete(dest);
                    }
                    throw;
                }
            }
            return Path.Combine(target,AppFile);
        }finally{
            if(Directory.Exists(stage)&&stage.StartsWith(target+".install-",StringComparison.OrdinalIgnoreCase))Directory.Delete(stage,true);
        }
    }
    internal static void Link(string exe,string desktop)
    {
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        string file=Path.Combine(desktop,"Antigravity 启动器.lnk");
        for(int n=2;File.Exists(file);n++){
            dynamic prior=shell.CreateShortcut(file);
            if(String.Equals((string)prior.TargetPath,exe,StringComparison.OrdinalIgnoreCase))break;
            file=Path.Combine(desktop,"Antigravity 启动器 ("+n+").lnk");
        }
        dynamic link=shell.CreateShortcut(file);
        link.TargetPath=exe;link.Arguments="Home";link.WorkingDirectory=Path.GetDirectoryName(exe);
        link.IconLocation=exe+",0";link.Description="启动 Antigravity 或 VS Code 并检查代理连接";link.Save();
    }
}
