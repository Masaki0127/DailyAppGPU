using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DailyAppGPU
{
    internal sealed partial class Panel
    {
        sealed class Row
        {
            public AppTarget App;
            public AppRecord Record;
            public int Browser;
            public string Value,Acceleration,Problem;
            public bool Available;
        }
        Individual settings;
        ListBox list;
        ComboBox modes;
        Row current;
        readonly List<string> tokens=new List<string>();

        void ConfigureApps()
        {
            list=Get<ListBox>("AppList");
            modes=Get<ComboBox>("Mode");
            settings=new Individual(app.Job.Root);
            list.SelectionChanged+=(s,e)=>Guard(EditSelection);
            modes.SelectionChanged+=(s,e)=>Guard(ModeChanged);
            Get<Button>("SaveMode").Click+=(s,e)=>Guard(ApplySelection);
            Get<Button>("Revert").Click+=(s,e)=>Guard(Revert);
            Get<Button>("AddApp").Click+=(s,e)=>Guard(Add);
            Get<Button>("Forget").Click+=(s,e)=>Guard(Forget);
            Get<Button>("Reload").Click+=(s,e)=>Guard(()=>RefreshApps(null));
        }

        void Locked(Action action)
        {
            Directory.CreateDirectory(app.Job.Root);
            using(app.Job.Acquire()) action();
        }
        void RefreshApps(string select)
        {
            if(select==null && current!=null) select=current.App.Key;
            var book=settings.Load();
            var apps=Targets.All();
            foreach(var saved in book.Items)
                if(!apps.Any(a=>a.Same(saved.Key))) apps.Add(new AppTarget(saved.Label,saved.Key));
            list.Items.Clear();
            int index=0;
            using(var reg=Registry.CurrentUser.OpenSubKey(Automation.RegistryPath))
            foreach(var target in apps)
            {
                var row=new Row{App=target,Record=book.Find(target.Key),Value=Rules.Read(reg,target.Key),
                    Browser=Browsers.Index(target.Key),Available=AppCatalog.Available(target.Key)};
                if(row.Browser>=0)
                {
                    try { row.Acceleration=Browsers.Read(row.Browser).Setting; }
                    catch(IOException ex) { row.Problem=ex.Message; }
                    catch(InvalidDataException ex) { row.Problem=ex.Message; }
                    catch(UnauthorizedAccessException) { row.Problem="ブラウザの設定を読み取れません。"; }
                }
                if(target.Same(select)) index=list.Items.Count;
                list.Items.Add(RenderRow(row));
            }
            Get<TextBlock>("Status").Text=apps.Count+" アプリ";
            Get<Border>("Pill").Background=Color("#D7EDE8");
            Get<TextBlock>("EmptyApps").Visibility=apps.Count==0?Visibility.Visible:Visibility.Collapsed;
            if(apps.Count==0) { EditSelection();return; }
            list.SelectedIndex=index;
            list.ScrollIntoView(list.SelectedItem);
        }

        string Summary(Row row)
        {
            if(!row.Available) return "未検出";
            if(row.Acceleration=="off") return "CPU 描画";
            var value=row.Value??"";
            var card=devices.FirstOrDefault(d=>value.IndexOf("SpecificAdapter="+d.Id+";",StringComparison.OrdinalIgnoreCase)>=0);
            if(card!=null) return card.Kind+"  ·  "+card.Name;
            if(value.Contains("GpuPreference=1;")) return "省電力";
            if(value.Contains("GpuPreference=2;")) return "高パフォーマンス";
            if(Individual.TokenIn(value)==Individual.Windows) return "自動  ·  Windows";
            return Rules.Propose(value,"x")!=null ? "未指定" : "その他の GPU 指定";
        }
        ListBoxItem RenderRow(Row row)
        {
            string text=Summary(row);
            var line=new DockPanel();
            var status=new TextBlock{Text=text,Foreground=Color(row.Acceleration=="off"?"#08635F":"#465E72"),
                FontSize=13,MaxWidth=314,TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,
                VerticalAlignment=VerticalAlignment.Center,ToolTip=text};
            DockPanel.SetDock(status,Dock.Right);
            line.Children.Add(status);
            if(row.Browser>=0)
            {
                var badge=new Border{Background=Color("#E5EDF9"),Padding=new Thickness(7,2,7,2),
                    CornerRadius=new CornerRadius(5),Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center,
                    Child=new TextBlock{Text="CPU 対応",FontSize=11,Foreground=Color("#365780")}};
                DockPanel.SetDock(badge,Dock.Left);
                var title=new TextBlock{Text=row.App.Label,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(title,Dock.Left);
                line.Children.Add(title);
                line.Children.Add(badge);
                line.Children.Add(new Border());
            }
            else line.Children.Add(new TextBlock{Text=row.App.Label,FontWeight=FontWeights.SemiBold,
                TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap});
            var item=new ListBoxItem{Content=line,Tag=row,ToolTip=row.App.Key};
            AutomationProperties.SetName(item,row.App.Label+"  "+text);
            return item;
        }

        void EditSelection()
        {
            var item=list.SelectedItem as ListBoxItem;
            current=item==null ? null : (Row)item.Tag;
            Get<Border>("Editor").Visibility=current==null ? Visibility.Collapsed : Visibility.Visible;
            if(current==null) return;
            var row=current;
            var entry=row.Record;
            Get<TextBlock>("AppTitle").Text=row.App.Label;
            Get<TextBlock>("AppPath").Text=row.App.Key;
            Get<TextBlock>("AppPath").ToolTip=row.App.Key;
            Get<Button>("Forget").Visibility=entry!=null && entry.Added ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("Forget").IsEnabled=entry!=null && !entry.Changed;
            Get<Button>("Revert").IsEnabled=entry!=null && entry.Changed;
            modes.Items.Clear();
            tokens.Clear();
            modes.Items.Add("自動  ·  Windows に任せる");
            tokens.Add(Individual.Windows);
            foreach(var adapter in devices.OrderByDescending(d=>d.Integrated))
            {
                modes.Items.Add(adapter.ToString());
                tokens.Add(Rules.Token(adapter.Id));
            }
            if(row.Browser>=0)
            {
                modes.Items.Add("CPU 描画  ·  通常の起動にも適用");
                tokens.Add(Individual.Cpu);
            }
            string value=row.Acceleration=="off" ? Individual.Cpu : Individual.TokenIn(row.Value);
            modes.SelectedIndex=Math.Max(0,tokens.IndexOf(value));
            modes.IsEnabled=row.Available;
            ModeChanged();
        }
        void ModeChanged()
        {
            if(current==null || modes.SelectedIndex<0) return;
            string token=tokens[modes.SelectedIndex];
            bool cpu=token==Individual.Cpu;
            bool changeBrowser=current.Browser>=0 && cpu!=(current.Acceleration=="off");
            string hint;
            if(!current.Available) hint="このアプリが見つかりません。保存済みの変更を元に戻すことはできます。";
            else if(current.Problem!=null) hint=cpu ? current.Problem : "ブラウザの設定を確認できないため、Windows の優先 GPU だけを変更します。";
            else if(cpu) hint="通常のアイコンやリンクから開いても CPU 描画になります。グラフィック アクセラレーションをオフにします。";
            else if(token==Individual.Windows) hint="Windows が使用する GPU を決めます。保存すると、このアプリは GPU の自動設定の対象から外れます。";
            else hint="このアプリに選択した GPU を指定します。実際に使われる GPU はアプリや画面の接続先によって異なります。";
            if(current.Available && current.Problem==null)
            {
                if(changeBrowser)
                    hint+=(cpu?"":" アクセラレーションをオンにします。")+"保存前にブラウザを完全に終了してください。";
                else if(current.Browser<0 && Targets.Labels.Contains(current.App.Label))
                    hint="このアプリの CPU 描画は「CPU で一時起動」から試せます。GPU 指定はアプリの再起動後に反映されます。";
            }
            Get<TextBlock>("ModeHint").Text=hint;
            Get<TextBlock>("Result").Text="";
            Get<Button>("SaveMode").IsEnabled=current.Available && (!cpu || current.Problem==null) &&
                (changeBrowser || (!cpu && Individual.TokenIn(current.Value)!=token));
        }
        void ApplySelection()
        {
            var row=current;
            if(row==null || modes.SelectedIndex<0) return;
            string token=tokens[modes.SelectedIndex];
            bool cpu=token==Individual.Cpu;
            if(row.Browser>=0 && cpu!=(row.Acceleration=="off"))
            {
                if(CpuLaunch.Running(row.Browser) && MessageBox.Show(View,row.App.Label+
                    " が起動中です。作業を保存し、ブラウザを完全に終了してから「OK」を押してください。\n\n"+
                    "バックグラウンドで実行中の間は保存できません。アプリは自動で終了しません。",
                    "ブラウザの終了を確認",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK) return;
                Browsers.CheckClosed(row.Browser);
            }
            string info=cpu ? "このブラウザの標準のユーザーデータ内で、全プロファイルのグラフィック アクセラレーションをオフにします。Windows の GPU 指定は維持します。" :
                "このアプリの Windows の優先 GPU を変更します。"+(row.Acceleration=="off" ? " ブラウザのグラフィック アクセラレーションをオンにします。" : "");
            if(!Confirm(row.App.Label+"\n"+row.App.Key+"\n\n"+Summary(row)+"  →  "+modes.SelectedItem+
                "\n\n"+info+"\n\n設定を保存しますか？")) return;
            Locked(()=>{
                if(!AppCatalog.Available(row.App.Key)) throw new IOException("アプリが見つかりません。再検出してください。");
                if(!cpu && token!=Individual.Windows && !Adapter.Detect().Any(a=>Rules.Token(a.Id)==token))
                    throw new InvalidOperationException("指定した GPU が見つかりません。");
                settings.Apply(row.App,token,row.Value,row.Acceleration);
            });
            RefreshApps(row.App.Key);
            Get<TextBlock>("Result").Text="保存しました。次回の起動から反映されます。";
        }
        void Revert()
        {
            var row=current;
            if(!Confirm(row.App.Label+" の個別設定を元に戻しますか？\n\n保存後に別の場所で変更された値は維持します。")) return;
            int restored=0;
            Locked(()=>restored=settings.Restore(row.App.Key));
            RefreshApps(row.App.Key);
            Get<TextBlock>("Result").Text=restored>0 ? "元に戻しました。次回の起動から反映されます。" : "外部で変更された設定を維持しました。";
        }
        void Add()
        {
            var picker=new AppPicker(View,list.Items.Cast<ListBoxItem>().Select(x=>((Row)x.Tag).App).ToList());
            var target=picker.Choose();
            if(target==null) return;
            Locked(()=>settings.Add(target));
            RefreshApps(target.Key);
            Get<TextBlock>("Result").Text="一覧に追加しました。描画設定は変わっていません。";
        }
        void Forget()
        {
            Locked(()=>settings.Forget(current.App.Key));
            RefreshApps(null);
        }
    }
}
