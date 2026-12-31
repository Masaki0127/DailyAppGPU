using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DailyAppGPU
{
    internal sealed class AppPicker
    {
        readonly Window window;
        readonly TextBox search;
        readonly ListBox items;
        readonly TextBlock path;
        readonly List<AppTarget> existing;
        List<AppTarget> choices;
        AppTarget picked;

        internal AppPicker(Window owner,List<AppTarget> current)
        {
            existing=current;
            window=new Window{Title="アプリを追加",Width=536,Height=Math.Min(552,SystemParameters.WorkArea.Height-24),
                Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,Background=owner.Background,
                Foreground=owner.Foreground,FontSize=owner.FontSize,FontFamily=owner.FontFamily,UseLayoutRounding=true,
                ShowInTaskbar=false,MinWidth=440,MinHeight=330};
            var layout=new DockPanel{Margin=new Thickness(22)};
            window.Content=layout;
            var title=new TextBlock{Text="Windows のアプリから追加",FontSize=19,FontWeight=FontWeights.Bold};
            DockPanel.SetDock(title,Dock.Top); layout.Children.Add(title);
            var hint=new TextBlock{Text="名前やパスで検索できます。一覧への追加だけでは設定は変わりません。",
                TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SlateGray,Margin=new Thickness(0,6,0,12)};
            DockPanel.SetDock(hint,Dock.Top); layout.Children.Add(hint);
            search=new TextBox{Padding=new Thickness(9,6,9,6),Margin=new Thickness(0,0,0,9)};
            System.Windows.Automation.AutomationProperties.SetName(search,"アプリを検索");
            DockPanel.SetDock(search,Dock.Top); layout.Children.Add(search);
            var buttons=new DockPanel{LastChildFill=false,Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(buttons,Dock.Bottom); layout.Children.Add(buttons);
            var style=(Style)owner.FindResource(typeof(Button));
            var browse=new Button{Style=style,Content="EXE を選択…"};
            var add=new Button{Style=style,Content="追加",IsDefault=true,Background=new SolidColorBrush(Color.FromRgb(8,99,95)),Foreground=Brushes.White};
            var cancel=new Button{Style=style,Content="キャンセル",IsCancel=true,Margin=new Thickness(0,0,7,0)};
            DockPanel.SetDock(browse,Dock.Left); buttons.Children.Add(browse);
            DockPanel.SetDock(add,Dock.Right); buttons.Children.Add(add);
            DockPanel.SetDock(cancel,Dock.Right); buttons.Children.Add(cancel);
            path=new TextBlock{Margin=new Thickness(0,7,0,0),FontSize=12,Foreground=Brushes.SlateGray,TextWrapping=TextWrapping.Wrap,MinHeight=34,MaxHeight=55};
            DockPanel.SetDock(path,Dock.Bottom); layout.Children.Add(path);
            items=new ListBox{Padding=new Thickness(5),BorderBrush=Brushes.LightGray};
            ScrollViewer.SetHorizontalScrollBarVisibility(items,ScrollBarVisibility.Disabled);
            items.SelectionChanged+=(s,e)=>{
                var app=items.SelectedItem as AppTarget;
                path.Text=app!=null ? app.Key : "見つからない場合は「EXE を選択」をお使いください。";
                path.ToolTip=path.Text;
                add.IsEnabled=app!=null;
            };
            layout.Children.Add(items);
            add.Click+=(s,e)=>Pick(items.SelectedItem as AppTarget);
            items.MouseDoubleClick+=(s,e)=>{ if(items.ContainerFromElement(e.OriginalSource as DependencyObject)!=null)
                Pick(items.SelectedItem as AppTarget); };
            browse.Click+=(s,e)=>{
                var file=new OpenFileDialog{Title="アプリの実行ファイルを選択",Filter="アプリケーション (*.exe)|*.exe",
                    CheckFileExists=true,Multiselect=false};
                if(file.ShowDialog(window)==true) Pick(new AppTarget(Path.GetFileNameWithoutExtension(file.FileName),file.FileName));
            };
            search.TextChanged+=(s,e)=>Filter();
            window.Loaded+=(s,e)=>{
                try { choices=AppCatalog.InstalledApps().Where(x=>!existing.Any(a=>a.Same(x.Key))).ToList(); }
                catch(Exception) { choices=new List<AppTarget>(); hint.Text="Windows の一覧を取得できません。「EXE を選択」から追加できます。"; }
                Filter();
                search.Focus();
            };
        }
        void Filter()
        {
            string q=search.Text.Trim();
            items.ItemsSource=choices.Where(a=>(a.Label+" "+a.Key).IndexOf(q,StringComparison.CurrentCultureIgnoreCase)>=0).ToList();
            items.SelectedIndex=items.Items.Count>0 ? 0 : -1;
            if(items.Items.Count==0)
            {
                path.Text="候補がありません。「EXE を選択」で直接指定できます。";
                path.ToolTip=path.Text;
            }
        }
        void Pick(AppTarget target)
        {
            if(target==null) return;
            if(existing.Any(a=>a.Same(target.Key))) { MessageBox.Show(window,"すでに追加されています。","DailyAppGPU");return; }
            if(!AppCatalog.Available(target.Key)) { MessageBox.Show(window,"このファイルは指定できません。ローカルのアプリ本体を選択してください。","DailyAppGPU");return; }
            picked=target;
            window.DialogResult=true;
        }
        internal AppTarget Choose() { return window.ShowDialog()==true ? picked : null; }
    }
}
