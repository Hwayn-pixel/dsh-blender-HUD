param(
  [switch]$RunTest
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'TransitionOverlay.cs'
$outDir = Join-Path $root 'build'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $outDir ("TransitionOverlay-{0}.exe" -f $stamp)

$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
$fw = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319'

& $csc /nologo /target:winexe /optimize+ /out:$out `
  "/r:$fw\WPF\PresentationFramework.dll" `
  "/r:$fw\WPF\PresentationCore.dll" `
  "/r:$fw\WPF\WindowsBase.dll" `
  "/r:$fw\System.Xaml.dll" `
  "/r:$fw\System.Drawing.dll" `
  $src

if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Write-Output $out
$stable = Join-Path $root 'TransitionOverlay.exe'
Copy-Item $out $stable -Force
Write-Output $stable

if ($RunTest) {
  & $out --test-dsh "C:\Users\admin\.openclaw\workspace\tmp\shot-dsh.png" `
         --test-blender "C:\Users\admin\.openclaw\workspace\tmp\shot-blender3.png" `
         --duration 1600 --shot-dir "C:\Users\admin\.openclaw\workspace\tmp\transition-live-frames"
}
