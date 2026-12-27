using System;
using System.Windows;
using System.Windows.Media;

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
                var root=new Uri("pack://application:,,,/"+name+";component/",UriKind.Absolute);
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
    internal static void Apply(Window window,string section="")
    {
        window.FontFamily=Family;
        window.Title=Native(window.Title,"HeiWANGGUAN"+(section==""?"":" - "+section));
    }
}
