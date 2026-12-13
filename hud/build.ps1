param(
  [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src\HudShell.cs'
$outDir = Join-Path $root 'build'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = Join-Path $outDir ("HudShell-{0}.exe" -f $stamp)

$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
$fw = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319'

& $csc /nologo /target:winexe /optimize+ /out:$out `
  "/r:$fw\WPF\PresentationFramework.dll" `
  "/r:$fw\WPF\PresentationCore.dll" `
  "/r:$fw\WPF\WindowsBase.dll" `
  "/r:$fw\System.Xaml.dll" `
  "/r:$fw\System.Web.Extensions.dll" `
  $src

if ($LASTEXITCODE -ne 0) {
  throw "csc failed with exit code $LASTEXITCODE"
}

Write-Output $out

if ($SelfTest) {
  & $out --self-test
  exit $LASTEXITCODE
}
