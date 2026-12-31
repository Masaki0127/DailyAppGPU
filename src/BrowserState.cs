using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DailyAppGPU
{
    // Only the stable browsers' standard user data directories are eligible. No path from
    // a shortcut, the app list or a journal is ever used to locate a browser profile.
    internal static class Browsers
    {
        internal static int Index(string key)
        {
            var app=Targets.BrowserLocations().FirstOrDefault(a=>a.Same(key));
            return app==null ? -1 : Array.IndexOf(Targets.Labels,app.Label);
        }
        internal static BrowserState Read(int index)
        {
            if(index!=0 && index!=2) throw new ArgumentOutOfRangeException("index");
            string folder=index==0 ? @"Google\Chrome" : @"Microsoft\Edge";
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                folder,@"User Data\Local State");
            if(!File.Exists(path)) throw new IOException("ブラウザを一度起動して終了してください。標準の設定ファイルがありません。");
            return BrowserState.Open(path);
        }
        internal static void CheckPolicy(int index)
        {
            if(index!=0 && index!=2) throw new ArgumentOutOfRangeException("index");
            string policy=@"Software\Policies\"+(index==0 ? @"Google\Chrome" : @"Microsoft\Edge");
            foreach(var hive in new[]{Registry.LocalMachine,Registry.CurrentUser})
            using(var key=hive.OpenSubKey(policy))
                if(key!=null && (key.GetValue("HardwareAccelerationModeEnabled")!=null ||
                    key.GetValue("UserDataDir")!=null))
                    throw new InvalidOperationException("ブラウザの管理ポリシーがあるため、描画設定は変更できません。");
        }
        internal static void CheckClosed(int index)
        {
            CheckPolicy(index);
            if(CpuLaunch.Running(index))
                throw new InvalidOperationException(Targets.Labels[index]+
                    " が起動中です。作業を保存し、バックグラウンドも含めて完全に終了してから再度お試しください。");
        }
    }

    // A lossless edit of one boolean. Never reserialize the entire document: Chromium
    // stores unrelated 64-bit numbers, escapes, paths and other sensitive data here.
    internal sealed class BrowserState
    {
        const string Mode="hardware_acceleration_mode";
        const string Enabled="enabled";
        static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        static readonly Regex Literal=new Regex(@"\G(?:true|false|null|-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[Ee][+-]?[0-9]+)?)",
            RegexOptions.CultureInvariant);
        readonly string text,path;
        int pos;
        sealed class Member
        {
            public int Count,Open,Start,Value,End,Previous=-1,Next=-1;
            public bool Found;
        }
        readonly Member root=new Member(),mode=new Member();
        internal readonly string Setting;
        static InvalidDataException Invalid()
        {
            return new InvalidDataException("ブラウザの設定ファイルの形式を確認できません。ファイルを変更しません。");
        }
        internal static BrowserState Open(string path)
        {
            try
            {
                if(new FileInfo(path).Length>16*1024*1024 || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw Invalid();
                return new BrowserState(Utf8.GetString(File.ReadAllBytes(path)),path);
            }
            catch(DecoderFallbackException) { throw Invalid(); }
        }
        internal BrowserState(string json,string file=null)
        {
            text=json;
            path=file;
            if(text.Length>0 && text[0]=='\ufeff') pos++;
            Object(0,root,Mode);
            Space();
            if(pos!=text.Length) throw Invalid();
            Setting="default";
            if(mode.Found)
            {
                string value=text.Substring(mode.Value,mode.End-mode.Value);
                if(value!="false" && value!="true") throw Invalid();
                Setting=value=="false" ? "off" : "on";
            }
        }
        char Peek { get { return pos<text.Length ? text[pos] : '\0'; } }
        void Space() { while(Peek==' ' || Peek=='\n' || Peek=='\r' || Peek=='\t') pos++; }
        void Expect(char c) { if(Peek!=c) throw Invalid(); pos++; }
        void Quoted()
        {
            Expect('"');
            while(Peek!='"')
            {
                if(Peek<' ') throw Invalid();
                if(text[pos++]!='\\') continue;
                if(Peek=='u')
                {
                    pos++;
                    for(int i=0;i<4;i++) { if(!Uri.IsHexDigit(Peek)) throw Invalid(); pos++; }
                }
                else { if("\"\\/bfnrt".IndexOf(Peek)<0) throw Invalid(); pos++; }
            }
            pos++;
        }
        void Value(int depth)
        {
            if(depth>128) throw Invalid();
            if(Peek=='"') { Quoted(); return; }
            if(Peek=='{') { Object(depth,null,null); return; }
            if(Peek=='[')
            {
                pos++; Space();
                if(Peek!=']') while(true)
                {
                    Value(depth+1); Space();
                    if(Peek==']') break;
                    Expect(','); Space();
                }
                pos++; return;
            }
            var match=Literal.Match(text,pos);
            if(!match.Success) throw Invalid();
            pos+=match.Length;
        }
        void Object(int depth,Member field,string name)
        {
            Space(); Expect('{');
            if(field!=null) field.Open=pos;
            Space();
            int comma=-1;
            if(Peek!='}') while(true)
            {
                int start=pos;
                Quoted();
                bool target=false;
                if(field!=null)
                {
                    field.Count++;
                    string key=text.Substring(start+1,pos-start-2);
                    if(key.Contains("\\"))
                    {
                        try { key=new JavaScriptSerializer().Deserialize<string>(text.Substring(start,pos-start)); }
                        catch(ArgumentException) { throw Invalid(); }
                    }
                    target=key==name;
                }
                Space(); Expect(':'); Space();
                if(target)
                {
                    if(field.Found) throw Invalid();
                    field.Found=true;
                    field.Previous=comma;
                    field.Start=start;
                    field.Value=pos;
                    if(field==root) Object(depth+1,mode,Enabled);
                    else Value(depth+1);
                    field.End=pos;
                }
                else Value(depth+1);
                Space();
                if(Peek=='}') break;
                comma=pos;
                if(target) field.Next=comma;
                Expect(','); Space();
            }
            pos++;
        }
        string Insert(Member m,string pair)
        {
            return text.Insert(m.Open,pair+(m.Count>0 ? "," : ""));
        }
        internal string Edit(string next)
        {
            if(next==Setting) return text;
            if(next=="default")
            {
                var m=mode.Count==1 ? root : mode;
                int start=m.Previous<0 ? m.Start : m.Previous;
                int end=m.Previous<0 && m.Next>=0 ? m.Next+1 : m.End;
                return text.Remove(start,end-start);
            }
            if(next!="on" && next!="off") throw Invalid();
            string value=next=="on" ? "true" : "false";
            string pair="\""+Enabled+"\":"+value;
            if(!root.Found) return Insert(root,"\""+Mode+"\":{"+pair+"}");
            if(!mode.Found) return Insert(mode,pair);
            return text.Remove(mode.Value,mode.End-mode.Value).Insert(mode.Value,value);
        }
        internal void Write(string next,Action guard)
        {
            if(next==Setting) return;
            string changed=Edit(next);
            if(new BrowserState(changed).Setting!=next) throw Invalid();
            string temp=path+".DailyAppGPU."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                if(guard!=null) guard();
                File.WriteAllText(temp,changed,Utf8);
                if(guard!=null) guard();
                if(Open(path).text!=text)
                    throw new IOException("設定が更新されたため保存を中止しました。一覧を更新してください。");
                File.Replace(temp,path,null);
                if(Open(path).Setting!=next) throw new IOException("保存した描画設定を確認できませんでした。");
            }
            finally { if(File.Exists(temp)) File.Delete(temp); }
        }
    }
}
