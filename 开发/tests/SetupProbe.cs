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
            Console.WriteLine("Conflict preserved, actual WPF wizard rendered in two sizes. Install was not invoked.");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}
