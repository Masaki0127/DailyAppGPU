using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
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
                Assert(CpuLaunch.Flag=="--disable-gpu" && CpuLaunch.Codes.Length==4 &&
                    Enumerable.Range(0,4).All(i=>CpuLaunch.Parse(CpuLaunch.Args(i).Split(' '))==i),
                    "Fixed CPU shortcut codes and switch");
                Assert(CpuLaunch.Parse(new[]{"--cpu","other.exe"})==-1 &&
                    CpuLaunch.Parse(new[]{"--cpu","chrome","extra"})==-1,"Unknown CPU targets and extra arguments rejected");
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
                return 0;
            }
            catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally
            {
                Registry.CurrentUser.DeleteSubKey(path,false);
                if(File.Exists(file)) File.Delete(file);
                foreach (string version in versions)
                {
                    string d=Path.Combine(folder,version);
                    if(Directory.Exists(d)) Directory.Delete(d);
                }
                if(Directory.Exists(folder)) Directory.Delete(folder);
            }
        }
    }
}