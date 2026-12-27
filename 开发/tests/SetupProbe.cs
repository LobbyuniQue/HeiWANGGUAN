using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Exercise the actual wizard and extraction branch only. Never invoke Install().
internal static class SetupProbe
{
    static string Hash(string file){using(var sha=SHA256.Create())using(var f=File.OpenRead(file))return BitConverter.ToString(sha.ComputeHash(f));}
    static bool UsesSubset(Drawing drawing)
    {
        var word=drawing as GlyphRunDrawing;
        if(word!=null)return word.GlyphRun.GlyphTypeface.FontUri.ToString().EndsWith("/fonts/han.ttf",StringComparison.OrdinalIgnoreCase)
            && !word.GlyphRun.GlyphIndices.Contains((ushort)0);
        var group=drawing as DrawingGroup;
        return group!=null && group.Children.Any(x=>UsesSubset(x));
    }
    static bool HasEmbeddedRun(Visual visual)
    {
        if(UsesSubset(VisualTreeHelper.GetDrawing(visual)))return true;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(visual);i++){
            var child=VisualTreeHelper.GetChild(visual,i) as Visual;
            if(child!=null && HasEmbeddedRun(child))return true;
        }
        return false;
    }
    static bool RequiresSubset(Assembly asm)
    {
        var native=asm.GetType("OfflineFont",true).GetMethod("Native",BindingFlags.NonPublic|BindingFlags.Static);
        var language=(string)native.Invoke(null,new object[]{"zh","en"});
        if(language!="zh" && language!="en")throw new Exception("Unexpected native caption language.");
        return language=="en";
    }
    static void CheckFallback(Assembly asm,string output,bool setup,bool force)
    {
        // Only a test message is displayed offscreen. No setup/rule action is bound to this window.
        var fonts=asm.GetType("OfflineFont",true);
        var create=fonts.GetMethod("CreatePrompt",BindingFlags.Static|BindingFlags.NonPublic);
        var prompt=fonts.GetMethod("PromptResult",BindingFlags.Static|BindingFlags.NonPublic);
        var family=(FontFamily)fonts.GetProperty("Family",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null,null);
        var file=new Uri(family.BaseUri,"fonts/han.ttf");
        foreach(var kind in new[]{MessageBoxButton.YesNo,MessageBoxButton.OKCancel,MessageBoxButton.OK})
        foreach(var decision in new[]{"close","default","accept"}){
            var text=setup?"将用网管替换这台电脑上的 Windows 网络工具和开始菜单入口。\n原用户资料保留。":"首次必须在 60 秒内手动保留，之后每次均须通过业务验证。";
            var title=setup?"确认接替旧版":"逐条授权";
            var box=(Window)create.Invoke(null,new object[]{null,text,title,kind,MessageBoxImage.Warning});
            box.WindowStartupLocation=WindowStartupLocation.Manual;box.Left=box.Top=-15000;box.ShowInTaskbar=false;
            box.ShowActivated=false;
            var root=(DockPanel)box.Content;
            var bar=root.Children.OfType<StackPanel>().Single();
            var options=bar.Children.OfType<Button>().ToArray();
            if(!box.FontFamily.Source.Contains("Offline Han UI"))throw new Exception("Missing fallback");
            // Simulate a machine without YaHei. Preserve the font URI used in production.
            if(force){
                box.FontFamily=new FontFamily(family.BaseUri,"./fonts/#Offline Han UI, Segoe UI");
                foreach(var b in options)b.FontFamily=box.FontFamily;
            }
            var safe=options.Last();
            if(options.Length!=(kind==MessageBoxButton.OK?1:2) || !safe.IsDefault || !safe.IsCancel ||
                (options.Length==2 && options[0].IsDefault))throw new Exception("Expected a non-destructive default");
            if(kind!=MessageBoxButton.OK && !new[]{"否","取消"}.Contains((string)safe.Content))throw new Exception("Unsafe default label");
            Exception fault=null;
            box.ContentRendered+=delegate{
                try{
                    if(!box.IsVisible || !safe.IsVisible || !root.IsArrangeValid ||
                        !box.FontFamily.Source.Contains("Offline Han UI"))throw new InvalidOperationException("Offscreen fallback unavailable");
                    if(kind==MessageBoxButton.YesNo && decision=="close"){
                        if(!HasEmbeddedRun(root.Children.OfType<TextBlock>().Single()) || options.Any(b=>!HasEmbeddedRun(b)))
                            throw new Exception("Prompt heading or buttons not rendered with the offline font.");
                        var margin=root.Margin;
                        var image=new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth+margin.Left+margin.Right),
                            (int)Math.Ceiling(root.ActualHeight+margin.Top+margin.Bottom),96,96,PixelFormats.Pbgra32);
                        var layer=new DrawingVisual();
                        using(var paint=layer.RenderOpen()){
                            paint.DrawRectangle(box.Background,null,new Rect(0,0,image.PixelWidth,image.PixelHeight));
                            paint.DrawRectangle(new VisualBrush(root),null,new Rect(margin.Left,margin.Top,root.ActualWidth,root.ActualHeight));
                        }
                        image.Render(layer);
                        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
                        using(var stream=File.Create(Path.Combine(output,setup?"setup-confirm.png":"rule-confirm.png")))png.Save(stream);
                    }
                    if(decision=="close")box.Close();
                    else (decision=="default"?safe:options[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }catch(Exception e){fault=e;if(box.IsVisible)box.Close();}
            };
            var limit=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(8)};
            limit.Tick+=delegate{limit.Stop();fault=new TimeoutException();if(box.IsVisible)box.Close();};
            limit.Start();
            MessageBoxResult result;
            try{result=(MessageBoxResult)prompt.Invoke(null,new object[]{box,kind});}
            finally{limit.Stop();}
            if(fault!=null)throw fault;
            var expected=kind==MessageBoxButton.OK?MessageBoxResult.OK:
                kind==MessageBoxButton.YesNo?(decision=="accept"?MessageBoxResult.Yes:MessageBoxResult.No):
                decision=="accept"?MessageBoxResult.OK:MessageBoxResult.Cancel;
            if(result!=expected)throw new Exception("Fallback result mismatch: "+kind+"/"+decision);
        }
        var resource=Application.GetResourceStream(file);
        if(resource==null)throw new IOException("No packaged font at "+file);
        using(var stream=resource.Stream)if(stream.ReadByte()<0)throw new IOException("Font resource empty");
        var glyphs=new GlyphTypeface(file).CharacterToGlyphMap;
        if("网管请核对是否确定取消错误".Any(ch=>!glyphs.ContainsKey(ch)))throw new InvalidOperationException("Missing prompt glyph");
        Console.WriteLine((setup?"Setup":"Application")+(force?" fallback":" automatic fallback")+
            ": embedded glyphs, modal close, safe default and explicit test action verified.");
    }
    [STAThread]
    static int Main(string[] args)
    {
        try{
            string output=args[2];
            if(Directory.GetFileSystemEntries(output).Length!=0)throw new IOException("Expected a new test directory.");
            var asm=Assembly.LoadFrom(args[0]);
            var pkg=asm.GetType("PackageContent",true);
            var extract=pkg.GetMethod("Extract",BindingFlags.Static|BindingFlags.NonPublic);
            var path=(string)extract.Invoke(null,new object[]{output});
            if(!File.Exists(path)||Hash(path)!=Hash(args[1])||Directory.GetFileSystemEntries(output).Length!=1)
                throw new Exception("Unexpected extracted file.");
            extract.Invoke(null,new object[]{output});
            if(Directory.GetFileSystemEntries(output).Length!=1 || Hash(path)!=Hash(args[1]))throw new Exception("Retry failed.");
            Console.WriteLine("Extraction verified twice, exactly one byte-identical application.");
            var conflict=Directory.CreateDirectory(Path.Combine(output,"existing")).FullName;
            string keep=Path.Combine(conflict,Path.GetFileName(path));
            File.WriteAllText(keep,"existing");
            try{extract.Invoke(null,new object[]{conflict});throw new Exception("Should have refused overwrite.");}
            catch(TargetInvocationException e){if(!(e.GetBaseException() is IOException)||File.ReadAllText(keep)!="existing")throw;}
            string leaf=Path.GetFileName(path);
            foreach(int target in new[]{259,260}){
                string prefix=Path.Combine(output,"中文 空格 "+target);
                int padding=target-prefix.Length-leaf.Length-2;
                if(padding<1||padding>240)throw new InvalidOperationException("Choose a shorter test root.");
                string folder=Directory.CreateDirectory(Path.Combine(prefix,new string('长',padding))).FullName;
                if(Path.Combine(folder,leaf).Length!=target)throw new Exception("Wrong path fixture.");
                try{
                    string extracted=(string)extract.Invoke(null,new object[]{folder});
                    if(target!=259||Hash(extracted)!=Hash(args[1]))throw new Exception("Unexpected boundary extraction.");
                    extract.Invoke(null,new object[]{folder});
                    if(Directory.GetFileSystemEntries(folder).Length!=1)throw new Exception("Transient file left behind.");
                }catch(TargetInvocationException e){
                    if(target!=260||!(e.GetBaseException() is PathTooLongException)||
                        Directory.GetFileSystemEntries(folder).Length!=0)throw;
                }
            }
            Console.WriteLine("Portable target 259: verified and reopened. 260: refused before file creation.");
            // A profile can have a short LocalAppData and a redirected, much longer TEMP.
            var previousTemp=Environment.GetEnvironmentVariable("TEMP");
            var previousTmp=Environment.GetEnvironmentVariable("TMP");
            var longTemp=Directory.CreateDirectory(Path.Combine(output,new string('临',231-output.Length))).FullName;
            var shortTarget=Directory.CreateDirectory(Path.Combine(output,"短目录")).FullName;
            try{
                Environment.SetEnvironmentVariable("TEMP",longTemp);
                Environment.SetEnvironmentVariable("TMP",longTemp);
                if(Path.GetTempPath().Length<230)throw new Exception("TEMP fixture not effective.");
                var extracted=(string)extract.Invoke(null,new object[]{shortTarget});
                if(Hash(extracted)!=Hash(args[1])||Directory.GetFileSystemEntries(longTemp).Length!=0)
                    throw new Exception("Long temporary directory caused partial extraction.");
            }finally{
                Environment.SetEnvironmentVariable("TEMP",previousTemp);
                Environment.SetEnvironmentVariable("TMP",previousTmp);
            }
            Console.WriteLine("Redirected 232-character TEMP: private extraction completed, staging cleaned.");
            var catalog=asm.GetType("LegacyInstall",true);
            var flags=BindingFlags.Static|BindingFlags.NonPublic;
            var match=catalog.GetMethod("Match",flags);
            var allow=catalog.GetMethod("Approved",flags);
            var id="{E9781DE4-EA89-49B0-A8D7-5A2A7BABC4FC}";
            var old=match.Invoke(null,new object[]{id,"4.0.0"});
            if(!(bool)allow.Invoke(null,new object[]{old,id}) || (bool)allow.Invoke(null,new object[]{old,""}) ||
                (bool)allow.Invoke(null,new object[]{old,Guid.NewGuid().ToString("B")}) ||
                (bool)allow.Invoke(null,new object[]{null,id}) || !(bool)allow.Invoke(null,new object[]{null,""}))
                throw new Exception("Invalid replacement consent");
            foreach(var wrong in new[]{new[]{id,"4.0.1"},new[]{Guid.NewGuid().ToString("B"),"4.0.0"}}){
                try{match.Invoke(null,wrong);throw new Exception("Unexpected legacy match");}
                catch(TargetInvocationException e){if(!(e.GetBaseException() is InvalidDataException))throw;}
            }
            foreach(string file in new[]{"LICENSE","OFL.txt"}){
                using(var source=asm.GetManifestResourceStream(file))
                using(var app=Assembly.LoadFrom(args[1]).GetManifestResourceStream(file))
                using(var sha=SHA256.Create())
                    if(!sha.ComputeHash(source).SequenceEqual(sha.ComputeHash(app)))throw new Exception("License texts differ");
            }
            var program=Assembly.LoadFrom(args[1]);
            CheckFallback(asm,output,true,true);
            CheckFallback(program,output,false,true);
            bool lacksHan=RequiresSubset(asm);
            if(RequiresSubset(program)!=lacksHan)throw new Exception("Caption language mismatch.");
            if(lacksHan){
                CheckFallback(asm,output,true,false);
                CheckFallback(program,output,false,false);
            }else Console.WriteLine("Native Chinese available. Automatic fallback needs a machine without the system fonts.");
            var wizard=asm.GetType("InstallerWindow",true);
            var instance=Activator.CreateInstance(wizard,true);
            var w=(Window)wizard.GetField("Window",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(instance);
            foreach(string control in new[]{"Install","Extract","Info","Close"})if(!(w.FindName(control) is Button))throw new Exception("Missing "+control);
            if(!((Button)w.FindName("Install")).IsEnabled || !((Button)w.FindName("Extract")).IsEnabled)
                throw new Exception("Unsupported test environment: "+((TextBlock)w.FindName("Status")).Text);
            var root=(FrameworkElement)w.Content;
            foreach(var dim in new[]{new Size(665,497),new Size(640,455),new Size(530,375)}){
                root.Measure(dim);root.Arrange(new Rect(dim));root.UpdateLayout();
                var canvas=new RenderTargetBitmap((int)dim.Width,(int)dim.Height,96,96,PixelFormats.Pbgra32);
                canvas.Render(root);
                if(lacksHan && dim.Width==665){
                    if(w.Title!="HeiWANGGUAN - Setup")throw new Exception("Setup title did not use the native fallback.");
                    foreach(string name in new[]{"Install","Extract","Info","Close"})
                        if(!HasEmbeddedRun((Button)w.FindName(name)))throw new Exception("Missing automatic wizard font: "+name);
                    Console.WriteLine("Verified automatic title and embedded runs on all four wizard buttons.");
                }
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(canvas));
                using(var stream=File.Create(Path.Combine(output,"setup-"+dim.Width+".png")))encoder.Save(stream);
            }
            var update=wizard.GetMethod("UpdateColors",BindingFlags.Instance|BindingFlags.NonPublic);
            update.Invoke(instance,new object[]{true});root.UpdateLayout();
            if(((SolidColorBrush)w.Foreground).Color!=SystemColors.WindowTextColor ||
                ((SolidColorBrush)w.Background).Color!=SystemColors.WindowColor ||
                ((SolidColorBrush)w.Resources["OnMark"]).Color!=SystemColors.HighlightTextColor)
                throw new Exception("Installer accessible palette mismatch");
            update.Invoke(instance,new object[]{SystemParameters.HighContrast});
            w.Close();
            Console.WriteLine("Conflict preserved, actual WPF wizard rendered in three sizes. Install was not invoked.");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}
