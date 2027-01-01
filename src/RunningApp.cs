using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml;
using Microsoft.Win32.SafeHandles;

namespace DailyAppGPU
{
    // Process names narrow the search only. Check the session, owner, executable
    // path and (for packages) the manifest's specific application before acting.
    internal sealed class RunningApp : IRunningApp
    {
        const uint Query=0x1000, Terminate=1;
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int id);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool QueryFullProcessImageName(SafeProcessHandle h,uint flags,StringBuilder name,ref int count);
        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(SafeProcessHandle h,out long birth,out long exit,out long kernel,out long user);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool TerminateProcess(SafeProcessHandle h,uint exitCode);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetApplicationUserModelId(SafeProcessHandle h,ref uint count,StringBuilder id);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackageFullName(SafeProcessHandle h,ref uint count,StringBuilder name);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int GetPackagePathByFullName(string name,ref uint count,StringBuilder path);
        [DllImport("advapi32.dll")]
        static extern bool OpenProcessToken(SafeProcessHandle h,uint access,out SafeAccessTokenHandle token);
        delegate bool WindowCallback(IntPtr window,IntPtr data);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(WindowCallback callback,IntPtr data);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr window,uint command);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern int GetClassName(IntPtr window,StringBuilder name,int length);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool PostMessage(IntPtr window,uint message,IntPtr w,IntPtr l);

        readonly AppTarget target;
        readonly bool packaged;
        readonly int session,self;
        readonly SecurityIdentifier user;
        readonly string ownExe;
        string image,packageImage;
        DateTime modified;
        long size;
        public string Image { get { return image; } }

        internal RunningApp(AppTarget app)
        {
            if(!AppCatalog.Valid(app.Key)) throw new InvalidDataException("アプリの識別情報を確認できません。");
            target=app;
            packaged=!Path.IsPathRooted(app.Key);
            using(var p=Process.GetCurrentProcess())
            {
                session=p.SessionId;
                self=p.Id;
                ownExe=p.MainModule.FileName;
            }
            using(var identity=WindowsIdentity.GetCurrent()) user=identity.User;
        }
        static bool Same(string a,string b) {return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        internal static bool Eligible(string path,string ownPath)
        {
            return AppCatalog.Valid(path) && Path.IsPathRooted(path) && !Same(path,ownPath) &&
                !path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+"\\",StringComparison.OrdinalIgnoreCase);
        }

        // Several helper executables may share one AUMID. Only the declared EXE is the app.
        internal static string ManifestImage(string folder,string appId)
        {
            var options=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null};
            using(var xml=XmlReader.Create(Path.Combine(folder,"AppxManifest.xml"),options))
            while(xml.Read())
            {
                if(xml.NodeType!=XmlNodeType.Element || xml.LocalName!="Application" ||
                    !Same(xml.GetAttribute("Id"),appId)) continue;
                string relative=xml.GetAttribute("Executable");
                if(String.IsNullOrEmpty(relative) || Path.IsPathRooted(relative)) return null;
                string file=Path.GetFullPath(Path.Combine(folder,relative));
                return file.StartsWith(folder.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase) ? file : null;
            }
            return null;
        }
        bool MatchesPackage(SafeProcessHandle handle,string path)
        {
            var b=new StringBuilder(512);
            uint count=512;
            if(GetApplicationUserModelId(handle,ref count,b)!=0 || !target.Same(b.ToString())) return false;
            if(packageImage==null)
            {
                b.Clear();count=512;
                if(GetPackageFullName(handle,ref count,b)!=0) return false;
                string name=b.ToString();
                b.Clear();count=4096;b.EnsureCapacity(4096);
                if(GetPackagePathByFullName(name,ref count,b)!=0) return false;
                packageImage=ManifestImage(b.ToString(),target.Key.Split('!')[1]);
            }
            return Same(path,packageImage);
        }
        bool IsOwner(SafeProcessHandle h)
        {
            SafeAccessTokenHandle token;
            if(!OpenProcessToken(h,8,out token)) return false; // TOKEN_QUERY
            using(token)
            using(var identity=new WindowsIdentity(token.DangerousGetHandle()))
                return user.Equals(identity.User);
        }
        static bool Birth(SafeProcessHandle h,out long stamp)
        {
            long end,kernel,time;
            return GetProcessTimes(h,out stamp,out end,out kernel,out time) && end==0;
        }
        bool Identify(SafeProcessHandle h,out long stamp)
        {
            stamp=0;
            if(h.IsInvalid) return false;
            int n=2048;
            var b=new StringBuilder(n);
            if(!QueryFullProcessImageName(h,0,b,ref n)) return false;
            string path=b.ToString();
            if(image!=null && !Same(image,path)) return false;
            if(packaged ? !MatchesPackage(h,path) : !target.Same(path)) return false;
            if(!Eligible(path,ownExe) || !IsOwner(h) || !Birth(h,out stamp)) return false;
            if(image==null)
            {
                var file=new FileInfo(path);
                if(!file.Exists || (file.Attributes&FileAttributes.ReparsePoint)!=0) return false;
                modified=file.LastWriteTimeUtc;
                size=file.Length;
                image=path;
            }
            return true;
        }
        public Dictionary<int,long> Snapshot()
        {
            var found=new Dictionary<int,long>();
            string path=image ?? (packaged ? null : target.Key);
            var candidates=path==null ? Process.GetProcesses() : Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
            foreach(var p in candidates)
            using(p)
            {
                try
                {
                    if(p.Id==self || p.SessionId!=session) continue;
                    using(var h=OpenProcess(Query,false,p.Id))
                    {
                        long stamp;
                        if(Identify(h,out stamp)) found[p.Id]=stamp;
                    }
                }
                catch(InvalidOperationException) {} // A process exited while enumerating.
                catch(Win32Exception) {}
                catch(UnauthorizedAccessException) {}
            }
            return found;
        }

        public void Close(Dictionary<int,long> approved)
        {
            // Closing the Steam window alone normally minimizes it to the notification area.
            if(!packaged && image!=null && SteamClient.RegisteredClient(image))
            {
                SteamClient.CheckGames();
                var live=Snapshot();
                if(live.Count==0) return;
                if(live.Any(x=>!approved.ContainsKey(x.Key) || approved[x.Key]!=x.Value))
                    throw new InvalidOperationException("Steam のプロセスが変わりました。もう一度お試しください。");
                CpuLaunch.Launch(image,"-shutdown");
                return;
            }
            // A main window may have an invisible owner when hidden from the taskbar.
            // Skip modal dialogs, owned popups of visible windows, and other applications.
            EnumWindows((window,data)=>{
                int pid;
                GetWindowThreadProcessId(window,out pid);
                if(!approved.ContainsKey(pid) || !IsWindowVisible(window) || !IsWindowEnabled(window)) return true;
                IntPtr owner=GetWindow(window,4); // GW_OWNER
                int ownerPid;
                if(owner!=IntPtr.Zero && (IsWindowVisible(owner) ||
                    GetWindowThreadProcessId(owner,out ownerPid)==0 || ownerPid!=pid)) return true;
                var className=new StringBuilder(256);
                if(GetClassName(window,className,className.Capacity)==0 || className.ToString()=="#32770") return true;
                using(var h=OpenProcess(Query,false,pid))
                {
                    long stamp;
                    int check;
                    if(!h.IsInvalid && Birth(h,out stamp) && approved[pid]==stamp &&
                        GetWindowThreadProcessId(window,out check)!=0 && check==pid)
                        PostMessage(window,0x0010,IntPtr.Zero,IntPtr.Zero); // WM_CLOSE
                }
                return true;
            },IntPtr.Zero);
        }
        public void Force(Dictionary<int,long> approved)
        {
            if(!packaged && image!=null && SteamClient.Matches(image)) SteamClient.CheckGames();
            foreach(var proc in approved)
            {
                // Check creation time again on the very handle used to terminate. Never
                // terminate a process tree or a new instance that reused an old PID.
                using(var h=OpenProcess(Query|Terminate,false,proc.Key))
                {
                    long stamp;
                    if(!Identify(h,out stamp) || stamp!=proc.Value) continue;
                    if(!TerminateProcess(h,1))
                    {
                        int error=Marshal.GetLastWin32Error();
                        if(Birth(h,out stamp)) throw new Win32Exception(error);
                    }
                }
            }
        }
        public void Restart()
        {
            if(image==null || !Eligible(image,ownExe)) throw new InvalidOperationException("再起動先を確認できません。");
            var file=new FileInfo(image);
            if(!file.Exists || file.LastWriteTimeUtc!=modified || file.Length!=size ||
                (file.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("終了中に実行ファイルが変更されました。アプリを手動で起動してください。");
            if(Snapshot().Count!=0) return;
            // Only relaunch the observed EXE or exact AUMID, never replay private arguments.
            CpuLaunch.Launch(packaged ? target.Key : image,String.Empty);
        }
    }
}
