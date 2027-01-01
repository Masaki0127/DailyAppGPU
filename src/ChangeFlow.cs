using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DailyAppGPU
{
    internal interface IRunningApp
    {
        string Image { get; }
        Dictionary<int,long> Snapshot();
        void Close(Dictionary<int,long> approved);
        void Force(Dictionary<int,long> approved);
        void Restart();
    }

    internal enum OnChange { Ask,Restart,LeaveClosed }

    internal sealed class CloseRules
    {
        readonly string file;
        internal CloseRules(string dir,bool temporaryCpu=false)
        {
            file=Path.Combine(dir,temporaryCpu ? "CpuCloseActions.json" : "CloseActions.json");
        }
        Dictionary<string,string> Read()
        {
            if(File.Exists(file))
            {
                try
                {
                    var saved=new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(file));
                    if(saved!=null) return new Dictionary<string,string>(saved,StringComparer.OrdinalIgnoreCase);
                }
                catch(ArgumentException) {}
                catch(InvalidOperationException) {}
            }
            return new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        }
        internal OnChange For(string key)
        {
            string value;
            if(!Read().TryGetValue(key,out value)) return OnChange.Ask;
            return value=="restart" ? OnChange.Restart : value=="closed" ? OnChange.LeaveClosed : OnChange.Ask;
        }
        internal void Save(string key,OnChange action)
        {
            if(!AppCatalog.Valid(key)) throw new InvalidDataException("設定対象を確認できません。");
            var values=Read();
            if(action==OnChange.Restart) values[key]="restart";
            else if(action==OnChange.LeaveClosed) values[key]="closed";
            else if(!values.Remove(key)) return;
            Schedule.SaveJson(file,values);
        }
    }

    // Used for interactive changes and temporary CPU launches only. Force approval is never
    // part of OnChange or CloseRules and expires with this one call.
    internal sealed class ChangeFlow
    {
        readonly IRunningApp process;
        readonly Func<int,Task> delay;
        internal ChangeFlow(IRunningApp app) : this(app,ms=>Task.Delay(ms)) {}
        internal ChangeFlow(IRunningApp app,Func<int,Task> wait) { process=app; delay=wait; }

        static void RequireSubset(Dictionary<int,long> current,Dictionary<int,long> approved)
        {
            if(current.Any(x=>!approved.ContainsKey(x.Key) || approved[x.Key]!=x.Value))
                throw new InvalidOperationException("新しいプロセスが起動したため、変更を中止しました。再検出してからお試しください。");
        }
        async Task<Dictionary<int,long>> Wait(Dictionary<int,long> allowed,int attempts)
        {
            var left=process.Snapshot();
            for(int i=0;left.Count>0 && i<attempts;i++)
            {
                await delay(250);
                left=process.Snapshot();
            }
            RequireSubset(left,allowed);
            return left;
        }
        async Task<bool> Stop(Dictionary<int,long> initial,Func<int,bool> confirmForce)
        {
            var active=process.Snapshot();
            RequireSubset(active,initial);
            if(active.Count!=0)
            {
                process.Close(active);
                var left=await Wait(active,32);
                if(left.Count!=0)
                {
                    if(!confirmForce(left.Count)) return false;
                    var verified=process.Snapshot();
                    RequireSubset(verified,left);
                    if(verified.Count>0) process.Force(verified);
                    if((await Wait(verified,16)).Count!=0)
                        throw new InvalidOperationException("アプリの終了を確認できません。手動で終了してからお試しください。");
                }
            }
            if(process.Snapshot().Count!=0)
                throw new InvalidOperationException("アプリが再び起動したため、操作を中止しました。");
            return true;
        }
        internal async Task<bool> StartCpu(Dictionary<int,long> initial,OnChange choice,
            Func<int,bool> confirmForce,Action<string> launch,string flag=CpuLaunch.Flag)
        {
            if(flag!=CpuLaunch.Flag && flag!=SteamClient.Flag) throw new ArgumentException("flag");
            if(initial.Count>0 && choice!=OnChange.Restart) return false;
            if(!await Stop(initial,confirmForce)) return false;
            // Do not use Restart() here. That path intentionally launches without flags.
            launch(flag);
            return true;
        }
        internal async Task<bool> Run(Dictionary<int,long> initial,OnChange action,
            Func<int,bool> confirmForce,Action commit)
        {
            if(action==OnChange.Ask || !await Stop(initial,confirmForce)) return false;
            commit();
            if(initial.Count>0 && action==OnChange.Restart)
            {
                try { process.Restart(); }
                catch(Exception ex)
                {
                    throw new InvalidOperationException("設定は適用されましたが、アプリを再起動できませんでした。\n"+ex.Message,ex);
                }
            }
            return true;
        }
    }
}
