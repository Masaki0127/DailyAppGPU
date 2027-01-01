using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Globalization;
using System.Reflection;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DailyAppGPU
{
    internal sealed class Schedule
    {
        internal readonly string Root, Name, Exe, History;
        internal readonly string Source=Assembly.GetExecutingAssembly().Location;
        internal readonly dynamic Folder;
        readonly dynamic service;
        readonly string sid=WindowsIdentity.GetCurrent().User.Value;

        internal Schedule(string root,string name)
        {
            Root=root;
            Name=name;
            Exe=Path.Combine(Root,"DailyAppGPU.exe");
            History=Path.Combine(Root,"Managed-preferences.json");
            service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
            service.Connect();
            Folder=service.GetFolder("\\");
        }
        static bool Equal(string a,string b) {return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}

        public dynamic Get(out bool legacy)
        {
            legacy=false;
            dynamic task;
            try {task=Folder.GetTask(Name);}
            catch (Exception ex)
            {
                if (ex.HResult==unchecked((int)0x80070002)) return null;
                throw;
            }
            dynamic definition=task.Definition;
            if (definition.Actions.Count==1 && Equal((string)definition.RegistrationInfo.URI,"\\"+Name)
                && (int)definition.Principal.RunLevel==0 && (int)definition.Principal.LogonType==3)
            {
                dynamic action=definition.Actions[1];
                string program=action.Path, parameters=action.Arguments;
                if (Equal(program,Exe) && parameters=="--sync") return task;
                string powershell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
                string oldFile=Path.Combine(Root,"DailyAppGPU.ps1");
                if (Equal(program,powershell) && Equal(parameters,
                    "-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File \""+oldFile+"\" -Mode Apply"))
                {
                    legacy=true;
                    return task;
                }
            }
            throw new InvalidOperationException("同名の別タスクがあるため操作を中止しました。");
        }

        public void Register()
        {
            dynamic task=service.NewTask(0);
            task.RegistrationInfo.Author=WindowsIdentity.GetCurrent().Name;
            task.RegistrationInfo.URI="\\"+Name;
            task.RegistrationInfo.Description="Chrome、Discord、Edge、ChatGPT の未指定の優先 GPU を設定します。";
            task.Principal.UserId=sid;
            task.Principal.LogonType=3; // interactive user, no stored password
            task.Principal.RunLevel=0;
            task.Settings.Enabled=true;
            task.Settings.Hidden=false;
            task.Settings.DisallowStartIfOnBatteries=false;
            task.Settings.StopIfGoingOnBatteries=false;
            task.Settings.WakeToRun=false;
            task.Settings.MultipleInstances=2;
            task.Settings.StartWhenAvailable=false;
            task.Settings.ExecutionTimeLimit="PT2M";
            task.Settings.Priority=8;
            task.Settings.AllowDemandStart=true;
            dynamic first=task.Triggers.Create(9);
            first.UserId=sid;
            first.Enabled=true;
            dynamic repeat=task.Triggers.Create(1);
            repeat.StartBoundary=DateTime.Now.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ss",CultureInfo.InvariantCulture);
            repeat.Repetition.Interval="PT1H";
            repeat.Enabled=true;
            dynamic exec=task.Actions.Create(0);
            exec.Path=Exe;
            exec.Arguments="--sync";
            exec.WorkingDirectory=Root;
            Folder.RegisterTaskDefinition(Name,task,2,sid,null,3,null); // create, never replace
        }

        public string LogPath(bool legacy)
        {
            return legacy ? Path.Combine(Root,"Changes.json") : History;
        }
        public static void Save(string path,Journal log)
        {
            log.Check();
            SaveJson(path,log);
        }
        internal static void SaveJson(string path,object log)
        {
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,new JavaScriptSerializer().Serialize(log),new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        public Journal Load(bool legacy)
        {
            string path=LogPath(legacy);
            if (legacy && !File.Exists(path)) return null;
            if (!File.Exists(path)) throw new InvalidDataException("復元用の履歴ファイルがありません。");
            var log=new JavaScriptSerializer().Deserialize<Journal>(File.ReadAllText(path));
            if(log==null) throw new InvalidDataException("変更履歴が読めません。");
            log.Check();
            return log;
        }
        public FileStream Acquire()
        {
            return File.Open(Path.Combine(Root,"Run.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        }

        // Upgrade only binaries shipped in previous public releases, on user request.
        internal bool HasOldCopy()
        {
            if(Equal(Source,Exe) || !File.Exists(Exe) || new FileInfo(Exe).Length>1024*1024 ||
                (File.GetAttributes(Exe)&FileAttributes.ReparsePoint)!=0) return false;
            using(var sha=SHA256.Create())
            using(var input=File.OpenRead(Exe))
            {
                string hash=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
                return hash=="AA91414EEC12CC86F4BE514AA79E774BFFC04AA84F264E2E27C230D1005F6657" ||
                    hash=="D63794AB348A0DFDD5A51973C138936F4AFD6FDA18D84EFDCABA93D761C887CC" ||
                    hash=="F0F4113BEDD3BE082533F05670973F002C75342137B0D72CF40D4D9AA860171F" ||
                    hash=="9B5C44E0B583CDFA68587282C4DEEBE5829866DCEF4C12A6F8063442216D616C" ||
                    hash=="86BC3498981037DF6D4FBAD5A24F08828271AA60077D6C072212D117C2D628CB";
            }
        }
        internal void Upgrade()
        {
            using(Acquire())
            {
                if(!HasOldCopy()) throw new IOException("保存されている旧版を確認できません。");
                string temp=Exe+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    File.Copy(Source,temp,false);
                    if(!HasOldCopy()) throw new IOException("保存先が変更されました。");
                    File.Replace(temp,Exe,null);
                }
                finally { if(File.Exists(temp)) File.Delete(temp); }
            }
        }

        public void PrepareFile()
        {
            if (Equal(Source,Exe)) return;
            if (File.Exists(Exe))
            {
                if(HasOldCopy()) throw new IOException("先に「保存済みの旧版を更新」を押してください。");
                if (!File.ReadAllBytes(Source).SequenceEqual(File.ReadAllBytes(Exe)))
                    throw new IOException("保存先に別の実行ファイルがあります。ファイルを確認してください。\n"+Exe);
                return;
            }
            File.Copy(Source,Exe,false);
        }
    }

    internal sealed class Automation
    {
        internal readonly Schedule Job;
        internal const string RegistryPath=@"Software\Microsoft\DirectX\UserGpuPreferences";
        internal static readonly string DataRoot=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DailyAppGPU");
        internal Automation()
        {
            Job=new Schedule(DataRoot,"DailyAppGPU-"+Environment.UserName);
        }

        internal int Sync()
        {
            if (!String.Equals(Job.Source,Job.Exe,StringComparison.OrdinalIgnoreCase)) return 2;
            using (Job.Acquire())
            {
                bool old;
                dynamic task=Job.Get(out old);
                if (task==null || old || !task.Enabled) return 3;
                Journal log=Job.Load(false);
                if (Adapter.Detect().Count(a=>Rules.Token(a.Id)==log.Preference)!=1) return 4;
                var apps=Targets.Find();
                using (var reg=Registry.CurrentUser.CreateSubKey(RegistryPath))
                    Rules.Apply(reg,apps,log,l=>Schedule.Save(Job.History,l));
            }
            return 0;
        }

        internal void Install(Adapter selected)
        {
            if(selected==null || Adapter.Detect().Count(d=>d.Id==selected.Id)!=1)
                throw new InvalidOperationException("指定された GPU が見つかりません。");
            Directory.CreateDirectory(Job.Root);
            using(Job.Acquire())
            {
                bool legacy;
                if(Job.Get(out legacy)!=null) throw new InvalidOperationException("既存のタスクがあります。");
                if(File.Exists(Job.History))
                {
                    var previous=Job.Load(false);
                    using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath))
                        if(previous.Entries.Any(e=>Rules.Read(key,e.Key)==e.Written))
                            throw new InvalidOperationException("前回の設定が残っています。先に「解除」を選択してください。");
                }
                Job.PrepareFile();
                var log=new Journal { Preference=Rules.Token(selected.Id) };
                Schedule.Save(Job.History,log);
                Job.Register();
                using (var reg=Registry.CurrentUser.CreateSubKey(RegistryPath))
                    Rules.Apply(reg,Targets.Find(),log,l=>Schedule.Save(Job.History,l));
            }
        }

        internal int Remove()
        {
            using(Job.Acquire())
            {
                bool legacy;
                dynamic task=Job.Get(out legacy);
                var log=Job.Load(legacy);
                if(task!=null) task.Enabled=false;
                int count=0;
                if(log!=null)
                {
                    new Individual(Job.Root).Retire(log);
                    using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath,true))
                        if(key!=null) count=Rules.Restore(key,log);
                }
                if(task!=null) Job.Folder.DeleteTask(Job.Name,0);
                if(!legacy && File.Exists(Job.History)) File.Delete(Job.History);
                return count;
            }
        }
    }
}
