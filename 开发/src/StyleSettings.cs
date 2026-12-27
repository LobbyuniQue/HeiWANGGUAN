using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

// Only explicit preferences persist. The demo never reads or writes real settings.
internal sealed class StudioSettings
{
    private const string Key=@"Software\WindowsNetworkToolkit\Interface3";
    private static readonly Dictionary<string,string[]> session=new Dictionary<string,string[]>();
    internal static string[] GetList(string name,bool demo)
    {
        if(demo){string[] contents;return session.TryGetValue(name,out contents)?contents:new string[0];}
        try{
            var saved=AppStorage.Load(AppStorage.Data,"pref-"+name);
            if(saved!=null)return saved.Split('\0');
            // A deliberately blank profile must never inherit DNS or route preferences
            // from the registry. The old registry key itself always remains read-only.
            if(AppStorage.Load(AppStorage.Data,"independent")!=null)return new string[0];
            using(var key=Registry.CurrentUser.OpenSubKey(Key)){
                var bytes=key==null?null:key.GetValue(name) as byte[];
                if(bytes==null || bytes.Length>65536)return new string[0];
                var decoded=ProtectedData.Unprotect(bytes,Encoding.UTF8.GetBytes(name),DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(decoded).Split('\0');
            }
        }catch(Exception e){System.Diagnostics.Debug.WriteLine(e.GetType().Name);return new string[0];}
    }
    internal static void SetList(string name,string[] values,bool demo)
    {
        if(demo){session[name]=values;return;}
        string text=String.Join("\0",values);
        if(text.Length>12000 || values.Any(x=>x.IndexOf('\0')>=0))throw new ArgumentException("选项内容过长或格式不正确。");
        AppStorage.Save(AppStorage.Data,"pref-"+name,text);
    }
    private readonly Window host;
    private readonly bool sample;
    private readonly string[] keys={"Canvas","Surface","Ink","Muted","Line","InputEdge","Tint","Subtle","Teal","ActionBlue","Risk","RiskBg","Warning","WarningBg","DangerFill","Faint","OnAction"};
    private readonly string[] dark={"#101723","#182231","#E9EFF9","#B0C0D6","#354459","#51657F","#243E66","#202D40","#9BC1FF","#255BC3","#FFACA0","#482928","#FFCA83","#44301D","#AF3B31","#8495AF","#FFFFFF"};
    private readonly Color[] light;
    // A live binding prevents WPF templates from freezing a shared brush on first use.
    private readonly System.Collections.ObjectModel.ObservableCollection<Color> palette=new System.Collections.ObjectModel.ObservableCollection<Color>();
    private string theme="System";
    internal bool Compact {get;private set;}
    internal bool Motion {get;private set;}
    internal bool Dark {get;private set;}
    internal event Action Changed;
    internal event Action<PerformanceMode> PerformanceChanged;
    internal Action OpenData;
    internal Action OpenInfo;
    internal Action OpenRules;
    internal PerformanceMode Performance {get;private set;}
    internal static string ModeName(PerformanceMode value)
    {return value==PerformanceMode.Fast?"极速":value==PerformanceMode.Eco?"节能":"均衡";}
    internal void SelectPerformance(PerformanceMode value)
    {
        if(!Enum.IsDefined(typeof(PerformanceMode),value))throw new ArgumentOutOfRangeException("value");
        SetList("Performance",new[]{value.ToString()},sample);
        Performance=value;
        var changed=PerformanceChanged;
        if(changed!=null)changed(value);
    }
    internal readonly List<string> Recent=new List<string>();
    internal readonly List<string> Pins=new List<string>();
    internal StudioSettings(Window window,bool demo)
    {
        host=window;sample=demo;
        PerformanceMode current;
        if(Enum.TryParse(GetList("Performance",demo).FirstOrDefault(),out current) && Enum.IsDefined(typeof(PerformanceMode),current))Performance=current;
        var pref=GetList("Appearance",demo);
        if(pref.Length==3 && new[]{"System","Light","Dark"}.Contains(pref[0])){
            theme=pref[0];Compact=pref[1]=="1";Motion=pref[2]=="1";
        }else Motion=true;
        Pins.AddRange(GetList("Pins",demo).Where(s=>s!="").Distinct().Take(8));
        light=keys.Select(k=>((SolidColorBrush)host.Resources[k]).Color).ToArray();
        for(int i=0;i<keys.Length;i++){
            palette.Add(light[i]);
            var brush=new SolidColorBrush();
            System.Windows.Data.BindingOperations.SetBinding(brush,SolidColorBrush.ColorProperty,
                new System.Windows.Data.Binding("["+i+"]"){Source=palette,Mode=System.Windows.Data.BindingMode.OneWay});
            host.Resources[keys[i]]=brush;
        }
        host.Resources["Studio"]=this;
        Apply();
        if(!demo){
            SystemEvents.UserPreferenceChanged+=PreferenceChanged;
            host.Closed+=delegate{SystemEvents.UserPreferenceChanged-=PreferenceChanged;};
        }
    }
    private void PreferenceChanged(object sender,UserPreferenceChangedEventArgs e)
    {
        if(!host.Dispatcher.HasShutdownStarted)host.Dispatcher.BeginInvoke(new Action(Apply));
    }
    internal void Apply()
    {
        Dark=theme=="Dark";
        if(theme=="System" && !sample) {
            try{Dark=Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1))==0;}
            catch(UnauthorizedAccessException){Dark=false;}
        }
        ApplyPalette(SystemParameters.HighContrast);
    }
    internal void ApplyPalette(bool highContrast)
    {
        for(int i=0;i<keys.Length;i++){
            Color value=highContrast?ContrastColor(keys[i]):Dark?(Color)ColorConverter.ConvertFromString(dark[i]):light[i];
            if(palette[i]!=value)palette[i]=value;
        }
        if(Changed!=null)Changed();
    }
    private static Color ContrastColor(string name)
    {
        switch(name){
            case "Canvas":case "Surface":case "Tint":case "Subtle":case "RiskBg":case "WarningBg":
                return SystemColors.WindowColor;
            case "ActionBlue":case "DangerFill":return SystemColors.HighlightColor;
            case "OnAction":return SystemColors.HighlightTextColor;
            default:return SystemColors.WindowTextColor;
        }
    }
    internal void TogglePin(string kind)
    {
        if(!Pins.Remove(kind)){if(Pins.Count>=8)Pins.RemoveAt(Pins.Count-1);Pins.Insert(0,kind);}
        SetList("Pins",Pins.ToArray(),sample);
    }
    internal void Visit(string kind)
    {
        Recent.Remove(kind);Recent.Insert(0,kind);if(Recent.Count>5)Recent.RemoveAt(5);
    }
    internal void Fade(FrameworkElement panel)
    {
        if(Motion && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            panel.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(.82,1,TimeSpan.FromMilliseconds(105)){FillBehavior=FillBehavior.Stop});
        else panel.BeginAnimation(UIElement.OpacityProperty,null);
    }
    internal void Show(Button target,Action<string> error)
    {
        var menu=new ContextMenu{PlacementTarget=target,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
        Action<string,bool,Action> add=(title,check,update)=>{
            var item=new MenuItem{Header=title,IsChecked=check,IsCheckable=true};
            item.Click+=delegate{
                update();Apply();
                try {SetList("Appearance",new[]{theme,Compact?"1":"0",Motion?"1":"0"},sample);}
                catch(Exception e){error("本次设置已应用，偏好未保存。"+e.GetBaseException().Message);}
            };
            menu.Items.Add(item);
        };
        var speed=new MenuItem{Header="性能模式   ·   "+ModeName(Performance)};
        foreach(PerformanceMode mode in Enum.GetValues(typeof(PerformanceMode))){
            var selected=mode;
            string note=mode==PerformanceMode.Balanced?"首屏就绪后预热，空闲 90 秒释放":
                mode==PerformanceMode.Fast?"保留一个查询进程，响应更快":"按需启动，空闲 6 秒释放";
            var choice=new MenuItem{Header=ModeName(mode)+"   ·   "+note,IsCheckable=true,IsChecked=Performance==mode};
            choice.Click+=delegate{try{SelectPerformance(selected);}catch(Exception ex){error("性能设置未保存。"+ex.GetBaseException().Message);}};
            speed.Items.Add(choice);
        }
        menu.Items.Add(speed);
        if(OpenData!=null){var data=new MenuItem{Header="本地数据与迁移…"};data.Click+=delegate{OpenData();};menu.Items.Add(data);}
        if(OpenRules!=null){var rules=new MenuItem{Header="自动化规则…"};rules.Click+=delegate{OpenRules();};menu.Items.Add(rules);}
        menu.Items.Add(new Separator());
        add("跟随系统",theme=="System",()=>theme="System");
        add("浅色",theme=="Light",()=>theme="Light");
        add("深色",theme=="Dark",()=>theme="Dark");
        menu.Items.Add(new Separator());
        add("紧凑布局",Compact,()=>Compact=!Compact);
        add("切页过渡动画",Motion,()=>Motion=!Motion);
        if(OpenInfo!=null){
            menu.Items.Add(new Separator());
            var info=new MenuItem{Header="关于网管 · 源码与许可…"};
            info.Click+=delegate{OpenInfo();};menu.Items.Add(info);
        }
        menu.IsOpen=true;
    }
}
