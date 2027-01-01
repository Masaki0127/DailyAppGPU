using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows;

namespace DailyAppGPU
{
    // CPU rendering is requested on launch. The Windows GPU preference itself stays intact.
    internal static class CpuLaunch
    {
        internal static readonly string[] Codes={"chrome","discord","edge","chatgpt","claude"};
        internal const string Flag="--disable-gpu";
        internal static bool ValidCode(string code)
        {
            return code!=null && (Codes.Contains(code) || Regex.IsMatch(code,@"^app-[a-f0-9]{64}\z"));
        }
        internal static string Args(string code)
        {
            if(!ValidCode(code)) throw new ArgumentException("code");
            return "--cpu "+code;
        }
        internal static string Parse(string[] args)
        {
            return args.Length==2 && args[0]=="--cpu" && ValidCode(args[1]) ? args[1] : null;
        }
        internal static bool Running(int index)
        {
            string[] processes={"chrome","Discord","msedge","ChatGPT","Claude"};
            int session;
            using(var current=Process.GetCurrentProcess()) session=current.SessionId;
            bool active=false;
            foreach (var p in Process.GetProcessesByName(processes[index]))
            {
                using(p)
                {
                    try { if (session==p.SessionId && !p.HasExited) active=true; }
                    catch(InvalidOperationException) {}
                }
            }
            return active;
        }

        [ComImport,Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IApplicationActivationManager
        {
            [PreserveSig]
            int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string app,
                [MarshalAs(UnmanagedType.LPWStr)] string args,uint options,out uint processId);
        }
        internal static readonly CloseRules Rules=new CloseRules(Automation.DataRoot,true);
        internal static async Task<bool> Start(CpuChoice selected,Window owner,Action waiting)
        {
            var choice=selected.Recheck();
            var app=choice.App;
            string option=choice.Option;
            bool first;
            using(var gate=new Mutex(false,@"Local\DailyAppGPU.CpuLaunch."+choice.Code,out first))
            {
                if(!first) throw new InvalidOperationException(app.Label+" の CPU 起動を処理中です。");
                var process=new RunningApp(app);
                var active=process.Snapshot();
                bool remember=false;
                var action=OnChange.Ask;
                if(active.Count>0)
                {
                    if(option==SteamClient.Flag) SteamClient.CheckGames();
                    action=Rules.For(app.Key);
                    if(action!=OnChange.Restart)
                    {
                        var dialog=new CloseDialog(owner,app.Label,process.Image,active.Count,
                            "今回のみ CPU 描画で起動  ·  "+option,
                            option==SteamClient.Flag ?
                                "Steam クライアントを終了して、ストアやライブラリの画面に CPU 描画を指定します。先にゲームを終了してください。" :
                                "起動中のアプリを終了して、ソフトウェア描画を指定して開き直します。通常の起動設定は変わりません。");
                        dialog.ForCpu(app.Label);
                        if(dialog.View.ShowDialog()!=true || dialog.Choice!=OnChange.Restart) return false;
                        action=dialog.Choice;
                        remember=dialog.Remember;
                    }
                    if(waiting!=null) waiting();
                }
                bool launched=await new ChangeFlow(process).StartCpu(active,action,
                    n=>CloseDialog.ConfirmForce(owner,app.Label,process.Image,n,true),
                    flag=>{
                        var actual=choice.Recheck();
                        if(actual.Option!=flag) throw new IOException("アプリが更新されました。もう一度お試しください。");
                        Launch(actual.App.Key,flag);
                    },option);
                if(launched && remember)
                {
                    try
                    {
                        Directory.CreateDirectory(Automation.DataRoot);
                        Rules.Save(app.Key,OnChange.Restart);
                    }
                    catch(IOException ex) { throw new IOException("起動を要求しましたが、確認方法を保存できませんでした。",ex); }
                }
                return launched;
            }
        }
        internal static int FromShortcut(string id,Application application)
        {
            // A shortcut has no owner window. Run an STA dispatcher for the prompts,
            // asynchronous exit wait and COM activation of a packaged app.
            application.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            application.Startup+=async (s,e)=>{
                int code=0;
                try { await Start(CpuChoice.Resolve(CpuChoice.All(),id,null),null,null); }
                catch(Exception ex)
                {
                    code=5;
                    MessageBox.Show(ex.Message,"DailyAppGPU",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                application.Shutdown(code);
            };
            return application.Run();
        }
        internal static void Launch(string verifiedKey,string arguments)
        {
            if (!Path.IsPathRooted(verifiedKey))
            {
                var manager=(IApplicationActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(
                    new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C"),true));
                try
                {
                    uint pid;
                    Marshal.ThrowExceptionForHR(manager.ActivateApplication(verifiedKey,arguments,0,out pid));
                }
                finally {Marshal.FinalReleaseComObject(manager);}
            }
            else
            {
                var start=new ProcessStartInfo(verifiedKey,arguments) {
                    WorkingDirectory=Path.GetDirectoryName(verifiedKey),UseShellExecute=false
                };
                using(var process=Process.Start(start)) {}
            }
        }
        internal static string LinkFile(string label)
        {
            var bad=Path.GetInvalidFileNameChars();
            string name=new string(label.Select(c=>bad.Contains(c)?'_' : c).Take(100).ToArray()).Trim().TrimEnd('.');
            if(String.IsNullOrWhiteSpace(name)) name="App";
            return name+" (CPU).lnk";
        }
        internal static string Link(Schedule job,CpuChoice selected,string directory)
        {
            var choice=selected.Recheck();
            var app=choice.App;
            string dest=Path.Combine(directory,LinkFile(app.Label));
            if (File.Exists(dest)) throw new IOException("同名のショートカットがすでにあります。\n"+dest);
            Directory.CreateDirectory(job.Root);
            job.PrepareFile();
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic link=shell.CreateShortcut(dest);
            link.TargetPath=job.Exe;
            link.Arguments=Args(choice.Code);
            link.WorkingDirectory=job.Root;
            link.Description=app.Label+" にソフトウェア描画を要求して起動します。";
            if (Path.IsPathRooted(app.Key)) link.IconLocation=app.Key+",0";
            link.Save();
            if(!File.Exists(dest)) throw new IOException("ショートカットを保存できませんでした。");
            return dest;
        }
    }
}
