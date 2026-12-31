using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DailyAppGPU
{
    public class Adapter
    {
        public string Name, Id;
        public bool? Integrated;
        public string Kind { get { return !Integrated.HasValue ? "GPU" : Integrated.Value ? "内蔵 GPU" : "専用 GPU"; } }
        public override string ToString() { return Kind+"  ·  "+Name; }

        public static List<Adapter> Detect()
        {
            var devices = new List<Adapter>();
            using (var query = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_VideoController"))
            using (var rows = query.Get())
            foreach (ManagementObject row in rows)
            {
                if (Convert.ToInt32(row["ConfigManagerErrorCode"]) != 0) continue;
                var m = Regex.Match(Convert.ToString(row["PNPDeviceID"]),
                    @"^PCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})&SUBSYS_([0-9A-F]{8})(?:&|\\|$)",
                    RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                // Windows stores the three numeric fields in hexadecimal, without the PCI revision.
                string id = String.Join("&", new[] {1,2,3}.Select(i =>
                    UInt32.Parse(m.Groups[i].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                    .ToString("X", CultureInfo.InvariantCulture)));
                devices.Add(new Adapter {Name=Convert.ToString(row["Name"]), Id=id});
            }
            // Two physical devices can have identical IDs. Never guess in this case.
            return devices.Where(d => devices.Count(other => other.Id == d.Id) == 1)
                .OrderBy(d => d.Name).ToList();
        }
    }

    public class AppTarget
    {
        public string Label, Key;
        public AppTarget(string label, string key) { Label=label; Key=key; }
        public override string ToString() { return Label; }
        public bool Same(string key) { return String.Equals(Key,key,StringComparison.OrdinalIgnoreCase); }
    }

    internal static class Targets
    {
        static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        internal const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
        internal const string PackageId = Family + "!App";
        internal static readonly string Discord = Path.Combine(Local, "Discord");
        internal const string ClaudeId="Claude_pzs8sxrjxfjjc!Claude";
        internal const string TeamsId="MSTeams_8wekyb3d8bbwe!MSTeams";
        public static readonly string[] Labels = { "Google Chrome", "Discord", "Microsoft Edge", "ChatGPT", "Claude" };
        // Keep the scope of an existing automatic task unchanged after upgrading.
        internal static readonly string[] Automatic = Labels.Take(4).ToArray();

        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int GetPackagesByPackageFamily(string family, ref uint count,
            IntPtr names, ref uint length, IntPtr buffer);

        internal static bool Installed(string id)
        {
            uint count=0, length=0;
            int status=GetPackagesByPackageFamily(id.Split('!')[0],ref count,IntPtr.Zero,ref length,IntPtr.Zero);
            return (status==122 || status==0) && count>0;
        }

        internal static IEnumerable<AppTarget> BrowserLocations()
        {
            var dirs = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Local };
            foreach (string dir in dirs.Where(x => !String.IsNullOrEmpty(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                yield return new AppTarget(Labels[0], Path.Combine(dir, @"Google\Chrome\Application\chrome.exe"));
                yield return new AppTarget(Labels[2], Path.Combine(dir, @"Microsoft\Edge\Application\msedge.exe"));
            }
        }

        internal static bool Allowed(string key)
        {
            if (String.IsNullOrEmpty(key)) return false;
            return key==PackageId || BrowserLocations().Any(a =>
                String.Equals(a.Key,key,StringComparison.OrdinalIgnoreCase)) ||
                Regex.IsMatch(key, "^"+Regex.Escape(Discord)+@"\\app-[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?\\Discord\.exe\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        static bool Matches(AppTarget t)
        {
            if (!File.Exists(t.Key) || (File.GetAttributes(t.Key)&FileAttributes.ReparsePoint)!=0) return false;
            var info=FileVersionInfo.GetVersionInfo(t.Key);
            if (info.ProductName!=t.Label) return false;
            if (t.Label==Labels[0]) return info.CompanyName=="Google LLC" || info.CompanyName=="Google Inc.";
            if (t.Label==Labels[1]) return info.CompanyName=="Discord Inc." || info.CompanyName=="Discord Inc";
            return t.Label==Labels[2] && info.CompanyName=="Microsoft Corporation";
        }

        internal static string LatestDiscord(string root, Func<string,bool> complete)
        {
            if (!Directory.Exists(root)) return null;
            return new DirectoryInfo(root).GetDirectories("app-*")
                .Where(d => (d.Attributes&FileAttributes.ReparsePoint)==0 &&
                    Regex.IsMatch(d.Name,@"^app-[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?$"))
                .Select(d => {Version v; return new {Valid=Version.TryParse(d.Name.Substring(4),out v),
                    Version=v, File=Path.Combine(d.FullName,"Discord.exe")};})
                .Where(x => x.Valid).OrderByDescending(x => x.Version)
                .Select(x => x.File).FirstOrDefault(complete);
        }

        internal static List<AppTarget> Find()
        {
            var apps=BrowserLocations().Where(Matches).ToList();
            string file=LatestDiscord(Discord, path => Matches(new AppTarget(Labels[1],path)));
            if (file!=null) apps.Add(new AppTarget(Labels[1],file));
            if (Installed(PackageId)) apps.Add(new AppTarget(Labels[3],PackageId));
            return apps;
        }

        internal static List<AppTarget> All()
        {
            var apps=Find();
            if (Installed(ClaudeId)) apps.Add(new AppTarget("Claude",ClaudeId));
            if (Installed(TeamsId)) apps.Add(new AppTarget("Microsoft Teams",TeamsId));
            return apps.OrderBy(a=>Array.IndexOf(Labels,a.Label)<0 ? Labels.Length : Array.IndexOf(Labels,a.Label)).ToList();
        }
    }

    public class Entry
    {
        public string Key, Original, Written;
    }
    public class Journal
    {
        public int Format=1;
        public string Preference;
        public List<Entry> Entries=new List<Entry>();
        public void Check()
        {
            if (Format!=1 || Preference==null || !Regex.IsMatch(Preference,
                @"^SpecificAdapter=[A-F0-9]{1,4}&[A-F0-9]{1,4}&[A-F0-9]{1,8};GpuPreference=1073741824;\z") ||
                Entries==null || Entries.Any(e => e==null || !Targets.Allowed(e.Key) ||
                    String.IsNullOrEmpty(e.Written) || e.Written!=Rules.Propose(e.Original,Preference)) ||
                Entries.GroupBy(e=>e.Key,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1))
                throw new InvalidDataException("変更履歴が一致しないため、GPU 設定を変更しません。");
        }
    }

    internal static class Rules
    {
        internal static string Token(string adapter)
        {
            return "SpecificAdapter="+adapter+";GpuPreference=1073741824;";
        }
        internal static string Propose(string before,string token)
        {
            // An explicit user preference always wins, even if it requests the system default.
            if (Regex.IsMatch(before??"", @"(?:^|;)\s*(?:GpuPreference|SpecificAdapter)\s*=",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return null;
            string prefix=before??"";
            if (prefix.Length>0 && !prefix.EndsWith(";",StringComparison.Ordinal)) prefix+=";";
            return prefix+token;
        }
        internal static string Read(RegistryKey settings,string key)
        {
            if (settings==null) return null;
            object raw=settings.GetValue(key,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw==null) return null;
            if (settings.GetValueKind(key)!=RegistryValueKind.String) return "GpuPreference=Preserve;";
            return (string)raw;
        }

        internal static int Apply(RegistryKey settings,List<AppTarget> apps,Journal log,Action<Journal> save)
        {
            log.Check();
            if (apps.Any(a=>!Targets.Allowed(a.Key))) throw new InvalidDataException("対象外のアプリです。");
            int count=0;
            foreach (var app in apps)
            {
                string key=app.Key;
                string old=Read(settings,key), next=Propose(old,log.Preference);
                if (next==null) continue;
                log.Entries.RemoveAll(e=>String.Equals(e.Key,key,StringComparison.OrdinalIgnoreCase));
                log.Entries.Add(new Entry{Key=key, Original=old, Written=next});
                save(log); // Commit recovery information before each registry edit.
                if (Read(settings,key)!=old) continue;
                settings.SetValue(key,next,RegistryValueKind.String);
                if (Read(settings,key)!=next) throw new IOException("GPU 設定を確認できませんでした。");
                count++;
            }
            return count;
        }

        internal static int Restore(RegistryKey settings,Journal log)
        {
            log.Check();
            int count=0;
            foreach (var entry in log.Entries)
            {
                if (Read(settings,entry.Key)!=entry.Written) continue;
                if (entry.Original==null) settings.DeleteValue(entry.Key,false);
                else settings.SetValue(entry.Key,entry.Original,RegistryValueKind.String);
                if (Read(settings,entry.Key)!=entry.Original) throw new IOException("GPU 設定を復元できませんでした。");
                count++;
            }
            return count;
        }
    }
}
