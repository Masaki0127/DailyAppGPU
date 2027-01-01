using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DailyAppGPU
{
    // Both tabs share one list. The unattended task still uses only Targets.Find().
    internal static class AppCatalog
    {
        static readonly Regex Package=new Regex(@"^[A-Za-z0-9.-]{3,50}_[A-Za-z0-9]{13}![A-Za-z0-9.-]{1,64}\z");
        internal static bool Valid(string key)
        {
            if(String.IsNullOrWhiteSpace(key) || key.Length>2048) return false;
            if(Package.IsMatch(key)) return true;
            try
            {
                return Regex.IsMatch(key,@"^[A-Za-z]:\\") && !key.Substring(2).Contains(":") &&
                    key.IndexOfAny(new[]{'*','?','"','|','<','>'})<0 &&
                    key.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(key,Path.GetFullPath(key),StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetFileName(key).Equals("msedgewebview2.exe",StringComparison.OrdinalIgnoreCase);
            }
            catch(ArgumentException) { return false; }
            catch(IOException) { return false; }
            catch(NotSupportedException) { return false; }
        }
        internal static bool Available(string key)
        {
            if(!Valid(key)) return false;
            if(Package.IsMatch(key)) return Targets.Installed(key);
            return File.Exists(key);
        }
        internal static List<AppTarget> Merge(IEnumerable<AppTarget> detected,AppBook book)
        {
            var apps=new List<AppTarget>(detected);
            foreach(var saved in book.Items)
                if(!apps.Any(a=>a.Same(saved.Key))) apps.Add(new AppTarget(saved.Label,saved.Key));
            return apps;
        }
        internal static List<AppTarget> InstalledApps()
        {
            var list=new List<AppTarget>();
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true));
            dynamic folder=shell.NameSpace("shell:AppsFolder");
            try
            {
                foreach(dynamic item in folder.Items())
                {
                    try
                    {
                        string name=item.Name, id=item.Path;
                        string family=Convert.ToString(item.ExtendedProperty("System.AppUserModel.PackageFamilyName"));
                        if(String.IsNullOrEmpty(family))
                        {
                            id=Convert.ToString(item.ExtendedProperty("System.Link.TargetParsingPath"));
                            if(!String.IsNullOrEmpty(id)) id=Environment.ExpandEnvironmentVariables(id);
                        }
                        else if(!id.StartsWith(family+"!",StringComparison.OrdinalIgnoreCase)) continue;
                        if(!String.IsNullOrWhiteSpace(name) && Available(id) && !list.Any(a=>a.Same(id)))
                            list.Add(new AppTarget(name,id));
                    }
                    catch(COMException) { } // A broken shortcut must not hide other apps.
                    finally { Marshal.ReleaseComObject(item); }
                }
            }
            finally
            {
                if(folder!=null) Marshal.ReleaseComObject(folder);
                Marshal.ReleaseComObject(shell);
            }
            return list.OrderBy(a=>a.Label,StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
}
