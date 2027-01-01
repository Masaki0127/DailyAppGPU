using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DailyAppGPU
{
    static class Checks
    {
        static void Assert(bool ok,string check)
        {
            if(!ok) throw new Exception(check);
            Console.WriteLine("PASS  "+check);
        }

        [STAThread]
        public static int Main()
        {
            string id=Guid.NewGuid().ToString("N");
            string path=@"Software\DailyAppGPU.Tests-"+id;
            string folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"temp-"+id);
            string file=Path.Combine(folder,"journal.json");
            string[] versions={"app-1.0.98","app-1.0.100","app-1.0.101","app-test"};
            string token=Rules.Token("ABCD&1001&12345678");
            var journal=new Journal{Preference=token};
            Action<Journal> save=j=>Schedule.Save(file,j);
            try
            {
                Assert(CpuLaunch.Flag=="--disable-gpu" && CpuLaunch.Codes.Length==5 && Targets.Labels.Length==5 &&
                    CpuLaunch.Codes.All(c=>CpuLaunch.Parse(CpuLaunch.Args(c).Split(' '))==c),
                    "Fixed CPU shortcut codes and switch");
                Assert(CpuLaunch.Parse(new[]{"--cpu","other.exe"})==null &&
                    CpuLaunch.Parse(new[]{"--cpu","chrome","extra"})==null,"Unknown CPU targets and extra arguments rejected");
                foreach(string version in versions) Directory.CreateDirectory(Path.Combine(folder,version));
                string newest=Targets.LatestDiscord(folder,f=>!f.Contains("1.0.101"));
                Assert(newest==Path.Combine(folder,"app-1.0.100","Discord.exe"),"Numeric ordering and unfinished update");
                var discord=new AppTarget("Discord",Path.Combine(Targets.Discord,"app-1.0.100","Discord.exe"));
                var chrome=Targets.BrowserLocations().First();
                var edge=Targets.BrowserLocations().Skip(1).First();
                var chat=new AppTarget("ChatGPT",Targets.PackageId);
                var apps=new List<AppTarget>{discord,chrome,edge,chat};
                Assert(apps.All(a=>Targets.Allowed(a.Key)),"Four allowed app types");
                Assert(!Targets.Allowed(@"C:\Games\chrome.exe") && !Targets.Allowed(@"C:\ML\python.exe") &&
                    !Targets.Allowed(Targets.Family+"!Other") && !Targets.Allowed(@"C:\Path\msedgewebview2.exe"),
                    "Unrelated apps and shared WebView host excluded");
                Assert(Rules.Propose("gpupreference=0;",token)==null &&
                    Rules.Propose("AutoHDR=1;SpecificAdapter=1&2&3;",token)==null,"Manual settings preserved");
                using(var r=Registry.CurrentUser.CreateSubKey(path))
                {
                    r.SetValue(chrome.Key,"GpuPreference=2;");
                    r.SetValue(edge.Key,"AutoHDREnable=1;");
                    r.SetValue(chat.Key,token);
                    Assert(Rules.Apply(r,apps,journal,save)==2,"Only unset preferences changed");
                    Assert(Rules.Read(r,edge.Key)=="AutoHDREnable=1;"+token,"Unrelated flags retained");
                    Assert(Rules.Apply(r,apps,journal,save)==0 && journal.Entries.Count==2,"Second pass is idempotent");
                    var loaded=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Journal>(File.ReadAllText(file));
                    Assert(Rules.Restore(r,loaded)==2 && Rules.Read(r,discord.Key)==null &&
                        Rules.Read(r,edge.Key)=="AutoHDREnable=1;","Persisted journal restores both absent and existing values");
                    Rules.Apply(r,apps,journal,save);
                    r.SetValue(edge.Key,"GpuPreference=2;");
                    Assert(Rules.Restore(r,journal)==1 && Rules.Read(r,edge.Key)=="GpuPreference=2;" &&
                        Rules.Read(r,chrome.Key)=="GpuPreference=2;" && Rules.Read(r,chat.Key)==token,"User changes win at removal");
                    journal.Entries[0].Key=@"C:\Games\Game.exe";
                    bool blocked=false;
                    try { Rules.Restore(r,journal); } catch(InvalidDataException) { blocked=true; }
                    Assert(blocked,"Reject altered journal paths");
                }
                CheckModes(folder,path,chrome,edge,token);
                CheckClose(folder,chrome.Key,edge.Key);
                var ui=Program.CreateUi();
                try
                {
                    Assert(System.Windows.Media.RenderOptions.ProcessRenderMode==System.Windows.Interop.RenderMode.SoftwareOnly
                        && ui.Windows.Count==0,"DailyAppGPU selects CPU rendering before opening any WPF windows");
                }
                finally { ui.Shutdown(); }
                return 0;
            }
            catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally
            {
                Registry.CurrentUser.DeleteSubKey(path,false);
                if(File.Exists(file)) File.Delete(file);
                foreach(var name in new[]{"AppModes.json","Local State","Sample.exe","CloseActions.json","CpuCloseActions.json","AppxManifest.xml"})
                {
                    string testFile=Path.Combine(folder,name);
                    if(File.Exists(testFile)) File.Delete(testFile);
                }
                foreach (string version in versions)
                {
                    string d=Path.Combine(folder,version);
                    if(Directory.Exists(d)) Directory.Delete(d);
                }
                if(Directory.Exists(folder)) Directory.Delete(folder);
            }
        }
        static bool Fails<T>(Action a) where T:Exception
        {
            try { a(); return false; } catch(T) { return true; }
        }
        sealed class FakeApp : IRunningApp
        {
            public string Image { get { return @"C:\Apps\Sample.exe"; } }
            public string Log="";
            public bool Stubborn,Blocked;
            public long Birth=7;
            public Dictionary<int,long> Snapshot()
            {
                var active=new Dictionary<int,long>();
                if(Birth!=0) active[101]=Birth;
                return active;
            }
            public void Close(Dictionary<int,long> approved) {Log+="C"; if(!Stubborn) Birth=0;}
            public void Force(Dictionary<int,long> approved) {Log+="F"; if(!Blocked) Birth=0;}
            public void Restart() {Log+="R";}
            public bool Run(OnChange choice,Func<int,bool> confirm,Action save=null)
            {
                var flow=new ChangeFlow(this,ms=>Task.FromResult(0));
                return flow.Run(Snapshot(),choice,confirm,save??(()=>Log+="S")).GetAwaiter().GetResult();
            }
            public bool Cpu(OnChange choice,Func<int,bool> confirm)
            {
                var flow=new ChangeFlow(this,ms=>Task.FromResult(0));
                return flow.StartCpu(Snapshot(),choice,confirm,flag=>Log+="L"+flag).GetAwaiter().GetResult();
            }
        }
        static void CheckClose(string folder,string chrome,string edge)
        {
            var app=new FakeApp();
            Func<int,bool> never=n=>{ throw new Exception("unexpected request to force"); };
            Assert(!app.Run(OnChange.Ask,never) && app.Log=="","Cancel closes nothing and writes nothing");
            Assert(app.Run(OnChange.Restart,never) && app.Log=="CSR","Close, commit, restart in order");
            app=new FakeApp();
            Assert(app.Run(OnChange.LeaveClosed,never) && app.Log=="CS","Save and stay closed");
            app=new FakeApp{Birth=0};
            Assert(app.Run(OnChange.Restart,never) && app.Log=="S","Do not launch an idle app");
            app=new FakeApp{Stubborn=true};
            int prompts=0;
            Assert(!app.Run(OnChange.Restart,n=>{prompts++;return false;}) && app.Log=="C",
                "Declining force cancels the save and restart");
            app.Log="";
            Assert(app.Run(OnChange.Restart,n=>{prompts++;return n==1;}) && prompts==2 && app.Log=="CFSR",
                "Force approval is requested again for a remembered restart");
            app=new FakeApp{Stubborn=true,Blocked=true};
            Assert(Fails<InvalidOperationException>(()=>app.Run(OnChange.Restart,n=>true)) && app.Log=="CF",
                "A blocked forced exit prevents the commit");
            app=new FakeApp{Stubborn=true};
            Assert(Fails<InvalidOperationException>(()=>app.Run(OnChange.Restart,n=>{app.Birth++;return true;}))
                && app.Log=="C","PID replacement during the prompt aborts without force");
            app=new FakeApp{Stubborn=true};
            Assert(app.Run(OnChange.Restart,n=>{app.Birth=0;return true;}) && app.Log=="CSR",
                "No force if the app exited during the confirmation");
            app=new FakeApp();
            Assert(Fails<IOException>(()=>app.Run(OnChange.Restart,never,()=>{throw new IOException();})) &&
                app.Log=="C","Do not relaunch on failed save");
            app=new FakeApp();
            Assert(!app.Cpu(OnChange.Ask,never) && !app.Cpu(OnChange.LeaveClosed,never) && app.Log=="",
                "Running app needs explicit CPU restart approval");
            Assert(app.Cpu(OnChange.Restart,never) && app.Log=="CL--disable-gpu",
                "CPU restart closes before launching once with the CPU flag");
            app=new FakeApp{Birth=0};
            Assert(app.Cpu(OnChange.Ask,never) && app.Log=="L--disable-gpu",
                "Idle CPU target launches directly");
            app=new FakeApp();
            var flow=new ChangeFlow(app,ms=>Task.FromResult(0));
            Assert(Fails<ArgumentException>(()=>flow.StartCpu(app.Snapshot(),OnChange.Restart,never,
                flag=>app.Log+=flag,"--unknown").GetAwaiter().GetResult()) && app.Log=="",
                "Reject unsupported switches before closing any process");
            Assert(flow.StartCpu(app.Snapshot(),OnChange.Restart,never,
                flag=>app.Log+=flag,SteamClient.Flag).GetAwaiter().GetResult() && app.Log=="C-cef-disable-gpu",
                "Only the client UI switch is passed on Steam CPU launch");
            app=new FakeApp{Stubborn=true};
            Assert(!app.Cpu(OnChange.Restart,n=>false) && app.Log=="C",
                "CPU launch is cancelled when force is declined");
            app.Log="";
            Assert(app.Cpu(OnChange.Restart,n=>n==1) && app.Log=="CFL--disable-gpu",
                "CPU launch after a separately confirmed force");
            app=new FakeApp{Stubborn=true};
            Assert(Fails<InvalidOperationException>(()=>app.Cpu(OnChange.Restart,n=>{app.Birth++;return true;}))
                && app.Log=="C","No duplicate CPU launch on PID reuse");
            var rules=new CloseRules(folder);
            Assert(rules.For(chrome)==OnChange.Ask,"Ask by default");
            rules.Save(chrome,OnChange.Restart);
            var cpuRules=new CloseRules(folder,true);
            Assert(cpuRules.For(chrome)==OnChange.Ask,"Saved GPU choices do not authorize CPU launches");
            cpuRules.Save(Targets.ClaudeId,OnChange.Restart);
            Assert(new CloseRules(folder,true).For(Targets.ClaudeId)==OnChange.Restart &&
                rules.For(Targets.ClaudeId)==OnChange.Ask,"CPU restart consent is scoped to the app and operation");
            cpuRules.Save(Targets.ClaudeId,OnChange.Ask);
            Assert(cpuRules.For(Targets.ClaudeId)==OnChange.Ask,"Temporary CPU launch preference can be cleared");
            rules=new CloseRules(folder);
            Assert(rules.For(chrome.ToUpperInvariant())==OnChange.Restart && rules.For(edge)==OnChange.Ask,
                "Remember only this application, including across launches");
            rules.Save(edge,OnChange.LeaveClosed);
            rules.Save(chrome,OnChange.Ask);
            Assert(rules.For(edge)==OnChange.LeaveClosed && rules.For(chrome)==OnChange.Ask,
                "Reset one application without affecting another");
            File.WriteAllText(Path.Combine(folder,"CloseActions.json"),"not json");
            Assert(rules.For(chrome)==OnChange.Ask,"Damaged close preferences fall back to asking");
            Assert(!RunningApp.Eligible(chrome,chrome) && !RunningApp.Eligible(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),chrome),
                "Exclude self and Windows system processes");
            File.WriteAllText(Path.Combine(folder,"AppxManifest.xml"),"<Package><Applications>"+
                "<Application Id='Helper' Executable='tools\\helper.exe'/><Application Id='App' Executable='ui/Main.exe'/>"+
                "<Application Id='Invalid' Executable='..\\Other.exe'/></Applications></Package>");
            Assert(RunningApp.ManifestImage(folder,"App")==Path.Combine(folder,"ui","Main.exe") &&
                RunningApp.ManifestImage(folder,"Missing")==null && RunningApp.ManifestImage(folder,"Invalid")==null,
                "Only the selected manifest entry in the package is eligible");
        }
        static string CheckCpuList(AppBook book,AppTarget chrome,AppTarget manual)
        {
            var detected=new List<AppTarget>{chrome,new AppTarget("Microsoft Teams",Targets.TeamsId)};
            var choices=CpuChoice.Build(detected,book);
            Assert(choices.Select(x=>x.App.Key).SequenceEqual(AppCatalog.Merge(detected,book).Select(a=>a.Key))
                && choices.Count==3 && choices[1].Registered,"Both lists include Teams and the added EXE in the same order");
            var pick=choices.Single(x=>x.App.Same(manual.Key));
            Assert(pick.Available && pick.Option==CpuLaunch.Flag && pick.Code.StartsWith("app-") &&
                CpuLaunch.Parse(CpuLaunch.Args(pick.Code).Split(' '))==pick.Code &&
                CpuChoice.Resolve(choices,pick.Code,manual.Key)==pick,"Manual EXE selectable by ID without a raw path");
            Assert(Fails<InvalidOperationException>(()=>CpuChoice.Resolve(choices,pick.Code,chrome.Key)) &&
                CpuLaunch.Parse(new[]{"--cpu",manual.Key})==null && CpuLaunch.Parse(new[]{"--cpu",pick.Code+"\n"})==null,
                "Reject mismatched selections, raw paths and malformed shortcut IDs");
            var saved=book.Find(manual.Key);
            saved.Label=chrome.Label;
            saved.Key=saved.Key.ToUpperInvariant();
            book.Items.Add(new AppRecord{Added=true,Label="Other",Key=Targets.ClaudeId});
            book.Items.Reverse();
            choices=CpuChoice.Build(detected,book);
            Assert(choices[0].Code=="chrome" && choices.Last().Code==pick.Code &&
                choices.Last().ToString()!=choices[0].ToString() && choices[2].Registered,
                "A same-name EXE cannot take over built-in shortcuts and keeps its own ID across reordering");
            detected.Add(manual);
            Assert(CpuChoice.Build(detected,book).Count==4,"Automatic detection does not duplicate a manual record");
            detected.Remove(manual);
            saved.Added=false;
            Assert(!CpuChoice.Build(detected,book).Last().Available,"History alone does not authorize an executable");
            saved.Added=true;
            saved.Key=Path.Combine(Path.GetDirectoryName(manual.Key),"Missing.exe");
            Assert(!CpuChoice.Build(detected,book).Last().Available,"Missing manual apps cannot launch");
            var file=CpuLaunch.LinkFile(@"..\sub/folder:app");
            Assert(Path.GetFileName(file)==file && file.EndsWith(" (CPU).lnk"),"Shortcut names cannot escape the destination");
            return pick.Code;
        }
        static void CheckModes(string folder,string path,AppTarget chrome,AppTarget edge,string token)
        {
            const string mode="\"hardware_acceleration_mode\":";
            const string off="{\"enabled\":false}";
            string[] examples={
                "{}","{\"one\":1}","{\"nested\":{"+mode+off+"},\"large\":12345678901234567890123}",
                "{\"hardware_acceleration_mode_previous\":true,\"str\":\"{\\\"mode\\\"}\",\"arr\":[-1.8e+3,null,true]}",
                "{"+mode+"{\"other\":1}}"
            };
            foreach(string source in examples)
            {
                var state=new BrowserState(source);
                var changed=new BrowserState(state.Edit("off"));
                Assert(state.Setting=="default" && changed.Setting=="off" && changed.Edit("default")==source,
                    "Exact round trip of browser setting, length "+source.Length);
            }
            var existing=new BrowserState("{"+mode+"{\"other\":0,\"enabled\":true,\"end\":42}}");
            Assert(existing.Setting=="on" && new BrowserState(existing.Edit("off")).Edit("default")==
                "{"+mode+"{\"other\":0,\"end\":42}}","Preserve sibling fields when dropping enabled");
            Assert(new BrowserState("{\"hardware_acceleration_mo\\u0064e\":{\"enabl\\u0065d\":false}}").Setting=="off",
                "Escaped JSON properties supported");
            Assert(new BrowserState("{\"x\":1,"+mode+off+"}").Edit("default")=="{\"x\":1}" &&
                new BrowserState("{"+mode+off+",\"x\":1}").Edit("default")=="{\"x\":1}",
                "Remove the first or last property with its comma");
            string[] invalid={"{","null","[]","{}{}","{\"a\":1,}","{\"b\":true, }",
                "{"+mode+"true}","{"+mode+"{\"enabled\":0}}","{"+mode+off+","+mode+off+"}",
                "{"+mode+"{\"enabled\":false,\"enabled\":true}}","{\"bad\":01}"};
            Assert(invalid.All(x=>Fails<InvalidDataException>(()=>new BrowserState(x))),"Corrupt or ambiguous settings rejected");
            string statePath=Path.Combine(folder,"Local State");
            File.WriteAllText(statePath,"{}");
            var stale=BrowserState.Open(statePath);
            File.WriteAllText(statePath,examples[2]);
            Assert(Fails<IOException>(()=>stale.Write("off",null)) && File.ReadAllText(statePath)==examples[2],
                "Concurrent browser writes win");
            bool running=true;
            var store=new Individual(folder,path,i=>BrowserState.Open(statePath),
                i=>{ if(running) throw new InvalidOperationException(); });
            var claude=new AppTarget("Claude",Targets.ClaudeId);
            Assert(AppCatalog.Valid(claude.Key) && AppCatalog.Valid(Targets.TeamsId) && !Targets.Allowed(claude.Key)
                && !Targets.Allowed(Targets.TeamsId) && !Targets.Automatic.Contains("Claude"),
                "Claude and Teams are explicit choices only");
            Assert(!AppCatalog.Valid(@"..\Example.exe") && !AppCatalog.Valid(@"C:\temp\..\app.exe") &&
                !AppCatalog.Valid(@"\\host\example.exe") && !AppCatalog.Valid("app.cmd") &&
                !AppCatalog.Valid("DirectXUserGlobalSettings") && !AppCatalog.Valid(@"C:\test\msedgewebview2.exe"),
                "Invalid, network and global keys rejected");
            Assert(Browsers.Index(chrome.Key)==0 && Browsers.Index(edge.Key)==2 &&
                Browsers.Index(@"C:\Games\chrome.exe")==-1 && Browsers.Index(claude.Key)==-1,"Browser setting paths are fixed");
            using(var reg=Registry.CurrentUser.CreateSubKey(path))
            {
                string orig="AutoHDREnable=1;GpuPreference=2;Other=Keep;";
                reg.SetValue(chrome.Key,orig);
                Assert(Fails<InvalidOperationException>(()=>store.Apply(chrome,Individual.Cpu,orig,"default")) &&
                    File.ReadAllText(statePath)==examples[2] && store.Load().Items.Count==0,"Running browser blocks edit");
                running=false;
                store.Apply(chrome,Individual.Cpu,orig,"default");
                Assert(BrowserState.Open(statePath).Setting=="off" && Rules.Read(reg,chrome.Key)==orig,
                    "CPU mode persists without changing the GPU selection");
                string data=File.ReadAllText(Path.Combine(folder,"AppModes.json"));
                Assert(!data.Contains("nested") && !data.Contains("large"),"Journal does not copy browser data");
                Assert(store.Restore(chrome.Key)==1 && File.ReadAllText(statePath)==examples[2],"Undo removes only the injected preference");
                store.Apply(chrome,Individual.Cpu,orig,"default");
                store.Apply(chrome,token,orig,"off");
                string assigned=Rules.Read(reg,chrome.Key);
                Assert(assigned=="AutoHDREnable=1;Other=Keep;"+token && BrowserState.Open(statePath).Setting=="default",
                    "Switch CPU to GPU, retaining unrelated Windows flags");
                store.Apply(chrome,Individual.Windows,assigned,"default");
                Assert(Rules.Read(reg,chrome.Key)=="AutoHDREnable=1;Other=Keep;GpuPreference=0;" &&
                    Rules.Propose(Rules.Read(reg,chrome.Key),token)==null,"Explicit Windows mode survives automation");
                Assert(store.Restore(chrome.Key)==1 && Rules.Read(reg,chrome.Key)==orig,
                    "Undo multiple mode changes restores the initial value");
                Assert(Fails<InvalidOperationException>(()=>store.Apply(claude,Individual.Cpu,null,null)) &&
                    Rules.Read(reg,claude.Key)==null,"Unsupported persistent CPU mode blocked");
                store.Apply(claude,token,null,null);
                reg.SetValue(claude.Key,"GpuPreference=2;");
                Assert(store.Restore(claude.Key)==0 && Rules.Read(reg,claude.Key)=="GpuPreference=2;",
                    "Manual GPU change wins over restore");
                Assert(Fails<IOException>(()=>store.Apply(claude,token,null,null)),"Stale snapshot rejected");
                File.WriteAllText(statePath,"{"+mode+off+"}");
                reg.DeleteValue(edge.Key,false);
                store.Apply(edge,token,null,"off");
                Assert(BrowserState.Open(statePath).Setting=="on" && store.Restore(edge.Key)==2 &&
                    BrowserState.Open(statePath).Setting=="off" && Rules.Read(reg,edge.Key)==null,
                    "Original browser off state restored alongside GPU assignment");
                store.Apply(edge,token,null,"off");
                File.WriteAllText(statePath,"{}");
                Assert(store.Restore(edge.Key)==1 && File.ReadAllText(statePath)=="{}","Manual browser changes preserved");
                var history=new Journal{Preference=token};
                Rules.Apply(reg,new List<AppTarget>{edge},history,j=>{});
                store.Apply(edge,Individual.Windows,token,"default");
                store.Retire(history);
                Assert(Rules.Restore(reg,history)==0 && store.Restore(edge.Key)==1 && Rules.Read(reg,edge.Key)==null,
                    "Uninstall does not resurrect the automatic GPU preference");
                var manual=new AppTarget("Sample",Path.Combine(folder,"Sample.exe"));
                File.WriteAllText(manual.Key,"");
                store.Add(manual);
                Assert(store.Load().Find(manual.Key).Added && Rules.Read(reg,manual.Key)==null,"Adding an EXE has no GPU side effects");
                string manualCode=CheckCpuList(store.Load(),chrome,manual);
                store.Apply(manual,token,null,null);
                Assert(Fails<InvalidOperationException>(()=>store.Forget(manual.Key)) && store.Restore(manual.Key)==1,
                    "Remove cannot orphan applied changes");
                store.Forget(manual.Key);
                Assert(store.Load().Items.Count==0 && Rules.Read(reg,manual.Key)==null,"Manual app restored and removed");
                Assert(Fails<InvalidOperationException>(()=>CpuChoice.Resolve(
                    CpuChoice.Build(new List<AppTarget>{chrome},store.Load()),manualCode,null)),
                    "Removing an app invalidates its shortcut even if the EXE still exists");
                store.Apply(edge,token,null,null);
                Assert(store.Restore(edge.Key)==1 && File.ReadAllText(statePath)=="{}",
                    "Native GPU assignment still works when optional browser state is unavailable");
                int checks=0;
                var delayed=new Individual(folder,path,i=>BrowserState.Open(statePath),
                    i=>{ if(++checks==3) throw new InvalidOperationException(); });
                Assert(Fails<InvalidOperationException>(()=>delayed.Apply(edge,Individual.Cpu,null,"default")) &&
                    File.ReadAllText(statePath)=="{}" && store.Load().Items.Count==0,"Browser opening during save retains prior history");
            }
        }
    }
}
