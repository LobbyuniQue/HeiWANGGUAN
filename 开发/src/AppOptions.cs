using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Forms=System.Windows.Forms;

// Share the window palette and button styles, including keyboard focus, between utility dialogs.
internal sealed class AppDialog
{
    internal readonly Window View;
    internal readonly StackPanel Body=new StackPanel(), Actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
    internal readonly TextBlock Status;
    private readonly Window host;
    internal bool Busy;
    internal Brush Brush(string key){return (Brush)host.FindResource(key);}
    internal TextBlock Text(string value,string key="Ink",double size=14,bool strong=false)
    {
        return new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,Foreground=Brush(key),
            FontSize=size,FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,Margin=new Thickness(0,3,0,4)};
    }
    internal Button Button(string text,Action call,bool primary=false)
    {
        var button=new Button{Content=text,Style=(Style)host.FindResource(primary?"Primary":"Soft"),
            Margin=new Thickness(0,3,8,3),Padding=new Thickness(13,6,13,6),MinHeight=33};
        button.Click+=delegate{if(!Busy)call();};
        return button;
    }
    internal StackPanel Section(string title)
    {
        var panel=new StackPanel();
        panel.Children.Add(Text(title,"Ink",15,true));
        Body.Children.Add(new Border{Background=Brush("Surface"),BorderBrush=Brush("Line"),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(10),Padding=new Thickness(16,10,16,13),Child=panel,Margin=new Thickness(0,0,0,12)});
        return panel;
    }
    internal AppDialog(Window owner,string title,string note,double width=670,double height=595)
    {
        host=owner;
        var area=SystemParameters.WorkArea;
        View=new Window{Title=OfflineFont.Native("网管 · "+title,"HeiWANGGUAN - Settings"),FontFamily=owner.FontFamily,FontSize=14,
            Width=Math.Min(area.Width,width),Height=Math.Min(area.Height,height),MinWidth=Math.Min(area.Width,510),MinHeight=Math.Min(area.Height,390),
            ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,UseLayoutRounding=true,
            Background=Brush("Canvas"),Foreground=Brush("Ink")};
        View.Resources.MergedDictionaries.Add(owner.Resources);
        if(owner.IsVisible)View.Owner=owner;
        var frame=new DockPanel{Background=Brush("Canvas")};
        var header=new StackPanel{Margin=new Thickness(24,14,24,14)};
        header.Children.Add(Text(title,"Ink",21,true));
        header.Children.Add(Text(note,"Muted",13));
        DockPanel.SetDock(header,Dock.Top);frame.Children.Add(header);
        var footer=new DockPanel();
        DockPanel.SetDock(Actions,Dock.Right);footer.Children.Add(Actions);
        Status=Text("","Muted",13);Status.VerticalAlignment=VerticalAlignment.Center;Status.MaxHeight=62;
        Status.TextTrimming=TextTrimming.CharacterEllipsis;
        footer.Children.Add(Status);
        var bottom=new Border{Background=Brush("Surface"),BorderBrush=Brush("Line"),BorderThickness=new Thickness(0,1,0,0),Padding=new Thickness(24,9,16,9),Child=footer};
        DockPanel.SetDock(bottom,Dock.Bottom);frame.Children.Add(bottom);
        frame.Children.Add(new ScrollViewer{Content=Body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Padding=new Thickness(24,0,24,6)});
        View.Content=frame;
        View.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){if(Busy)e.Cancel=true;};
        View.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape && !Busy){e.Handled=true;View.Close();}};
    }
    internal void Note(string message,bool error=false)
    {
        Status.Text=message;Status.ToolTip=message;Status.Foreground=Brush(error?"Risk":"Teal");
    }
    internal async void Execute(string note,Func<Task> call)
    {
        if(Busy)return;
        Busy=true;Body.IsEnabled=Actions.IsEnabled=false;Note(note);
        try{await call();}
        catch(Exception e){Note(e.GetBaseException().Message,true);}
        finally{Busy=false;Body.IsEnabled=Actions.IsEnabled=true;}
    }
}
internal sealed partial class NetworkForm
{
    private bool appDialogOpen;
    private void ShowProductInfo()
    {
        if(Closed || appDialogOpen || busy || pending!=null || adminPending || showingReport || (activeCenter!=null && activeCenter.Busy))return;
        appDialogOpen=true;
        try{ProductInfo.Create(Window).ShowDialog();}
        catch(Exception ex){Status("无法显示许可信息。"+ex.GetBaseException().Message,true);}
        finally{appDialogOpen=false;ResumeDesktopRefresh();}
    }
    private void OpenDataSettings()
    {
        if(Closed || appDialogOpen || busy || pending!=null || adminPending || DesktopBusyForSettings() ||
           (activeCenter!=null && activeCenter.Busy)){
            Status("请先完成当前任务再管理数据。",true);return;
        }
        appDialogOpen=true;
        try{DataDialog().View.ShowDialog();}
        finally{appDialogOpen=false;ResumeDesktopRefresh();}
    }
    private bool DesktopBusyForSettings()
    {
#if NETWORK_DEMO
        return false;
#else
        return desktopBusy;
#endif
    }
    private AppDialog DataDialog()
    {
        var ui=new AppDialog(Window,"本地数据与迁移","安装和免安装共用当前 Windows 账户的数据。卸载程序时保留这些文件。");
        var local=ui.Section("数据位置");
        local.Children.Add(ui.Text(demo?@"%LOCALAPPDATA%\HWG":AppStorage.Home,"Teal",14,true));
        local.Children.Add(ui.Text("Data 保存方案、快照、备份和操作回执。Cache 只存可重建的摘要。Logs 用于本地运行记录。","Muted",13));
        if(!demo){
            try{
                var migrated=AppStorage.Load(AppStorage.Data,"transfer");
                if(!String.IsNullOrEmpty(migrated))local.Children.Add(ui.Text(migrated,"Ink",13));
            }catch(Exception){local.Children.Add(ui.Text("接替记录无法读取，旧版原件仍请保留。","Warning",13));}
        }
        var audit=ui.Text("","Muted",13);
        if(!demo){
            try{audit.Text=AppStorage.Load(AppStorage.Logs,"maintenance")??"";}
            catch(Exception){audit.Text="无法读取最近的维护摘要。";}
        }
        audit.Visibility=audit.Text==""?Visibility.Collapsed:Visibility.Visible;
        Action<string,bool> record=(message,warning)=>{
            string summary="上次维护    "+DateTime.Now.ToString("yyyy-MM-dd HH:mm")+"    "+message;
            // Only a single local aggregate. Never store paths, adapter IDs or addresses in this log.
            try{
                AppStorage.Save(AppStorage.Logs,"maintenance",summary);
                audit.Text=summary;audit.Visibility=Visibility.Visible;
            }catch(Exception){message+=" 维护摘要未保存。";warning=true;}
            ui.Note(message,warning);
        };
        var actions=new WrapPanel{Margin=new Thickness(0,6,0,0)};
        var location=ui.Button("打开文件夹",delegate{
            if(demo)return;
            try{
                AppStorage.Ensure(AppStorage.Data);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppStorage.Home){UseShellExecute=true});
            }catch(Exception ex){ui.Note(ex.GetBaseException().Message,true);}
        });
        var clean=ui.Button("清理应用缓存",delegate{
            if(demo)return;
            ui.Execute("正在清理缓存…",async delegate{
                int n=await Task.Run(()=>AppStorage.ClearCache());
                if(workspace!=null)workspace.InvalidateViews();
                record("已清理 "+n+" 项缓存。方案、备份和系统 DNS 缓存均保留。",false);
            });
        });
        var repair=ui.Button("重建记录索引",delegate{
            if(demo)return;
            ui.Execute("正在核对快照和回执原件…",async delegate{
                var api=WorkspaceChannel();
                var q=new CenterRequest("Save","Reindex");
                var result=await Task.Run(()=>api.Send(q,null));
                result.Check(q);
                if(workspace!=null)workspace.InvalidateViews();
                ScheduleDesktopRefresh(true);
                record(result.Info,result.Fields["Skipped"]!="0");
            });
        });
        repair.ToolTip="只重建快照和更改历史的显示摘要。缺失回执仍须手动核对。";
        actions.Children.Add(location);actions.Children.Add(clean);actions.Children.Add(repair);local.Children.Add(actions);local.Children.Add(audit);
        var import=ui.Section("从 2.x / 3.0 导入");
        import.Children.Add(ui.Text("选择原版 logs 文件夹。先检查可用记录和冲突，确认后复制。无法核实的记录留在原处，同编号的不同内容不会覆盖。","Muted",13));
        var overview=ui.Text("尚未选择旧版目录。","Muted",13);
        var source=ui.Text("","Ink",13,true);source.Visibility=Visibility.Collapsed;
        var buttons=new WrapPanel{Margin=new Thickness(0,8,0,5)};
        LegacyImport preview=null;
        Button run=null;
        var choose=ui.Button("选择旧版目录…",delegate{
            if(demo)return;
            string folder;
            using(var browser=new Forms.FolderBrowserDialog{Description=OfflineFont.Native("选择旧版 logs 或它所在的文件夹","Select the old logs folder or its parent folder"),ShowNewFolderButton=false}){
                if(browser.ShowDialog()!=Forms.DialogResult.OK)return;
                folder=browser.SelectedPath;
            }
            run.IsEnabled=false;preview=null;source.Text=folder;source.Visibility=Visibility.Visible;
            overview.Text="正在读取原件…";
            ui.Execute("核对记录版本、完整性和账户…",async delegate{
                try{
                    preview=await Task.Run(()=>LegacyImport.Run(folder,false));
                    source.Text=preview.Source;
                    overview.Text=preview.Preview;
                    run.IsEnabled=preview.Candidates!=0;
                    ui.Note("检查完成，尚未写入数据。",preview.Errors.Count>0);
                }catch{overview.Text="无法检查这个目录，请重新选择。";throw;}
            });
        });
        run=ui.Button("确认导入",delegate{
            if(demo || preview==null)return;
            run.IsEnabled=false;
            ui.Execute("正在复制并核对…",async delegate{
                var report=await Task.Run(()=>LegacyImport.Confirm(preview));
                if(workspace!=null)workspace.InvalidateViews();
                ScheduleDesktopRefresh(true);
                overview.Text=report.Summary;
                record("导入 "+report.Saved+" 份，待复查 "+report.Pending+" 份，未导入 "+report.Errors.Count+" 份。",report.Errors.Count>0 || report.Pending>0);
            });
        },true);
        run.IsEnabled=false;
        buttons.Children.Add(choose);buttons.Children.Add(run);import.Children.Add(buttons);
        import.Children.Add(source);import.Children.Add(overview);
        ui.Actions.Children.Add(ui.Button("完成",()=>ui.View.Close()));
        ui.Note(demo?"演示模式 · 不访问个人数据。":"旧版快捷键和方案保留在原目录。");
        location.IsEnabled=clean.IsEnabled=repair.IsEnabled=choose.IsEnabled=!demo;
        return ui;
    }
}

