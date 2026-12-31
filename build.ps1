[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fx=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
    $csc=Join-Path $fx 'csc.exe'
    if (!(Test-Path -LiteralPath $csc)) { throw 'The .NET Framework 4.x x64 C# compiler is required.' }
    [void][IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'bin'))
    $opts=@('/nologo','/platform:x64','/optimize+','/debug-','/codepage:65001','/warn:4',
        '/r:System.Management.dll','/r:System.Web.Extensions.dll','/r:System.Xaml.dll','/r:Microsoft.CSharp.dll',
        "/r:$fx\WPF\PresentationFramework.dll","/r:$fx\WPF\PresentationCore.dll","/r:$fx\WPF\WindowsBase.dll",
        '/resource:src\MainWindow.xaml,MainWindow.xaml','/resource:src\CloseDialog.xaml,CloseDialog.xaml',
        '/win32manifest:src\app.manifest','/win32icon:src\DailyAppGPU.ico')
    $src=@(Get-ChildItem -LiteralPath .\src -Filter '*.cs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
    & $csc @opts /target:winexe /out:bin\DailyAppGPU.exe @src
    if ($LASTEXITCODE) { throw 'Build failed' }
    if ($Test) {
        & $csc @opts /target:exe /out:bin\Checks.exe /main:DailyAppGPU.Checks @src tests\Checks.cs
        if ($LASTEXITCODE) {throw 'Test build failed'}
        & .\bin\Checks.exe
        if ($LASTEXITCODE) {throw 'Tests failed'}
    }
    $hash=(Get-FileHash -LiteralPath .\bin\DailyAppGPU.exe -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'bin\SHA256SUMS.txt'),$hash+'  DailyAppGPU.exe'+[char]10,[Text.Encoding]::ASCII)
    "Built bin\DailyAppGPU.exe  $hash"
} finally { Pop-Location }
