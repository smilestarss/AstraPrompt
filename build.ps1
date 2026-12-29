param([string]$OutputPath = (Join-Path $PSScriptRoot 'AstraPrompt.exe'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
$sources = 'App.cs','Composer.cs','ReplacementCheck.cs','Engine.cs','OptimizerServer.cs','Review.cs','MenuStyle.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
& $compiler /nologo /optimize+ /target:winexe /platform:x64 /codepage:65001 "/out:$OutputPath" "/lib:$wpf" /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:WindowsBase.dll /r:System.Runtime.Serialization.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll @sources
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Get-Item -LiteralPath $OutputPath | Select-Object FullName,Length
