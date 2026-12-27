#requires -Version 5.1
# Rebuild the multi-resolution icon using the application's own vector mark.
[CmdletBinding()]
param([string]$Output,[string]$Preview)
if(!$Output){$Output=Join-Path $PSScriptRoot 'src\app.ico'}
$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationCore,WindowsBase
[xml]$page=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'src\NetworkWindow.xaml'))
$mark=$page.SelectSingleNode("//*[@Name='Brand']/*[local-name()='Border']//*[local-name()='Canvas']")
if(!$mark){throw 'Brand mark not found.'}
$tint=$page.SelectSingleNode("//*[local-name()='SolidColorBrush' and @*[local-name()='Key' and .='ActionBlue']]")
$brush=[Windows.Media.BrushConverter]::new().ConvertFromInvariantString($tint.Color)
$white=[Windows.Media.Brushes]::White
$geometry=[Windows.Media.Geometry]::Parse($mark.Path.Data)
$sizes=16,20,24,32,40,48,64,80,96,128,256
$images=foreach($size in $sizes){
    $visual=[Windows.Media.DrawingVisual]::new()
    $pen=[Windows.Media.Pen]::new($white,$(if($size -le 20){2.75}else{[double]$mark.Path.StrokeThickness}))
    $pen.LineJoin='Round';$pen.StartLineCap='Round';$pen.EndLineCap='Round'
    $drawing=$visual.RenderOpen()
    try{
        $scale=4*$size/36
        $drawing.PushTransform([Windows.Media.ScaleTransform]::new($scale,$scale))
        $drawing.DrawRoundedRectangle($brush,$null,[Windows.Rect]::new(0,0,36,36),10,10)
        $drawing.PushTransform([Windows.Media.TranslateTransform]::new(3,3))
        $drawing.DrawGeometry($null,$pen,$geometry)
        foreach($dot in $mark.Ellipse){
            $radius=[double]$dot.Width/2
            $pos=[Windows.Point]::new(([double]$dot.'Canvas.Left'+$radius),([double]$dot.'Canvas.Top'+$radius))
            $drawing.DrawEllipse($white,$null,$pos,$radius,$radius)
        }
        $drawing.Pop();$drawing.Pop()
    }finally{$drawing.Close()}
    $canvas=[Windows.Media.Imaging.RenderTargetBitmap]::new(4*$size,4*$size,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $canvas.Render($visual)
    $image=[Windows.Media.Imaging.TransformedBitmap]::new($canvas,[Windows.Media.ScaleTransform]::new(0.25,0.25))
    $enc=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
    $stream=[IO.MemoryStream]::new()
    try{
        $enc.Save($stream)
        if($Preview -and $size -eq 256){[IO.File]::WriteAllBytes($Preview,$stream.ToArray())}
        [pscustomobject]@{Pixels=$size;Data=$stream.ToArray()}
    }finally{$stream.Dispose()}
}
$stream=[IO.MemoryStream]::new()
$writer=[IO.BinaryWriter]::new($stream)
try{
    $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$images.Count)
    $offset=6+16*$images.Count
    foreach($icon in $images){
        $side=[byte]($icon.Pixels%256)
        $writer.Write($side);$writer.Write($side);$writer.Write([uint16]0)
        $writer.Write([uint16]1);$writer.Write([uint16]32)
        $writer.Write([uint32]$icon.Data.Length);$writer.Write([uint32]$offset)
        $offset+=$icon.Data.Length
    }
    foreach($icon in $images){$writer.Write([byte[]]$icon.Data)}
    $writer.Flush()
    if($offset -ne $stream.Length){throw 'Incorrect icon offsets.'}
    [IO.File]::WriteAllBytes($Output,$stream.ToArray())
}finally{$writer.Dispose();$stream.Dispose()}
