$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
Add-Type -AssemblyName System.Drawing
function Get-MonitorIconBytes([Drawing.Bitmap]$source,[int]$size){
        $bmp=[Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppPArgb)
        $g=[Drawing.Graphics]::FromImage($bmp)
        $data=[IO.MemoryStream]::new()
        try{
            $g.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.PixelOffsetMode=[Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $h=[Math]::Round($size*$source.Height/$source.Width)
            $g.DrawImage($source,[Drawing.Rectangle]::new(0,[int](($size-$h)/2),$size,[int]$h))
            $bmp.Save($data,[Drawing.Imaging.ImageFormat]::Png)
            return ,$data.ToArray()
        } finally {$data.Dispose();$g.Dispose();$bmp.Dispose()}
}
$source=[Drawing.Bitmap]::new((Join-Path $PSScriptRoot 'DrakoMonitor.png'))
$sizes=16,20,24,32,40,48,64,96,128,256
$images=[Collections.Generic.List[byte[]]]::new()
try {
    foreach($size in $sizes){$images.Add((Get-MonitorIconBytes $source $size))}
} finally {$source.Dispose()}
$w=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'monitor.ico')))
try{
    $w.Write([uint16]0);$w.Write([uint16]1);$w.Write([uint16]$sizes.Count)
    $offset=6+16*$sizes.Count
    for($i=0;$i -lt $sizes.Count;$i++){
        $sz=[byte]($sizes[$i]%256)
        $w.Write($sz);$w.Write($sz);$w.Write([uint16]0)
        $w.Write([uint16]1);$w.Write([uint16]32)
        $w.Write([int]$images[$i].Length);$w.Write([int]$offset)
        $offset+=$images[$i].Length
    }
    foreach($bytes in $images){$w.Write([byte[]]$bytes)}
}finally{$w.Dispose()}
$lib="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs=@('mscorlib','System','System.Core','System.ServiceProcess','System.Drawing','System.Windows.Forms','System.Xml','System.Security','System.Net.Http','System.Xaml','System.Web.Extensions','WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework') | ForEach-Object { "/reference:$lib\$_.dll" }
$csc=(Get-ChildItem "$env:ProgramFiles\dotnet\sdk\*\Roslyn\bincore\csc.dll" | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$fonts=Join-Path $PSScriptRoot 'Drako Monitor.g.resources'
$googleFile=Join-Path $PSScriptRoot 'obj\google.txt'
$writer=[Resources.ResourceWriter]::new($fonts)
try{
    $sshIcon=[Drawing.Bitmap]::new((Join-Path $PSScriptRoot 'DrakoSSH.png'))
    try {
        $writer.AddResource('images/ssh.png',[IO.MemoryStream]::new((Get-MonitorIconBytes $sshIcon 176)),$true)
    } finally {$sshIcon.Dispose()}
    foreach($face in 'Regular','SemiBold'){
        $file="Inter-$face.ttf"
        $writer.AddResource("fonts/"+$file.ToLowerInvariant(),[IO.File]::OpenRead((Join-Path $PSScriptRoot $file)),$true)
    }
}finally{$writer.Dispose()}
try{
$helper=Join-Path $PSScriptRoot 'obj\DrakoVpnModes.exe'
New-Item -ItemType Directory -Path (Split-Path $helper) -Force | Out-Null
dotnet $csc /noconfig /nologo /nostdlib /langversion:latest /optimize+ /deterministic /target:winexe /platform:x64 /codepage:65001 /win32manifest:app.manifest /win32icon:monitor.ico /define:MODE_SERVICE /main:ModeService /resource:vpn-server.sh,vpn-server.sh "/out:$helper" @refs Main.cs Navigation.cs Operations.cs Maintenance.cs UpdateReports.cs Packages.cs TerminalStyle.cs Speed.cs Charts.cs Benchmark.cs BenchmarkReport.cs MonitorMcp.cs Diagnostics.cs PerformanceAudit.cs McpLogs.cs ReportArchive.cs RunHistory.cs QueryPeriods.cs McpSettings.cs Health.cs Insights.cs Feed.cs Pages.cs Profile.cs Portable.cs History.cs Setup.cs Wizard.cs Security.cs Account.cs AccountGoogle.cs AccountNeighbours.cs AccountPanel.cs Design.cs Language.cs Demo.cs Preferences.cs Appearance.cs Wallpaper.cs Vpn.cs VpnModes.cs VpnBoot.cs VpnSwitch.cs TunnelLock.cs ModeService.cs
if($LASTEXITCODE -ne 0){throw 'VPN service build failed'}
$art=foreach($file in 'cocoa.png','flight.png','nap.png'){
    $path=Join-Path $PSScriptRoot "DragonArt/$file"
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw "Missing dragon wallpaper $file"}
    "/resource:$path,dragon-$file"
}
# Values for Google sign-in come from the environment and never from the repository.
$google=@(foreach($name in 'DRAKO_GOOGLE_CLIENT_ID','DRAKO_GOOGLE_CLIENT_SECRET','DRAKO_FIREBASE_API_KEY'){"$([Environment]::GetEnvironmentVariable($name))".Trim()})
$signIn=@()
if($google -contains ''){Write-Warning 'Google sign-in is off in this build: its environment values are not set'}
else{[IO.File]::WriteAllLines($googleFile,[string[]]$google);$signIn=@("/resource:$googleFile,google.txt")}
dotnet $csc @art @signIn /noconfig /nologo /nostdlib /langversion:latest /optimize+ /deterministic /target:winexe /platform:x64 /codepage:65001 /win32manifest:app.manifest /win32icon:monitor.ico '/resource:Drako Monitor.g.resources,Drako Monitor.g.resources' /resource:Inter-OFL.txt,Inter-OFL.txt /resource:vpn-server.sh,vpn-server.sh /resource:ne_110m_admin_0_countries.geojson,world.geojson /resource:biskvit.png,biskvit.png /resource:biskvit-poses.png,biskvit-poses.png /resource:bench.py,bench.py /resource:replay.py,replay.py /resource:stale.py,stale.py /resource:compat.py,compat.py /resource:collect.py,collect.py /resource:counters.py,counters.py /resource:minute.py,minute.py /resource:minute-install.sh,minute-install.sh /resource:nginx-setup.py,nginx-setup.py /resource:setup.sh,setup.sh /resource:vpn-gateway.go,vpn-gateway.go /resource:languages.tsv,languages.tsv /resource:monitor.ico,monitor.ico '/out:Drako Monitor.exe' "/resource:$helper,DrakoVpnModes.exe" @refs Main.cs Navigation.cs Operations.cs Maintenance.cs UpdateReports.cs Packages.cs TerminalStyle.cs Speed.cs Charts.cs Benchmark.cs BenchmarkReport.cs MonitorMcp.cs Diagnostics.cs PerformanceAudit.cs McpLogs.cs ReportArchive.cs RunHistory.cs QueryPeriods.cs McpSettings.cs Health.cs Insights.cs Feed.cs Pages.cs Profile.cs Portable.cs History.cs Setup.cs Wizard.cs Security.cs Account.cs AccountGoogle.cs AccountNeighbours.cs AccountPanel.cs Design.cs Language.cs Demo.cs Preferences.cs Appearance.cs Wallpaper.cs Vpn.cs VpnModes.cs VpnBoot.cs VpnSwitch.cs TunnelLock.cs ModeService.cs
if($LASTEXITCODE -ne 0){throw 'Build failed'}
}finally{
    Remove-Item -LiteralPath $fonts
    if(Test-Path -LiteralPath $googleFile){Remove-Item -LiteralPath $googleFile}
}
Get-Item -LiteralPath 'Drako Monitor.exe' | Select-Object FullName,Length
