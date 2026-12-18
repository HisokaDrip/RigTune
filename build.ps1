# Builds RigTune.exe with the C# compiler that comes with Windows, so there is nothing to install.
#   .\build.ps1          build RigTune.exe
#   .\build.ps1 -Test    build and run the tests (they only touch scratch folders and a scratch registry key)
param([switch]$Test, [string]$TestOutput)
$ErrorActionPreference = 'Stop'

$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$code = @(Get-ChildItem "$PSScriptRoot\src" -Recurse -Filter *.cs | ForEach-Object { $_.FullName })
$common = @(
    '/nologo', '/platform:x64', '/optimize+', '/warn:4', '/warnaserror', '/utf8output', '/codepage:65001',
    "/lib:$fx,$fx\WPF", '/r:System.Core.dll', '/r:System.Xml.dll', '/r:System.Xml.Linq.dll', '/r:System.Management.dll', '/r:Microsoft.CSharp.dll',
    '/r:System.Xaml.dll', '/r:WindowsBase.dll', '/r:PresentationCore.dll', '/r:PresentationFramework.dll',
    "/resource:$PSScriptRoot\src\ui\Main.xaml,Main.xaml", "/resource:$PSScriptRoot\src\ui\RigTune.ico,RigTune.ico",
    "/win32manifest:$PSScriptRoot\src\app.manifest"
)

if ($Test) {
    $out = if ($TestOutput) { $TestOutput } else { Join-Path $env:TEMP "rigtune-tests-$PID" }
    New-Item -ItemType Directory -Force $out | Out-Null
    $tests = @(Get-ChildItem "$PSScriptRoot\tests" -Filter *.cs | ForEach-Object { $_.FullName })
    & "$fx\csc.exe" $common /target:exe /main:RigTune.Tests.Runner "/out:$out\tests.exe" $code $tests
    if ($LASTEXITCODE) { throw 'The tests did not compile.' }
    & "$out\tests.exe" $out
    exit $LASTEXITCODE
}

& "$fx\csc.exe" $common /target:winexe "/win32icon:$PSScriptRoot\src\ui\RigTune.ico" "/out:$PSScriptRoot\RigTune.exe" $code
if ($LASTEXITCODE) { throw 'The build failed.' }
$exe = Get-Item "$PSScriptRoot\RigTune.exe"
"Built RigTune.exe, $([Math]::Round($exe.Length / 1KB)) KB"
