using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;

// WPF reads the fallback directly from this assembly. No system font installation.
internal static class OfflineFont
{
    private static FontFamily family;
    internal static FontFamily Family
    {
        get
        {
            if(family==null){
                string name=Uri.EscapeDataString(typeof(OfflineFont).Assembly.GetName().Name);
                // Startup errors may precede the first WPF window. Use the pack
                // URI API so its parser is registered before resolving the font.
                var package=System.IO.Packaging.PackUriHelper.Create(new Uri("application:///"));
                var root=new Uri(package,name+";component/");
                family=new FontFamily(root,"Microsoft YaHei UI, ./fonts/#Offline Han UI, Segoe UI");
            }
            return family;
        }
    }
    private static readonly Lazy<bool> hasChinese=new Lazy<bool>(delegate {
        foreach(string name in new[]{"Microsoft YaHei UI","SimSun","Noto Sans SC"}){
            GlyphTypeface glyph;
            if(new Typeface(name).TryGetGlyphTypeface(out glyph)&&glyph.CharacterToGlyphMap.ContainsKey('网'))return true;
        }
        return false;
    });
    // Native title bars and WinForms menus cannot consume a WPF pack URI.
    internal static string Native(string local,string english){return hasChinese.Value?local:english;}
    // A native message box cannot use the font embedded in this assembly.
    internal static MessageBoxResult Show(string message,string title,MessageBoxButton buttons=MessageBoxButton.OK,
        MessageBoxImage image=MessageBoxImage.None)
    {
        return Show(null,message,title,buttons,image);
    }
    internal static MessageBoxResult Show(Window owner,string message,string title,MessageBoxButton buttons,
        MessageBoxImage image,MessageBoxResult initial=MessageBoxResult.None)
    {
        if(hasChinese.Value){
            return owner==null?MessageBox.Show(message,title,buttons,image,initial):
                MessageBox.Show(owner,message,title,buttons,image,initial);
        }
        try{
            var dialog=CreatePrompt(owner,message,title,buttons,image);
            return PromptResult(dialog,buttons);
        }catch(Exception e){
            MessageBox.Show("HeiWANGGUAN could not display a message. No confirmation was given.\n"+
                e.GetBaseException().GetType().Name,"HeiWANGGUAN",MessageBoxButton.OK,MessageBoxImage.Error);
            return MessageBoxResult.None;
        }
    }
    private static MessageBoxResult PromptResult(Window dialog,MessageBoxButton buttons)
    {
        bool accepted=dialog.ShowDialog()==true;
        if(buttons==MessageBoxButton.YesNo)return accepted?MessageBoxResult.Yes:MessageBoxResult.No;
        return accepted || buttons==MessageBoxButton.OK?MessageBoxResult.OK:MessageBoxResult.Cancel;
    }
    private static Window CreatePrompt(Window owner,string message,string title,MessageBoxButton buttons,MessageBoxImage image)
    {
        if(buttons!=MessageBoxButton.YesNo && buttons!=MessageBoxButton.OKCancel && buttons!=MessageBoxButton.OK)
            throw new ArgumentOutOfRangeException("buttons");
        bool choice=buttons!=MessageBoxButton.OK;
        bool pair=buttons==MessageBoxButton.YesNo;
        var area=SystemParameters.WorkArea;
        var host=new Window{Title="HeiWANGGUAN",FontFamily=Family,FontSize=14,UseLayoutRounding=true,
            Width=Math.Min(498,area.Width),SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,Background=SystemColors.WindowBrush};
        if(owner!=null && owner.IsVisible){
            host.Owner=owner;host.ShowInTaskbar=false;host.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        }
        var root=new DockPanel{Margin=new Thickness(22,17,22,16)};
        string prefix=image==MessageBoxImage.Warning?"请核对  ·  ":image==MessageBoxImage.Error?"错误  ·  ":"";
        var heading=new TextBlock{Text=prefix+title,FontWeight=FontWeights.SemiBold,FontSize=18,
            Foreground=SystemColors.WindowTextBrush,TextWrapping=TextWrapping.Wrap};
        DockPanel.SetDock(heading,Dock.Top);
        root.Children.Add(heading);
        var actions=new StackPanel{Margin=new Thickness(0,18,0,0),Orientation=Orientation.Horizontal,
            HorizontalAlignment=HorizontalAlignment.Right};
        DockPanel.SetDock(actions,Dock.Bottom);
        root.Children.Add(actions);
        var content=new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,LineHeight=23,
            Foreground=SystemColors.WindowTextBrush};
        root.Children.Add(new ScrollViewer{Content=content,Margin=new Thickness(0,12,0,0),
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            MaxHeight=Math.Max(72,Math.Min(380,area.Height-180))});
        Func<string,Button> add=label=>{
            var button=new Button{Content=label,MinWidth=90,MinHeight=34,FontFamily=Family,Margin=new Thickness(8,0,0,0)};
            actions.Children.Add(button);
            return button;
        };
        var accept=add(pair?"是":"确定");
        accept.Click+=delegate{host.DialogResult=true;};
        var safe=choice?add(pair?"否":"取消"):accept;
        if(choice)safe.Click+=delegate{host.DialogResult=false;};
        safe.IsDefault=true;safe.IsCancel=true;
        host.Loaded+=delegate{safe.Focus();};
        host.Content=root;
        return host;
    }
    internal static void Apply(Window window,string section="")
    {
        window.FontFamily=Family;
        window.Title=Native(window.Title,"HeiWANGGUAN"+(section==""?"":" - "+section));
    }
}
