using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace DailyAppGPU
{
    // A shortcut carries an opaque ID. Its target must still be installed and present
    // in the live catalog when the shortcut runs. Never interpret arguments as a path.
    internal sealed class CpuChoice
    {
        internal readonly AppTarget App;
        internal readonly string Code;
        internal readonly bool Registered;
        internal readonly int BuiltIn;
        readonly string display;
        public override string ToString() { return display; }

        CpuChoice(AppTarget app,int builtin,bool registered,bool duplicate)
        {
            App=app;
            BuiltIn=builtin;
            Registered=registered;
            Code=builtin>=0 ? CpuLaunch.Codes[builtin] : Id(app.Key);
            display=app.Label+(duplicate ? "  ·  "+app.Key : "");
        }
        static string Id(string key)
        {
            using(var sha=SHA256.Create())
                return "app-"+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key.ToUpperInvariant())))
                    .Replace("-","").ToLowerInvariant();
        }

        internal static List<CpuChoice> Build(List<AppTarget> detected,AppBook book)
        {
            book.Check();
            var apps=AppCatalog.Merge(detected,book);
            var result=new List<CpuChoice>();
            foreach(var app in apps)
            {
                bool known=detected.Any(a=>a.Same(app.Key));
                var saved=book.Find(app.Key);
                int index=known ? Array.IndexOf(Targets.Labels,app.Label) : -1;
                // Keep existing short codes for the first standard installation only.
                if(index>=0 && result.Any(x=>x.BuiltIn==index)) index=-1;
                bool duplicate=apps.Count(a=>String.Equals(a.Label,app.Label,StringComparison.OrdinalIgnoreCase))>1;
                result.Add(new CpuChoice(app,index,known || (saved!=null && saved.Added),duplicate));
            }
            return result;
        }
        internal static List<CpuChoice> All()
        {
            return Build(Targets.All(),new Individual(Automation.DataRoot).Load());
        }
        internal bool Available
        {
            get
            {
                if(!Registered || !AppCatalog.Available(App.Key)) return false;
                if(!Path.IsPathRooted(App.Key)) return true;
                try
                {
                    return RunningApp.Eligible(App.Key,System.Reflection.Assembly.GetExecutingAssembly().Location) &&
                        !App.Same(Path.Combine(Automation.DataRoot,"DailyAppGPU.exe")) &&
                        (File.GetAttributes(App.Key)&FileAttributes.ReparsePoint)==0;
                }
                catch(IOException) {return false;}
                catch(UnauthorizedAccessException) {return false;}
            }
        }
        internal static CpuChoice Resolve(IEnumerable<CpuChoice> choices,string code,string expected)
        {
            var picked=choices.SingleOrDefault(x=>x.Code==code);
            if(picked==null || !picked.Available || (expected!=null && !picked.App.Same(expected)))
                throw new InvalidOperationException("アプリが一覧から削除されたか、インストール先が変わりました。一覧を更新して再度お試しください。");
            return picked;
        }
        internal CpuChoice Recheck() {return Resolve(All(),Code,App.Key);}
        internal string Option { get {return SteamClient.Matches(App.Key) ? SteamClient.Flag : CpuLaunch.Flag;} }
    }

    internal static class SteamClient
    {
        // This switch addresses the Steam client's Chromium web views only.
        internal const string Flag="-cef-disable-gpu";
        const string PathKey=@"Software\Valve\Steam";

        internal static bool Matches(string path)
        {
            if(!String.Equals(Path.GetFileName(path),"steam.exe",StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                if(!File.Exists(path)) return false;
                var info=FileVersionInfo.GetVersionInfo(path);
                return info.ProductName=="Steam" && info.CompanyName=="Valve Corporation";
            }
            catch(IOException) {return false;}
            catch(UnauthorizedAccessException) {return false;}
        }
        internal static bool RegisteredClient(string path)
        {
            if(!Matches(path)) return false;
            using(var key=Registry.CurrentUser.OpenSubKey(PathKey))
            {
                var registered=key==null ? null : key.GetValue("SteamExe") as string;
                return registered!=null && String.Equals(registered.Replace('/','\\'),path,StringComparison.OrdinalIgnoreCase);
            }
        }
        internal static void CheckGames()
        {
            using(var key=Registry.CurrentUser.OpenSubKey(PathKey))
            {
                var id=key==null ? null : key.GetValue("RunningAppID");
                if(id!=null && Convert.ToInt64(id)!=0)
                    throw new InvalidOperationException("Steam がゲームを実行中のため、終了を中止しました。ゲームを終了してからお試しください。");
            }
        }
    }
}
