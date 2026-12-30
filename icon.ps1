# Значок Sakura Clip: цветок семейства Sakura на тёмном круге
Add-Type -AssemblyName PresentationCore,WindowsBase
$petal=[Windows.Media.Geometry]::Parse('M100 98C84 78 78 54 88 38 93 30 99 34 100 44 101 34 107 30 112 38 122 54 116 78 100 98Z')
function C($h){ [Windows.Media.ColorConverter]::ConvertFromString($h) }
$png=@()
foreach($n in 16,20,24,32,48,64,128,256){
 $v=New-Object Windows.Media.DrawingVisual; $d=$v.RenderOpen(); $z=if($n -le 32){1.42}else{1.24}
 $d.PushTransform((New-Object Windows.Media.ScaleTransform ($n/200),($n/200)))
 $bg=New-Object Windows.Media.LinearGradientBrush (C '#1B2A6B'),(C '#0B0F19'),60; $d.DrawRoundedRectangle($bg,$null,(New-Object Windows.Rect 4,4,192,192),52,52)
 $d.PushTransform((New-Object Windows.Media.ScaleTransform $z,$z,100,100))
 $g=New-Object Windows.Media.LinearGradientBrush; $g.StartPoint='0.3,0'; $g.EndPoint='0.7,1'; $g.GradientStops.Add((New-Object Windows.Media.GradientStop (C '#FFFFFF'),0)); $g.GradientStops.Add((New-Object Windows.Media.GradientStop (C '#A9B8D4'),1))
 0..4 | % { $d.PushTransform((New-Object Windows.Media.RotateTransform ($_*72),100,100)); $d.DrawGeometry($g,$null,$petal); $d.Pop() }
 $d.DrawEllipse((New-Object Windows.Media.SolidColorBrush (C '#3B5BFD')),$null,(New-Object Windows.Point 100,100),17,17)
 $d.Close(); $b=New-Object Windows.Media.Imaging.RenderTargetBitmap $n,$n,96,96,([Windows.Media.PixelFormats]::Pbgra32); $b.Render($v)
 $e=New-Object Windows.Media.Imaging.PngBitmapEncoder; $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b)); $m=New-Object IO.MemoryStream; $e.Save($m); $png+=,@($n,$m.ToArray()) }
$w=New-Object IO.BinaryWriter ([IO.File]::Create((Join-Path $PSScriptRoot 'app\sakura-clip.ico'))); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$png.Count); $off=6+16*$png.Count
foreach($p in $png){ $s=if($p[0] -eq 256){0}else{$p[0]}; $w.Write([byte]$s); $w.Write([byte]$s); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$p[1].Length); $w.Write([int]$off); $off+=$p[1].Length }
foreach($p in $png){ $w.Write([byte[]]$p[1]) }; $w.Dispose()
