param(
    [string]$Version,
    [switch]$List
)
# 版本切换：把 版本\<编号>\src 拷回 src\，重编译并重启程序。
# 用法：
#   .\版本\切换.ps1 -List
#   .\版本\切换.ps1 -Version V1-原始

$ErrorActionPreference = 'Stop'
$verDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Split-Path -Parent $verDir
$outDir = Join-Path $proj 'out'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

$all = @(Get-ChildItem $verDir -Directory | Sort-Object Name)
if ($List -or [string]::IsNullOrWhiteSpace($Version)) {
    Write-Host '可用版本：'
    foreach ($d in $all) { Write-Host ('  ' + $d.Name) }
    $cur = Join-Path $verDir '当前.txt'
    if (Test-Path $cur) { Write-Host ('当前：' + (Get-Content $cur -Raw).Trim()) }
    return
}

$pick = $all | Where-Object { $_.Name -eq $Version -or $_.Name -like "$Version*" } | Select-Object -First 1
if (-not $pick) { throw "找不到版本：$Version" }

$srcDir = Join-Path $pick.FullName 'src'
if (-not (Test-Path $srcDir)) { throw "版本缺少 src：$srcDir" }

Write-Host ('切换到：' + $pick.Name)

# 1. 关掉正在跑的
$p = Get-Process BiliDanmaku -ErrorAction SilentlyContinue
if ($p) {
    $p.CloseMainWindow() | Out-Null
    $p.WaitForExit(8000) | Out-Null
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
    Write-Host '已关闭旧实例'
    Start-Sleep -Milliseconds 500
}

# 2. 覆盖源码（多余文件一并清掉，避免残留）
$target = Join-Path $proj 'src'
Get-ChildItem $target -Filter *.cs | Where-Object {
    -not (Test-Path (Join-Path $srcDir $_.Name))
} | ForEach-Object { Remove-Item $_.FullName -Force; Write-Host ('  删除多余 ' + $_.Name) }
Copy-Item (Join-Path $srcDir '*.cs') -Destination $target -Force
Write-Host ('已拷入 ' + (Get-ChildItem $srcDir -Filter *.cs).Count + ' 个源文件')

# 3. 重编译
$src = Get-ChildItem $target -Filter *.cs | Sort-Object Name | ForEach-Object { $_.FullName }
& $csc /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /warn:4 /nowarn:1591 `
    "/out:$outDir\BiliDanmaku.exe" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
    $src
if ($LASTEXITCODE -ne 0) { throw '编译失败' }
Write-Host ('编译成功：' + (Get-Item "$outDir\BiliDanmaku.exe").Length + ' bytes')

# 4. 标记 + 启动
Set-Content (Join-Path $verDir '当前.txt') $pick.Name -Encoding UTF8
Start-Process -FilePath "$outDir\BiliDanmaku.exe" -RedirectStandardOutput "$env:TEMP\bd_switch.out" -RedirectStandardError "$env:TEMP\bd_switch.err"
Write-Host ('已启动：' + $pick.Name)
