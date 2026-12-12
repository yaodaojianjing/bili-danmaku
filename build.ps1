$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out  = Join-Path $root 'out'
if (!(Test-Path $out)) { New-Item -ItemType Directory -Path $out | Out-Null }

$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | Sort-Object Name | ForEach-Object { $_.FullName }

& $csc /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /warn:4 /nowarn:1591 `
    "/out:$out\BiliDanmaku.exe" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
    $src

if ($LASTEXITCODE -ne 0) { throw "编译失败" }

$f = Get-Item "$out\BiliDanmaku.exe"
Write-Host ("编译成功: {0}  {1:N0} bytes" -f $f.FullName, $f.Length)
