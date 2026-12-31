using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Microsoft.Win32;

namespace DailyAppGPU
{
    internal sealed class CloseDialog
    {
        internal readonly Window View;
        internal OnChange Choice { get; private set; }
        internal bool Remember { get { return Get<CheckBox>("Remember").IsChecked==true; } }
        T Get<T>(string name) where T:class {return (T)View.FindName(name);}

        internal CloseDialog(Window owner,string name,string path,int count,string change,string detail)
        {
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("CloseDialog.xaml"))
                View=(Window)XamlReader.Load(s);
            if(owner!=null)
            {
                View.Owner=owner;
                View.Resources=owner.Resources;
            }
            else
            {
                View.WindowStartupLocation=WindowStartupLocation.CenterScreen;
                View.ShowInTaskbar=true;
                using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                    View.Resources=((Window)XamlReader.Load(s)).Resources;
            }
            View.MaxHeight=Math.Max(300,SystemParameters.WorkArea.Height-32);
            Get<TextBlock>("Question").Text=name+" を終了しますか？";
            Get<TextBlock>("Count").Text="実行中  "+count+" プロセス";
            Get<TextBlock>("Change").Text=change;
            Get<TextBlock>("Detail").Text=detail;
            Get<TextBlock>("ImagePath").Text=path;
            Get<TextBlock>("ImagePath").ToolTip=path;
            Get<Button>("Restart").Click+=(s,e)=>Choose(OnChange.Restart);
            Get<Button>("LeaveClosed").Click+=(s,e)=>Choose(OnChange.LeaveClosed);
            View.Loaded+=(s,e)=>Get<Button>("Cancel").Focus();
        }
        internal void ForCpu(string label)
        {
            View.Title="CPU で一時起動";
            Get<TextBlock>("Question").Text=label+" を CPU 描画で再起動しますか？";
            Get<Button>("Restart").Content="終了して CPU 描画で再起動";
            Get<Button>("LeaveClosed").Visibility=Visibility.Collapsed;
            Grid.SetColumn(Get<Button>("Cancel"),0);
            Grid.SetColumnSpan(Get<Button>("Cancel"),3);
            Get<CheckBox>("Remember").Content="このアプリの CPU 一時起動では次回から確認しない";
            Get<TextBlock>("RememberHint").Text="CPU 用ショートカットにも適用されます。強制終了の前には毎回確認します。";
        }
        internal static bool ConfirmForce(Window owner,string label,string path,int count,bool cpu)
        {
            string text=label+" が終了していません。\n"+path+
                "\n\n残っている "+count+" プロセスを強制終了すると、未保存の作業が失われる可能性があります。"+
                "保存の確認画面がある場合は、先にそちらで保存してください。\n\n"+
                (cpu ? "強制終了して CPU 描画で起動しますか？" : "強制終了して変更を続けますか？")+
                "\n「いいえ」で中止します。";
            const string caption="強制終了の確認";
            var answer=owner==null ?
                MessageBox.Show(text,caption,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) :
                MessageBox.Show(owner,text,caption,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No);
            return answer==MessageBoxResult.Yes;
        }
        void Choose(OnChange action)
        {
            Choice=action;
            View.DialogResult=true;
        }
    }

    internal sealed partial class Panel
    {
        CloseRules closeRules;
        bool applying;
        void ConfigureChanges()
        {
            closeRules=new CloseRules(app.Job.Root);
            Get<Button>("SaveMode").Click+=async (s,e)=>await Change(false);
            Get<Button>("Revert").Click+=async (s,e)=>await Change(true);
            View.Closing+=(s,e)=>{if(applying) e.Cancel=true;};
            Get<Button>("AskAgain").Click+=(s,e)=>Guard(()=>{
                Locked(()=>closeRules.Save(current.App.Key,OnChange.Ask));
                ShowRule(current);
                Get<TextBlock>("Result").Text="次回から終了方法を確認します。";
            });
        }
        void ShowRule(Row row)
        {
            var action=closeRules.For(row.App.Key);
            Get<Border>("CloseRule").Visibility=action==OnChange.Ask ? Visibility.Collapsed : Visibility.Visible;
            Get<TextBlock>("CloseSummary").Text=action==OnChange.Restart ?
                "起動中は確認なしで終了・適用後に再起動" : "起動中は確認なしで終了・適用後は起動しない";
        }
        static bool SameRecord(AppRecord a,AppRecord b)
        {
            if(a==null || b==null) return a==b;
            return a.Written==b.Written && a.Original==b.Original && a.Added==b.Added &&
                a.BeforeAcceleration==b.BeforeAcceleration && a.AfterAcceleration==b.AfterAcceleration;
        }

        // Validate before asking anything to close. Check again under the shared settings
        // lock before writing, since a dialog or a pending save can take an arbitrary time.
        bool Preflight(Row row,string token,bool undo)
        {
            string key=row.App.Key;
            var entry=settings.Load().Find(key);
            string gpu;
            using(var reg=Registry.CurrentUser.OpenSubKey(Automation.RegistryPath)) gpu=Rules.Read(reg,key);
            if(!SameRecord(entry,row.Record) || gpu!=row.Value)
                throw new IOException("設定が変更されています。再検出してからもう一度お試しください。");
            if(!undo)
            {
                if(!AppCatalog.Available(key)) throw new IOException("アプリが見つかりません。再検出してください。");
                if(gpu=="GpuPreference=Preserve;") throw new InvalidDataException("この設定形式は変更できません。");
                if(token!=Individual.Cpu && token!=Individual.Windows && !Adapter.Detect().Any(a=>Rules.Token(a.Id)==token))
                    throw new InvalidOperationException("指定した GPU が見つかりません。");
            }
            if(undo && (entry==null || !entry.Changed)) throw new InvalidOperationException("復元する設定がありません。");
            if(row.Browser>=0 && (row.Acceleration!=null || (undo && entry.AfterAcceleration!=null)))
            {
                if(Browsers.Read(row.Browser).Setting!=row.Acceleration)
                    throw new IOException("ブラウザの設定が変更されました。再検出してください。");
                bool change=undo ? entry.AfterAcceleration==row.Acceleration : (token==Individual.Cpu)!=(row.Acceleration=="off");
                if(change) Browsers.CheckPolicy(row.Browser);
            }
            return !undo || (entry.Written!=null && entry.Written==gpu) ||
                (entry.AfterAcceleration!=null && entry.AfterAcceleration==row.Acceleration);
        }

        async Task Change(bool undo)
        {
            if(applying || current==null || modes.SelectedIndex<0) return;
            var row=current;
            string token=tokens[modes.SelectedIndex];
            string key=row.App.Key;
            string change=Summary(row)+"  →  "+(undo?"変更前の設定":modes.SelectedItem.ToString());
            string info=undo ? "このアプリの個別設定を元に戻します。保存後に別の場所で変更した値は維持します。" :
                token==Individual.Cpu ? "標準の全プロファイルでグラフィック アクセラレーションをオフにします。Windows の優先 GPU は維持します。" :
                "このアプリの Windows の優先 GPU を変更します。"+(row.Acceleration=="off" ? "ブラウザのグラフィック アクセラレーションをオンにします。" : "");
            var content=(FrameworkElement)View.Content;
            var result=Get<TextBlock>("Result");
            var status=Get<TextBlock>("Status");
            string oldStatus=status.Text;
            try
            {
                bool hasChanges=false;
                Locked(()=>hasChanges=Preflight(row,token,undo));
                var process=new RunningApp(row.App);
                var initial=hasChanges ? process.Snapshot() : null;
                bool running=hasChanges && initial.Count>0;
                bool remember=false;
                OnChange choice=OnChange.LeaveClosed;
                if(running)
                {
                    choice=closeRules.For(key);
                    if(choice==OnChange.Ask)
                    {
                        var dialog=new CloseDialog(View,row.App.Label,process.Image,initial.Count,change,info);
                        if(dialog.View.ShowDialog()!=true || dialog.Choice==OnChange.Ask) return;
                        choice=dialog.Choice;
                        remember=dialog.Remember;
                    }
                }
                else if(!Confirm(row.App.Label+"\n"+key+"\n\n"+change+"\n\n"+info+
                    (undo ? "\n\n元に戻しますか？" : "\n\n設定を保存しますか？"))) return;

                applying=true;
                content.IsEnabled=false;
                status.Text=running ? "終了を待機中" : "適用中";
                result.Text=running ? row.App.Label+" の終了を待っています…" : "設定を適用しています…";
                int restored=0;
                Action commit=()=>Locked(()=>{
                    if(Preflight(row,token,undo)!=hasChanges)
                        throw new IOException("設定が変更されたため処理を中止しました。");
                    if(undo) restored=settings.Restore(key);
                    else settings.Apply(row.App,token,row.Value,row.Acceleration);
                });
                if(running)
                {
                    bool done=await new ChangeFlow(process).Run(initial,choice,
                        count=>CloseDialog.ConfirmForce(View,row.App.Label,process.Image,count,false),commit);
                    if(!done) { result.Text="中止しました。設定は変更していません。";return; }
                    if(remember)
                    {
                        try { Locked(()=>closeRules.Save(key,choice)); }
                        catch(Exception ex)
                        {
                            throw new IOException("描画設定は適用されましたが、終了方法を記憶できませんでした。\n"+ex.Message,ex);
                        }
                    }
                }
                else commit();
                RefreshApps(key);
                result.Text=undo && restored==0 ? "外部で変更された設定を維持しました。" :
                    (undo ? "元に戻しました。" : "保存しました。")+
                    (!running ? "次回の起動から反映されます。" :
                        choice==OnChange.Restart ? "再起動を要求しました。" : "アプリは終了したままです。");
            }
            catch(Exception ex)
            {
                MessageBox.Show(View,ex.Message,"操作を完了できませんでした",MessageBoxButton.OK,MessageBoxImage.Warning);
                Guard(()=>RefreshApps(key));
            }
            finally
            {
                applying=false;
                content.IsEnabled=true;
                if(status.Text=="終了を待機中" || status.Text=="適用中") status.Text=oldStatus;
            }
        }
    }
}
