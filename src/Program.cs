using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly:AssemblyTitle("DailyAppGPU")]
[assembly:AssemblyProduct("DailyAppGPU")]
[assembly:AssemblyDescription("Per-user GPU preferences for selected Windows applications")]
[assembly:AssemblyVersion("1.3.1.0")]
[assembly:AssemblyFileVersion("1.3.1.0")]

namespace DailyAppGPU
{
    internal sealed partial class Panel
    {
        internal readonly Window View;
        readonly Automation app;
        readonly Button main,secondary,remove;
        readonly ComboBox gpu;
        readonly List<Adapter> devices;
        readonly DispatcherTimer timer=new DispatcherTimer();
        bool installed, suspended, orphan;

        internal Panel(Automation automation)
        {
            app=automation;
            using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                View=(Window)XamlReader.Load(s);
            Get<TextBlock>("BuildInfo").Text="v"+Assembly.GetExecutingAssembly().GetName().Version.ToString(3)+
                (RenderOptions.ProcessRenderMode==RenderMode.SoftwareOnly ? "   ·   本体は CPU 描画" : "");
            View.MaxHeight=Math.Max(360,SystemParameters.WorkArea.Height-24);
            main=Get<Button>("Main");
            secondary=Get<Button>("Secondary");
            remove=Get<Button>("Remove");
            gpu=Get<ComboBox>("Gpu");
            devices=Adapter.Detect();
            AdapterTypes.Describe(devices);
            gpu.Items.Add("使用する GPU を選択");
            foreach(var d in devices) gpu.Items.Add(d);
            gpu.SelectedIndex=0;
            gpu.SelectionChanged+=(s,e)=>Guard(Refresh);
            main.Click+=(s,e)=>Guard(Run);
            secondary.Click+=(s,e)=>Guard(Toggle);
            remove.Click+=(s,e)=>Guard(Remove);
            timer.Interval=TimeSpan.FromSeconds(1.5);
            timer.Tick+=(s,e)=>{timer.Stop();Guard(Refresh);};
            View.Closed+=(s,e)=>timer.Stop();
            ConfigureApps();
            var upgrade=Get<Button>("Upgrade");
            if(app.Job.HasOldCopy()) upgrade.Visibility=Visibility.Visible;
            upgrade.Click+=(s,e)=>Guard(()=>{
                if(!Confirm("自動設定やショートカットに使う旧版を更新しますか？\n"+app.Job.Exe+
                    "\n\n旧版の画面を閉じてから実行してください。アプリの設定やタスクは維持します。")) return;
                app.Job.Upgrade();
                upgrade.Visibility=Visibility.Collapsed;
                MessageBox.Show(View,"保存済みの実行ファイルを更新しました。","DailyAppGPU");
            });
            Get<Button>("AppTab").Click+=(s,e)=>Guard(()=>SwitchMode("App"));
            Get<Button>("GpuTab").Click+=(s,e)=>Guard(()=>SwitchMode("Gpu"));
            Get<Button>("CpuTab").Click+=(s,e)=>Guard(()=>SwitchMode("Cpu"));
            var choices=Get<ComboBox>("CpuApp");
            choices.SelectionChanged+=(s,e)=>Guard(UpdateCpu);
            Get<Button>("CpuReload").Click+=(s,e)=>Guard(()=>RefreshCpu(null));
            Get<Button>("CpuStart").Click+=async (s,e)=>{
                if(applying || choices.SelectedIndex<0) return;
                var content=(FrameworkElement)View.Content;
                var hint=Get<TextBlock>("CpuResult");
                try
                {
                    applying=true;
                    hint.Text="";
                    bool launched=await CpuLaunch.Start((CpuChoice)choices.SelectedItem,View,()=>{
                        content.IsEnabled=false;
                        hint.Text="アプリの終了を待っています…";
                    });
                    UpdateCpu();
                    hint.Text=launched ? "CPU 描画での起動を要求しました。" : "CPU での一時起動を中止しました。";
                }
                catch(Exception ex)
                {
                    hint.Text="";
                    MessageBox.Show(View,ex.Message,"CPU で一時起動",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                finally {content.IsEnabled=true; applying=false;}
            };
            Get<Button>("CpuAskAgain").Click+=(s,e)=>Guard(()=>{
                var target=((CpuChoice)choices.SelectedItem).App;
                Locked(()=>CpuLaunch.Rules.Save(target.Key,OnChange.Ask));
                UpdateCpu();
                Get<TextBlock>("CpuResult").Text="次回から終了前に確認します。";
            });
            Get<Button>("CpuSave").Click+=(s,e)=>Guard(()=> {
                if (!Confirm("デスクトップに CPU 描画用のショートカットを作成します。\n\n"+
                    "起動用の DailyAppGPU.exe を次の場所に保存します。\n"+app.Job.Root+
                    "\n\n通常のショートカットや自動設定タスクには変更を加えません。続行しますか？")) return;
                string path=CpuLaunch.Link(app.Job,(CpuChoice)choices.SelectedItem,
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                MessageBox.Show(View,"ショートカットを作成しました。\n"+path,"DailyAppGPU");
            });
            SwitchMode("App");
        }
        void SwitchMode(string tab)
        {
            timer.Stop();
            foreach(string name in new[]{"App","Gpu","Cpu"})
            {
                bool selected=name==tab;
                Get<StackPanel>(name+"Pane").Visibility=selected?Visibility.Visible:Visibility.Collapsed;
                var button=Get<Button>(name+"Tab");
                button.Background=Color(selected?"#D4EEE9":"#FFFFFF");
                button.BorderBrush=Color(selected?"#6CB0A5":"#CDDAE3");
                button.Foreground=Color(selected?"#07564F":"#435C70");
            }
            ((ScrollViewer)View.Content).ScrollToTop();
            if(tab=="App") RefreshApps(null);
            else if(tab=="Cpu")
            {
                timer.Stop();
                RefreshCpu(current==null ? null : current.App.Key);
                Get<TextBlock>("Status").Text="CPU 起動";
                Get<Border>("Pill").Background=Color("#E2EAF3");
            }
            else Refresh();
        }
        void RefreshCpu(string preferred)
        {
            var combo=Get<ComboBox>("CpuApp");
            var previous=combo.SelectedItem as CpuChoice;
            if(preferred==null && previous!=null) preferred=previous.App.Key;
            var choices=CpuChoice.All();
            combo.ItemsSource=choices;
            combo.SelectedItem=choices.FirstOrDefault(x=>x.App.Same(preferred)) ??
                choices.FirstOrDefault(x=>x.Available) ?? choices.FirstOrDefault();
            UpdateCpu();
        }
        void UpdateCpu()
        {
            var choice=Get<ComboBox>("CpuApp").SelectedItem as CpuChoice;
            bool found=choice!=null && choice.Available;
            string path=choice==null ? "" : choice.App.Key;
            Get<TextBlock>("CpuPath").Text=path;
            Get<TextBlock>("CpuPath").ToolTip=path;
            Get<TextBlock>("CpuResult").Text="";
            Get<Border>("CpuRule").Visibility=found && CpuLaunch.Rules.For(path)==OnChange.Restart
                ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("CpuStart").IsEnabled=found;
            Get<Button>("CpuSave").IsEnabled=found;
            string hint;
            if(choice==null) hint="「アプリ別設定」からアプリを追加してください。";
            else if(!found) hint="起動先が見つからないか、現在の登録では起動できません。「アプリ別設定」で登録先を確認してください。";
            else if(choice.BuiltIn==0 || choice.BuiltIn==2)
                hint="起動後、"+(choice.BuiltIn==0?"chrome://gpu":"edge://gpu")+" の Graphics Feature Status で描画方式を確認できます。";
            else if(choice.Option==SteamClient.Flag)
                hint="試験対応です。Steam のストアやライブラリに "+SteamClient.Flag+" を指定します。ゲームの GPU 設定は変更しません。ゲームを終了してからお使いください。";
            else hint="試験対応です。"+CpuLaunch.Flag+" を渡します。対応していないアプリでは無視されたり、起動に失敗したりする場合があります。";
            Get<TextBlock>("CpuHint").Text=hint;
        }
        T Get<T>(string name) where T:class {return (T)View.FindName(name);}
        static Brush Color(string s) {return (Brush)new BrushConverter().ConvertFromString(s);}
        void Guard(Action action)
        {
            try {action();}
            catch(Exception ex)
            {
                MessageBox.Show(View,ex.Message,"操作を完了できませんでした",MessageBoxButton.OK,MessageBoxImage.Warning);
                try {
                    if(Get<StackPanel>("AppPane").IsVisible) RefreshApps(null);
                    else if(Get<StackPanel>("CpuPane").IsVisible) UpdateCpu();
                    else Refresh();
                } catch { Get<Button>("SaveMode").IsEnabled=false; }
            }
        }
        void AddRow(string name,string desc, bool active, bool first)
        {
            var line=new DockPanel {LastChildFill=true};
            DockPanel.SetDock(line,Dock.Top);
            var status=new TextBlock {Text=desc,Foreground=Color(active?"#076859":"#607587"), FontSize=13,
                VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(status,Dock.Right);
            line.Children.Add(status);
            line.Children.Add(new TextBlock {Text=name, FontWeight=FontWeights.SemiBold});
            Get<StackPanel>("Rows").Children.Add(new Border {Child=line,Padding=new Thickness(0,9,0,9),
                BorderThickness=new Thickness(0,first?0:1,0,0),BorderBrush=Color("#E8EDF2")});
        }
        void Refresh()
        {
            bool old;
            dynamic job=app.Job.Get(out old);
            installed=job!=null;
            suspended=installed && !(bool)job.Enabled;
            bool busy=installed && ((int)job.State==2 || (int)job.State==4);
            orphan=!installed && File.Exists(app.Job.History);
            bool managed=installed||orphan;
            var history=managed ? app.Job.Load(old) : null;
            string token=history==null ? null : history.Preference;
            Adapter chosen=managed ? devices.FirstOrDefault(d=>Rules.Token(d.Id)==token) : gpu.SelectedItem as Adapter;
            if(chosen!=null) token=Rules.Token(chosen.Id);
            bool success=installed && !suspended && !busy && (int)job.LastTaskResult==0;
            bool needsCheck=installed && !suspended && !busy && !success && (int)job.LastTaskResult!=267011;
            Get<TextBlock>("Status").Text=orphan?"復元待ち":!installed?"設定前":suspended?"一時停止中":busy?"確認中":
                (needsCheck || (chosen==null && token!=null))?"要確認":"有効";
            Get<Border>("Pill").Background=Color(success && chosen!=null?"#CAF0E4":"#E2EAF3");
            gpu.Visibility=managed?Visibility.Collapsed:Visibility.Visible;
            var active=Get<TextBlock>("ActiveGpu");
            active.Visibility=managed?Visibility.Visible:Visibility.Collapsed;
            active.Text=chosen!=null?chosen.Name:(old && token==null?"既存の自動設定":"指定した GPU が見つかりません");
            Get<TextBlock>("GpuNote").Text=old?"既存の PowerShell 版を管理しています。新たなタスクは作成しません。":
                managed?"新しい指定は各アプリを再起動すると反映されます。":
                devices.Count<2?"識別できる GPU が 2 台以上必要です。":
                "外部 GPU の空きを増やすには、お使いの内蔵 GPU を選択してください。";
            var apps=Targets.Find();
            Get<StackPanel>("Rows").Children.Clear();
            int found=0;
            using (var key=Registry.CurrentUser.OpenSubKey(Automation.RegistryPath))
            {
                foreach(string name in Targets.Automatic)
                {
                    var values=apps.Where(a=>a.Label==name).Select(a=>Rules.Read(key,a.Key)).ToList();
                    if(values.Count>0) found++;
                    bool assigned=values.Count>0 && token!=null && values.All(v=>v!=null && v.Contains(token));
                    bool pending=values.Any(v=>Rules.Propose(v,"x")!=null);
                    string state=values.Count==0?"未検出":assigned?"指定済み":pending?(managed?"未指定":chosen==null?"検出済み":"設定予定"):"既存の指定を維持";
                    AddRow(name,state,assigned||pending,name==Targets.Labels[0]);
                }
            }
            Get<TextBlock>("Found").Text=found+" / "+Targets.Automatic.Length+" アプリを検出";
            remove.Visibility=managed?Visibility.Visible:Visibility.Collapsed;
            remove.IsEnabled=!busy;
            main.Content=!managed?"自動設定を開始":suspended?"再開":"今すぐ確認";
            main.IsEnabled=managed?(installed && !busy):(chosen!=null && devices.Count>=2);
            secondary.Content=installed?(suspended?"今すぐ確認":"一時停止"):"再検出";
            secondary.IsEnabled=!busy;
            secondary.Visibility=suspended?Visibility.Collapsed:Visibility.Visible;
            string info="サインイン時と 1 時間ごとに、未指定のアプリを確認します。";
            if (orphan) info="タスクがありません。「解除」で保存した変更履歴を確認できます。";
            else if (suspended) info="自動確認は一時停止中です。現在の割り当ては維持されます。";
            else if (needsCheck) info="前回の確認でエラーが発生しました。終了コード "+job.LastTaskResult;
            else if(success) info="前回の確認　"+((DateTime)job.LastRunTime).ToString("yyyy/MM/dd HH:mm")+"　正常終了";
            Get<TextBlock>("Info").Text=info;
            if(busy) timer.Start();
        }
        bool Confirm(string text)
        {
            return MessageBox.Show(View,text,"DailyAppGPU",MessageBoxButton.YesNo,MessageBoxImage.Question,
                MessageBoxResult.No)==MessageBoxResult.Yes;
        }
        void Run()
        {
            if(!installed)
            {
                Adapter choice=gpu.SelectedItem as Adapter;
                if(choice==null || orphan) return;
                string text="未指定の対象アプリに "+choice.Name+" を割り当てます。\n\n"+
                    "このユーザーの Windows グラフィックス設定を更新し、実行ファイルと復元用の履歴を以下に保存します。\n"+
                    app.Job.Root+"\n\nサインイン時と 1 時間ごとに実行するタスクを登録します。開始しますか？";
                if(!Confirm(text)) return;
                app.Install(choice);
            }
            else
            {
                bool old;
                dynamic job=app.Job.Get(out old);
                if(job==null) {Refresh();return;}
                if(!job.Enabled) job.Enabled=true;
                job.Run(null);
                timer.Start();
            }
            Refresh();
        }
        void Toggle()
        {
            if(installed)
            {
                bool legacy;
                dynamic job=app.Job.Get(out legacy);
                if(job!=null) job.Enabled=!(bool)job.Enabled;
            }
            else
            {
                devices.Clear();
                devices.AddRange(Adapter.Detect());
                AdapterTypes.Describe(devices);
                gpu.Items.Clear();
                gpu.Items.Add("使用する GPU を選択");
                foreach(var d in devices) gpu.Items.Add(d);
                gpu.SelectedIndex=0;
            }
            Refresh();
        }
        void Remove()
        {
            if(!Confirm("自動確認タスクを削除し、自動設定が変更した GPU 指定を復元します。\n\n"+
                "個別に保存した設定や手動で変更した値は維持します。保存先の実行ファイルは残ります。解除しますか？")) return;
            int restored=app.Remove();
            Refresh();
            MessageBox.Show(View,"自動設定を解除しました。復元した設定は "+restored+" 件です。","DailyAppGPU");
        }
    }

    static class Program
    {
        internal static Application CreateUi()
        {
            // Set the process-wide WPF mode before any window or shortcut prompt is created.
            RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
            return new Application();
        }

        [STAThread]
        public static int Main(string[] args)
        {
            bool background=args.Length==1 && args[0]=="--sync";
            string cpu=CpuLaunch.Parse(args);
            if(!background && args.Length!=0 && cpu==null) return 1;
            try
            {
                if(background) return new Automation().Sync();
                var application=CreateUi();
                if(cpu!=null) return CpuLaunch.FromShortcut(cpu,application);
                return application.Run(new Panel(new Automation()).View);
            }
            catch(Exception ex)
            {
                if(!background) MessageBox.Show(ex.Message,"DailyAppGPU",MessageBoxButton.OK,MessageBoxImage.Error);
                return 5;
            }
        }
    }
}
