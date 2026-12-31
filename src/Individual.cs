using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DailyAppGPU
{
    public sealed class AppRecord
    {
        public string Key,Label,Original,Written,BeforeAcceleration,AfterAcceleration;
        public bool Added;
        internal bool Changed { get { return Written!=null || AfterAcceleration!=null; } }
        internal bool Valid()
        {
            if(!AppCatalog.Valid(Key) || String.IsNullOrWhiteSpace(Label) || Label.Length>512) return false;
            if(Written!=null)
            {
                string token=Individual.TokenIn(Written);
                if(token==null || Written!=Individual.ReplaceGpu(Original,token)) return false;
            }
            else if(Original!=null) return false;
            if(AfterAcceleration==null) return BeforeAcceleration==null;
            string[] valid={"on","off","default"};
            return Browsers.Index(Key)>=0 && valid.Contains(AfterAcceleration) && valid.Contains(BeforeAcceleration);
        }
    }

    public sealed class AppBook
    {
        public int Format=1;
        public List<AppRecord> Items=new List<AppRecord>();
        internal AppRecord Find(string key)
        {
            return Items.FirstOrDefault(x=>String.Equals(x.Key,key,StringComparison.OrdinalIgnoreCase));
        }
        internal void Check()
        {
            if(Format!=1 || Items==null || Items.Any(x=>x==null || !x.Valid()) ||
                Items.GroupBy(x=>x.Key,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
                throw new InvalidDataException("アプリ別設定の履歴が正しくありません。設定を変更しません。");
        }
    }

    internal sealed class Individual
    {
        internal const string Windows="GpuPreference=0;", Cpu="CPU";
        static readonly Regex GpuFlag=new Regex(@"^\s*(?:GpuPreference|SpecificAdapter)\s*=",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static readonly Regex AdapterToken=new Regex(
            @"^SpecificAdapter=[0-9A-F]{1,4}&[0-9A-F]{1,4}&[0-9A-F]{1,8};GpuPreference=1073741824;\z");
        readonly string file,registryPath;
        readonly Func<int,BrowserState> readBrowser;
        readonly Action<int> checkBrowser;
        internal Individual(string root) : this(root,Automation.RegistryPath,Browsers.Read,Browsers.CheckClosed) {}
        internal Individual(string root,string registry,Func<int,BrowserState> read,Action<int> check)
        {
            file=Path.Combine(root,"AppModes.json");
            registryPath=registry;
            readBrowser=read;
            checkBrowser=check;
        }

        internal AppBook Load()
        {
            if(!File.Exists(file)) return new AppBook();
            var book=new JavaScriptSerializer().Deserialize<AppBook>(File.ReadAllText(file));
            if(book==null) throw new InvalidDataException("アプリ別設定の履歴を読めません。");
            book.Check();
            return book;
        }
        void Save(AppBook book)
        {
            book.Items.RemoveAll(x=>!x.Added && !x.Changed);
            book.Check();
            Schedule.SaveJson(file,book);
        }
        static string[] Parts(string value)
        {
            return (value??"").Split(new[]{';'},StringSplitOptions.RemoveEmptyEntries);
        }
        internal static string TokenIn(string value)
        {
            string token=String.Concat(Parts(value).Where(x=>GpuFlag.IsMatch(x)).Select(x=>x+";"));
            return token==Windows || AdapterToken.IsMatch(token) ? token : null;
        }
        internal static string ReplaceGpu(string before,string token)
        {
            if(token==null || (token!=Windows && !AdapterToken.IsMatch(token)))
                throw new InvalidDataException("選択した GPU が正しくありません。");
            return String.Concat(Parts(before).Where(x=>!GpuFlag.IsMatch(x)).Select(x=>x+";"))+token;
        }

        internal void Add(AppTarget app)
        {
            if(!AppCatalog.Available(app.Key)) throw new IOException("有効なローカル EXE またはストア アプリを選択してください。");
            var book=Load();
            if(book.Find(app.Key)!=null || Targets.All().Any(a=>a.Same(app.Key)))
                throw new InvalidOperationException("このアプリはすでに一覧にあります。");
            book.Items.Add(new AppRecord{Label=app.Label,Key=app.Key,Added=true});
            Save(book);
        }
        internal void Forget(string key)
        {
            var book=Load();
            var record=book.Find(key);
            if(record==null || !record.Added || record.Changed)
                throw new InvalidOperationException("設定を元に戻してから一覧から削除してください。");
            book.Items.Remove(record);
            Save(book);
        }

        static void StoreGpu(RegistryKey reg,string key,string expected,string next)
        {
            if(Rules.Read(reg,key)!=expected) throw Stale();
            if(next==null) reg.DeleteValue(key,false);
            else reg.SetValue(key,next,RegistryValueKind.String);
            if(Rules.Read(reg,key)!=next) throw new IOException("GPU 設定を確認できませんでした。");
        }
        static IOException Stale()
        {
            return new IOException("設定がほかで変更されました。一覧を更新して再度お試しください。");
        }

        // The caller holds the same per-user lock as the scheduled task. Only Save in
        // the interactive panel can overwrite an existing GPU preference.
        internal void Apply(AppTarget app,string token,string expected,string acceleration)
        {
            int browser=Browsers.Index(app.Key);
            bool cpu=token==Cpu;
            if(!AppCatalog.Valid(app.Key) || (cpu && (browser<0 || acceleration==null)))
                throw new InvalidOperationException("このアプリは指定した描画方式に対応していません。");
            var book=Load();
            var e=book.Find(app.Key);
            if(e==null)
            {
                e=new AppRecord{Key=app.Key,Label=app.Label};
                book.Items.Add(e);
            }
            using(var reg=Registry.CurrentUser.CreateSubKey(registryPath))
            {
                string old=Rules.Read(reg,app.Key);
                if(old!=expected) throw Stale();
                if(old=="GpuPreference=Preserve;") throw new InvalidDataException("既存の設定形式を変更できません。");
                string next=cpu ? old : ReplaceGpu(old,token);
                BrowserState state=null;
                string desired=null;
                if(browser>=0 && acceleration!=null)
                {
                    state=readBrowser(browser);
                    if(state.Setting!=acceleration) throw Stale();
                    desired=cpu ? "off" : state.Setting=="off" ?
                        (e.BeforeAcceleration=="default" && e.AfterAcceleration=="off" ? "default" : "on") : state.Setting;
                    if(desired!=state.Setting)
                    {
                        checkBrowser(browser);
                        if(e.AfterAcceleration!=state.Setting) e.BeforeAcceleration=state.Setting;
                        e.AfterAcceleration=desired;
                    }
                }
                if(old!=next)
                {
                    if(e.Written==null || e.Written!=old) e.Original=old;
                    e.Written=next;
                }
                if(next==old && (state==null || desired==state.Setting)) return;
                var previous=Load();
                Save(book); // Retain recovery values before either write.
                try
                {
                    if(state!=null && desired!=state.Setting) state.Write(desired,()=>checkBrowser(browser));
                    if(old!=next) StoreGpu(reg,app.Key,old,next);
                }
                catch
                {
                    // Keep the prior undo record if a stale file or a new browser process
                    // interrupted the edit before either change reached disk.
                    if(Rules.Read(reg,app.Key)==old && (state==null || readBrowser(browser).Setting==state.Setting))
                        Save(previous);
                    throw;
                }
            }
            // Returning to the baseline releases ownership.
            if(e.Written!=null && e.Written==e.Original) e.Written=e.Original=null;
            if(e.AfterAcceleration==e.BeforeAcceleration) e.AfterAcceleration=e.BeforeAcceleration=null;
            Save(book);
        }

        // Compare before undoing each part. A later edit in Windows or the browser wins.
        internal int Restore(string key)
        {
            var book=Load();
            var e=book.Find(key);
            if(e==null || !e.Changed) return 0;
            int count=0;
            if(e.AfterAcceleration!=null)
            {
                int index=Browsers.Index(e.Key);
                var state=readBrowser(index);
                if(state.Setting==e.AfterAcceleration)
                {
                    state.Write(e.BeforeAcceleration,()=>checkBrowser(index));
                    count++;
                }
            }
            if(e.Written!=null)
            {
                using(var reg=Registry.CurrentUser.OpenSubKey(registryPath,true))
                    if(reg!=null && Rules.Read(reg,e.Key)==e.Written)
                    {
                        StoreGpu(reg,e.Key,e.Written,e.Original);
                        count++;
                    }
            }
            e.Written=e.Original=e.BeforeAcceleration=e.AfterAcceleration=null;
            Save(book);
            return count;
        }

        // If a per-app override is layered on top of an automatic assignment, removing
        // automation should also drop the underlying automatic value from future undo.
        internal void Retire(Journal history)
        {
            var book=Load();
            bool changed=false;
            foreach(var entry in history.Entries)
            {
                var e=book.Find(entry.Key);
                if(e==null || e.Written==null || e.Original!=entry.Written) continue;
                e.Original=entry.Original;
                changed=true;
            }
            if(changed) Save(book);
        }
    }
}
