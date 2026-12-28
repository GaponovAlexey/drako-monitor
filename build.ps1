# -Release <new folder> also writes the four files that the Drako update storage needs. It uploads nothing.
param([string]$Release)
$ErrorActionPreference='Stop'
if($Release){
    $Release=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Release)
    if(Test-Path -LiteralPath $Release){throw "$Release already exists"}
}
Set-Location -LiteralPath $PSScriptRoot
if($Release){
    if(git status --porcelain --untracked-files=no){throw 'Commit the changes first: the release names the commit it is built from'}
    $commit="$(git rev-parse HEAD)".Trim()
    if($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$'){throw 'The commit is unknown'}
}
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
dotnet $csc /noconfig /nologo /nostdlib /langversion:latest /optimize+ /deterministic /target:winexe /platform:x64 /codepage:65001 /win32manifest:app.manifest /win32icon:monitor.ico /define:MODE_SERVICE /main:ModeService /resource:vpn-server.sh,vpn-server.sh "/out:$helper" @refs Main.cs Navigation.cs Operations.cs Maintenance.cs UpdateReports.cs Packages.cs TerminalStyle.cs Speed.cs Charts.cs Benchmark.cs BenchmarkReport.cs MonitorMcp.cs Diagnostics.cs PerformanceAudit.cs McpLogs.cs ReportArchive.cs RunHistory.cs QueryPeriods.cs McpSettings.cs Health.cs Insights.cs Feed.cs Pages.cs Profile.cs Portable.cs History.cs Setup.cs Wizard.cs Security.cs Account.cs AccountGoogle.cs AccountNeighbours.cs AccountReleases.cs AccountHost.cs Place.cs AccountPanel.cs Design.cs Language.cs Demo.cs Preferences.cs Appearance.cs Wallpaper.cs Vpn.cs VpnModes.cs VpnBoot.cs VpnSwitch.cs TunnelLock.cs ModeService.cs
if($LASTEXITCODE -ne 0){throw 'VPN service build failed'}
$art=foreach($file in 'cocoa.png','flight.png','nap.png'){
    $path=Join-Path $PSScriptRoot "DragonArt/$file"
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw "Missing dragon wallpaper $file"}
    "/resource:$path,dragon-$file"
}
# Values for Google sign-in come from the environment or from the Drako sources in DRAKO_ROOT, never from this repository.
$google=@(foreach($name in 'DRAKO_GOOGLE_CLIENT_ID','DRAKO_GOOGLE_CLIENT_SECRET','DRAKO_FIREBASE_API_KEY'){"$([Environment]::GetEnvironmentVariable($name))".Trim()})
if($google -contains '' -and $env:DRAKO_ROOT){
    $client=(git -C $env:DRAKO_ROOT show 'origin/dev:crates/drako-google-client/src/lib.rs') -join "`n"
    if($LASTEXITCODE -ne 0){throw 'The Drako sources have no Google client'}
    $google=@(foreach($name in 'client_id','client_secret','firebase_api_key'){
        $found=[regex]::Match($client,"\b$name\s*:\s*`"([^`"\s]+)`"")
        if(!$found.Success){throw "The Drako Google client has no $name"}
        $found.Groups[1].Value
    })
}
$signIn=@()
if($google -contains ''){
    if($Release){throw 'A release needs the values for Google sign-in'}
    Write-Warning 'Google sign-in is off in this build: its values are not set'
}
else{[IO.File]::WriteAllLines($googleFile,[string[]]$google);$signIn=@("/resource:$googleFile,google.txt")}
dotnet $csc @art @signIn /noconfig /nologo /nostdlib /langversion:latest /optimize+ /deterministic /target:winexe /platform:x64 /codepage:65001 /win32manifest:app.manifest /win32icon:monitor.ico '/resource:Drako Monitor.g.resources,Drako Monitor.g.resources' /resource:Inter-OFL.txt,Inter-OFL.txt /resource:vpn-server.sh,vpn-server.sh /resource:ne_110m_admin_0_countries.geojson,world.geojson /resource:biskvit.png,biskvit.png /resource:biskvit-poses.png,biskvit-poses.png /resource:bench.py,bench.py /resource:replay.py,replay.py /resource:stale.py,stale.py /resource:compat.py,compat.py /resource:collect.py,collect.py /resource:counters.py,counters.py /resource:minute.py,minute.py /resource:minute-install.sh,minute-install.sh /resource:nginx-setup.py,nginx-setup.py /resource:setup.sh,setup.sh /resource:vpn-gateway.go,vpn-gateway.go /resource:languages.tsv,languages.tsv /resource:monitor.ico,monitor.ico '/out:Drako Monitor.exe' "/resource:$helper,DrakoVpnModes.exe" @refs Main.cs Navigation.cs Operations.cs Maintenance.cs UpdateReports.cs Packages.cs TerminalStyle.cs Speed.cs Charts.cs Benchmark.cs BenchmarkReport.cs MonitorMcp.cs Diagnostics.cs PerformanceAudit.cs McpLogs.cs ReportArchive.cs RunHistory.cs QueryPeriods.cs McpSettings.cs Health.cs Insights.cs Feed.cs Pages.cs Profile.cs Portable.cs History.cs Setup.cs Wizard.cs Security.cs Account.cs AccountGoogle.cs AccountNeighbours.cs AccountReleases.cs AccountHost.cs Place.cs AccountPanel.cs Design.cs Language.cs Demo.cs Preferences.cs Appearance.cs Wallpaper.cs Vpn.cs VpnModes.cs VpnBoot.cs VpnSwitch.cs TunnelLock.cs ModeService.cs
if($LASTEXITCODE -ne 0){throw 'Build failed'}
}finally{
    Remove-Item -LiteralPath $fonts
    if(Test-Path -LiteralPath $googleFile){Remove-Item -LiteralPath $googleFile}
}
Get-Item -LiteralPath 'Drako Monitor.exe' | Select-Object FullName,Length
if($Release){
    # Drako programs check each other by the exact bytes: distribute this file, not a rebuilt one.
    $v=(Get-Item -LiteralPath 'Drako Monitor.exe').VersionInfo
    if($v.FilePrivatePart -ne 0){throw 'The fourth part of the file version must be 0'}
    $version="$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart)"
    New-Item -ItemType Directory -Path $Release | Out-Null
    Copy-Item -LiteralPath 'Drako Monitor.exe' -Destination (Join-Path $Release 'DrakoMonitor.exe')
    function Get-Sha([string]$name){(Get-FileHash -LiteralPath (Join-Path $Release $name) -Algorithm SHA256).Hash.ToLowerInvariant()}
    function Save-Json([string]$name,$value){[IO.File]::WriteAllText((Join-Path $Release $name),(ConvertTo-Json $value -Depth 5)+"`n",[Text.UTF8Encoding]::new($false))}
    $sha=Get-Sha 'DrakoMonitor.exe';$manifest="DrakoMonitor-Release-$version.json"
    Save-Json $manifest ([ordered]@{release_version=$version;source_commit=$commit;files=@([ordered]@{path='DrakoMonitor.exe';sha256=$sha})})
    Save-Json 'index.json' ([ordered]@{version=$version;source_commit=$commit;assets=@([ordered]@{name=$manifest;digest="sha256:$(Get-Sha $manifest)"})})
    Save-Json 'latest.json' ([ordered]@{schema_version=1;version=$version;source_commit=$commit;assets=@([ordered]@{name='DrakoMonitor.exe';size=(Get-Item -LiteralPath 'Drako Monitor.exe').Length;digest="sha256:$sha";id=$sha
        browser_download_url="https://s3idyllback.s3.ca-central-1.amazonaws.com/drako/releases/windows/monitor/v$version/DrakoMonitor.exe"})})
    Get-ChildItem -LiteralPath $Release | Select-Object Name,Length
}
