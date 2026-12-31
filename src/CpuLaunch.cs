using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace DailyAppGPU
{
    // CPU rendering is requested on launch. The Windows GPU preference itself stays intact.
    internal static class CpuLaunch
    {
        internal static readonly string[] Codes={"chrome","discord","edge","chatgpt","claude"};
        internal const string Flag="--disable-gpu";
        internal static string Args(int index)
        {
            if(index<0 || index>=Codes.Length) throw new ArgumentOutOfRangeException("index");
            return "--cpu "+Codes[index];
        }
        internal static int Parse(string[] args)
        {
            return args.Length==2 && args[0]=="--cpu" ? Array.IndexOf(Codes,args[1]) : -1;
        }
        internal static AppTarget Target(int index)
        {
            if(index<0 || index>=Codes.Length) throw new ArgumentOutOfRangeException("index");
            var app=Targets.All().FirstOrDefault(a=>a.Label==Targets.Labels[index]);
            if (app==null || !(Targets.Allowed(app.Key) || app.Key==Targets.ClaudeId))
                throw new InvalidOperationException("対応するアプリが見つかりません。インストール先をご確認ください。");
            return app;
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
        internal static void Start(int index)
        {
            var app=Target(index);
            if(Running(index)) throw new InvalidOperationException(app.Label+
                " はすでに起動中です。作業を保存し、通知領域やバックグラウンドを含めてアプリを完全に終了してからもう一度お試しください。");
            Launch(app.Key,Flag);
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
        internal static string Link(Schedule job,int index,string directory)
        {
            var app=Target(index);
            string dest=Path.Combine(directory,app.Label+" (CPU).lnk");
            if (File.Exists(dest)) throw new IOException("同名のショートカットがすでにあります。\n"+dest);
            Directory.CreateDirectory(job.Root);
            job.PrepareFile();
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
            dynamic link=shell.CreateShortcut(dest);
            link.TargetPath=job.Exe;
            link.Arguments=Args(index);
            link.WorkingDirectory=job.Root;
            link.Description=app.Label+" にソフトウェア描画を要求して起動します。";
            if (app.Key!=Targets.PackageId && app.Key!=Targets.ClaudeId) link.IconLocation=app.Key+",0";
            link.Save();
            if(!File.Exists(dest)) throw new IOException("ショートカットを保存できませんでした。");
            return dest;
        }
    }
}