internal sealed partial class CenterForm
{
    // The last device report is useful only as a comparison after an explicit, fresh query.
    // No preview, automatic action or restore consumes this cache.
    private static void RememberOffload(CenterRequest request,CenterReply result)
    {
        Guid id;string revision;
        if(!Guid.TryParse(request.Id,out id) || !result.Fields.TryGetValue("DriverRevision",out revision) || revision.Length!=64)return;
        string name="device-"+id.ToString("N");
        string data=String.Join("\n",result.Fields.OrderBy(f=>f.Key,StringComparer.Ordinal).Select(f=>f.Key+"="+f.Value));
        string prior=null;
        try{prior=AppStorage.Load(AppStorage.Cache,name);}
        catch(Exception){result.Info+=" 上次缓存不可用，已重新查询。";}
        if(prior!=null){
            bool sameDriver=prior.Split('\n').Contains("DriverRevision="+revision);
            result.Detail=(sameDriver?prior==data?"与上次读取一致。":"与上次读取有差异，请核对此次实测值。":"驱动或设备已变更，旧摘要不参与对比。")+"\r\n\r\n"+result.Detail;
        }
        try{if(prior!=data)AppStorage.Save(AppStorage.Cache,name,data);}
        catch(Exception){result.Info+=" 无法缓存摘要，不影响本次查询。";}
    }
}
