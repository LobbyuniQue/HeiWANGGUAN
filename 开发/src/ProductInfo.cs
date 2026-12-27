using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

internal static class ProductInfo
{
    internal const string Project="https://github.com/LobbyuniQue/HeiWANGGUAN";
    internal const string Source=Project+"/tree/"+ReleaseIdentity.SourceTag;
    private static string Read(string name)
    {
        using(var stream=typeof(ProductInfo).Assembly.GetManifestResourceStream(name)){
            if(stream==null)throw new InvalidDataException("缺少内嵌许可文本 "+name);
            using(var text=new StreamReader(stream,Encoding.UTF8))return text.ReadToEnd();
        }
    }
    internal static Window Create(Window owner)
    {
        var work=SystemParameters.WorkArea;
        var dialog=new Window{Owner=owner,Title=OfflineFont.Native("关于网管 · 源码与许可","HeiWANGGUAN - Source and licenses"),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,FontFamily=OfflineFont.Family,FontSize=14,
            Width=Math.Min(725,work.Width),Height=Math.Min(570,work.Height),MinWidth=Math.Min(360,work.Width),MinHeight=Math.Min(315,work.Height),
            UseLayoutRounding=true,Background=SystemColors.WindowBrush,Foreground=SystemColors.WindowTextBrush};
        var outer=new DockPanel{Margin=new Thickness(20,16,20,16)};
        var head=new TextBlock{Text="网管 · HeiWANGGUAN  "+ReleaseIdentity.Label,FontSize=21,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
        DockPanel.SetDock(head,Dock.Top);outer.Children.Add(head);
        var close=new Button{Content="关闭",Padding=new Thickness(18,4,18,4),Margin=new Thickness(0,10,0,0),MinHeight=30,HorizontalAlignment=HorizontalAlignment.Right};
        close.Click+=delegate{dialog.Close();};
        DockPanel.SetDock(close,Dock.Bottom);outer.Children.Add(close);
        var pages=new TabControl{Margin=new Thickness(0,13,0,0)};
        Action<string,string> add=(caption,body)=>{
            var text=new TextBox{IsReadOnly=true,IsReadOnlyCaretVisible=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
                BorderThickness=new Thickness(0),VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,FontFamily=OfflineFont.Family,
                Padding=new Thickness(13,10,13,10),Text=body,Background=SystemColors.WindowBrush,Foreground=SystemColors.WindowTextBrush};
            AutomationProperties.SetName(text,caption);
            pages.Items.Add(new TabItem{Header=caption,Content=text,Padding=new Thickness(10,6,10,6)});
        };
        add("关于","以前断网靠喊，现在双击就行。\r\n\r\nWindows x64    "+ReleaseIdentity.Version+
            "\r\nCopyright © 2026 LobbyuniQue 和贡献者\r\n\r\n"+
            "程序代码按 GNU GPL 第 3 版（GPL-3.0-only）发布。你可以按许可使用、研究、修改和分享程序。程序不提供担保。网络写入可能中断连接，请先准备好备用连接和恢复方式。\r\n\r\n"+
            "此版本的完整源码、构建方法和使用说明\r\n"+Source+"\r\n\r\n"+
            "问题反馈\r\n"+Project+"/issues\r\n请先移除日志、截图和文件中的个人信息、凭据与真实网络标识。\r\n\r\n"+
            "内嵌中文字体 Offline Han UI 由 Noto Sans SC 裁剪并重命名，按 SIL Open Font License 1.1 分发。许可全文可在本窗口离线阅读。");
        add("GNU GPL v3",Read("LICENSE"));
        add("字体 OFL",Read("OFL.txt"));
        outer.Children.Add(pages);dialog.Content=outer;
        dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;dialog.Close();}};
        return dialog;
    }
}
