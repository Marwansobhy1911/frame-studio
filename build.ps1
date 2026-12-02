$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Xaml.dll','WPF\PresentationCore.dll','WPF\WindowsBase.dll','WPF\PresentationFramework.dll')
$arguments = @('/nologo','/target:winexe','/platform:x64','/optimize+','/unsafe','/codepage:65001',"/win32icon:$PSScriptRoot\FrameStudio.ico","/resource:$PSScriptRoot\FrameStudio.ico,FrameStudio.ico","/out:$PSScriptRoot\FrameStudio.exe","/resource:$PSScriptRoot\Studio.xaml,Studio.xaml")
$arguments += "/resource:$PSScriptRoot\FrameStudio.html,FrameStudio.html"
foreach ($ref in $refs) { $arguments += "/reference:$framework\$ref" }
& $compiler @arguments "$PSScriptRoot\Engine.cs" "$PSScriptRoot\Studio.cs"
exit $LASTEXITCODE
