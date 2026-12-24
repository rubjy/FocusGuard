[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$bin=Join-Path $PSScriptRoot 'build'
[void](New-Item -ItemType Directory -Path $bin -Force)
$cc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs=@('/r:System.Core.dll','/r:System.Management.dll','/r:System.ServiceProcess.dll','/r:System.Web.Extensions.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:Microsoft.CSharp.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
function Compile([string]$name,[string]$target,[string[]]$sources,[string[]]$more=@()){
    & $cc /nologo /warn:4 /optimize+ /platform:x64 "/target:$target" "/out:$bin\$name" @refs @more @sources
    if($LASTEXITCODE){throw "Compilation failed for $name"}
}
$src=@(Get-ChildItem src -Filter '*.cs' | ForEach-Object FullName)
Compile 'FocusGuard.Core.dll' 'library' $src
if(Test-Path 'desktop\Main.cs'){Compile 'FocusGuard.exe' 'winexe' @('desktop\Main.cs') @("/r:$bin\FocusGuard.Core.dll")}
if(Test-Path 'service\Main.cs'){Compile 'FocusGuard.Service.exe' 'exe' @('service\Main.cs') @("/r:$bin\FocusGuard.Core.dll")}
if(Test-Path 'setup\Main.cs'){
    $maintenance=@('setup\Main.cs','setup\Reinstall.cs','src\BrowserPolicy.cs','src\RegistryValues.cs','src\SignInStartup.cs')
    Compile 'FocusGuard-Uninstall.exe' 'winexe' ($maintenance + 'setup\Uninstaller.cs') @('/define:UNINSTALLER','/main:FocusGuardSetup.Uninstaller','/win32manifest:setup\setup.manifest')
    $emb=@('/win32manifest:setup\setup.manifest')
    foreach($f in @('FocusGuard.Core.dll','FocusGuard.exe','FocusGuard.Service.exe','FocusGuard-Uninstall.exe')){$emb+="/resource:$bin\$f,$f"}
    $emb+="/resource:$PSScriptRoot\GUIDE.md,README.md"
    foreach($f in @('domains-example.txt')){$emb+="/resource:$PSScriptRoot\$f,$f"}
    Compile 'FocusGuard-Setup.exe' 'winexe' $maintenance $emb
}
if($Test){
    $suite=@(Get-ChildItem tests -Filter '*.cs' | ForEach-Object FullName)
    Compile 'FocusGuard.Tests.exe' 'exe' ($suite + @('setup\Reinstall.cs')) @("/r:$bin\FocusGuard.Core.dll")
    & "$bin\FocusGuard.Tests.exe"
    if($LASTEXITCODE){throw 'Test suite failed'}
}

