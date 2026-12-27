using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal sealed partial class CenterForm
{
    private bool navigating;
    private readonly Dictionary<string,DispatcherTimer> deferred=new Dictionary<string,DispatcherTimer>();
    private void DelayFilter(string name,Action action,int count)
    {
        DispatcherTimer old;
        if(deferred.TryGetValue(name,out old)) { old.Stop();deferred.Remove(name); }
        if(count<80) { action();return; }
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(100)};
        timer.Tick+=delegate {timer.Stop();deferred.Remove(name);if(!closing && !navigating)action();};
        deferred[name]=timer;timer.Start();
    }
    private void ResetFilters()
    {
        foreach(var t in deferred.Values)t.Stop();
        deferred.Clear();
    }
    private void ChangePage(bool adapter)
    {
        if(loading || closing || confirmOpen || writing)return;
        if(!navigating)SaveEditing();
        ResetFilters();
        if(!busy){SwitchPage();return;}
        navigating=true;quickToken="";showFollow=false;
        CancelRead();
    }
    private int decisionSeconds=30;
    private string checkTarget="";
    private void SetupGuard()
    {
        if(new[]{"OldDevice","Diagnose","Monitor","Paths","Quality","Dns","DnsCache","Endpoints"}.Contains(Kind))return;
        var panel=new StackPanel();
        panel.Children.Add(ToolPair(Field("_Seconds","回滚倒计时",decisionSeconds.ToString(),"15=15 秒|30=30 秒|60=60 秒|120=120 秒"),
            Field("_CheckHost","验证地址（可留空）",checkTarget,null,"单个主机名或 IP，仅在确认应用后进行解析和 Ping。")));
        C<ComboBox>("_Seconds").SelectionChanged+=delegate {
            int n;if(Int32.TryParse(Get("_Seconds"),out n))decisionSeconds=n;
        };
        C<TextBox>("_CheckHost").MaxLength=253;
        C<TextBox>("_CheckHost").TextChanged+=delegate {checkTarget=Get("_CheckHost");};
        panel.Children.Add(Caption("本窗口内有效。验收期间会显示 DNS、网关和出口的变化。探测结果仅作提示，请自行确认保留。"));
        var guard=Fold("回滚与连通性验证",panel);inputs["_Guard"]=guard;
        MoreTools.Children.Add(guard);
    }
    private void ConfigureGuard(CenterRequest request)
    {
        if(checkTarget!="" && (Uri.CheckHostName(checkTarget)==UriHostNameType.Unknown ||
            checkTarget.IndexOfAny(new[]{'/','\\','@','[',']','?','#','%'})>=0))
            throw new ArgumentException("请在回滚设置中填写一个 IP 或主机名，不含协议、端口和路径。");
        request.Seconds=decisionSeconds;request.CheckTarget=checkTarget;
    }
    private StackPanel undoBox;
    private CheckBox fullUndo;
    private readonly List<CheckBox> undoParts=new List<CheckBox>();
    private bool HasUndoSelection {get{return undoParts.Count==0 || fullUndo.IsChecked==true || undoParts.Any(c=>c.IsChecked==true);}}
    private void ShowUndoChoices(CenterItem[] items)
    {
        undoParts.Clear(); undoBox.Children.Clear();
        var entry=rows.SelectedItem as CenterItem;
        if(entry==null || entry.Get("CanUndo")!="True")return;
        fullUndo=new CheckBox{Content="恢复记录原值（含之后修改和当时跳过的项目）",Margin=new Thickness(0,4,0,9)};
        if(items!=null && items.Length!=0) {
            undoBox.Children.Add(Caption("撤销本次操作 · 仅还原勾选的修改，外部冲突项将保留"));
            var list=new WrapPanel();
            foreach(var part in items){
                var toggle=new CheckBox {Content=part.Title,Tag=part.Get("Part"),IsChecked=true,Margin=new Thickness(0,1,14,6)};
                toggle.Click+=delegate {UpdateActions();};list.Children.Add(toggle);undoParts.Add(toggle);
            }
            undoBox.Children.Add(new ScrollViewer{MaxHeight=146,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list});
        }
        inputs["_FullUndo"]=fullUndo;
        fullUndo.Click+=delegate {foreach(var box in undoParts)box.IsEnabled=fullUndo.IsChecked!=true;UpdateActions();};
        undoBox.Children.Add(fullUndo);
    }
    private void FillUndo(CenterRequest request)
    {
        if(fullUndo!=null && fullUndo.IsChecked==true)request.RestoreMode="original";
        else request.Selection=String.Join(",",undoParts.Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag));
    }
}
