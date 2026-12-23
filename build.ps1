$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$bin = Join-Path $PSScriptRoot 'bin'
$out = Join-Path $bin 'LolPaste.exe'
New-Item -ItemType Directory -Force $bin | Out-Null

& $csc /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "/out:$out" (Join-Path $PSScriptRoot 'src\LolPaste.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed (exit $LASTEXITCODE)" }
Write-Output "Built $out"
