param(
    [string]$Dotnet = 'dotnet',
    [string]$DesktopBuild = 'bin/AnyCPU/Release',
    [string]$Output = 'artifacts/p81-preview',
    [string]$Proxy
)

$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')
$root = (Get-Location).Path
$expectedSdk = (Get-Content -LiteralPath 'global.json' -Raw | ConvertFrom-Json).sdk.version
$sdk = & $Dotnet --version
if ($LASTEXITCODE -ne 0 -or $sdk -ne $expectedSdk) {
    throw "Expected .NET SDK $expectedSdk, resolved '$sdk'."
}
Write-Host "Actual .NET SDK: $sdk"
$revision = '6f0b21756a60a3a7ee815d623a8dc2c99eab323b'
$expected = 'C7A3B702A8C98BFC6823B7C18C62D4645ED8D2CA14FA99A68A4247FE783A4603'
$dependency = New-Item -ItemType Directory -Path 'artifacts/p81-deps' -Force
$zip = Join-Path $dependency.FullName 'memory-6f0b217.zip'
$desktop = (Resolve-Path -LiteralPath $DesktopBuild).Path
if (!(Test-Path -LiteralPath (Join-Path $desktop 'runtimes/win-x64/native/MaaAgentServer.dll'))) {
    throw 'The pinned Windows desktop build is required.'
}
if (Test-Path -LiteralPath $Output) { throw "Output already exists: $Output" }
& cmd.exe /c tools\build_move_fixture.cmd
if ($LASTEXITCODE -ne 0) { throw "x86 fixture build exited $LASTEXITCODE" }
if (!(Test-Path -LiteralPath $zip)) {
    $download = @{ Uri = "https://codeload.github.com/erfg12/memory.dll/zip/$revision"; OutFile = $zip; TimeoutSec = 90 }
    if ($Proxy) { $download.Proxy = $Proxy }
    Invoke-WebRequest @download
}
if ((Get-FileHash -LiteralPath $zip).Hash -ne $expected) { throw 'Memory.dll source archive hash mismatch.' }
$unpacked = New-Item -ItemType Directory -Path (Join-Path $dependency.FullName ([guid]::NewGuid().ToString('N')))
Expand-Archive -LiteralPath $zip -DestinationPath $unpacked.FullName
$source = Join-Path $unpacked.FullName "memory.dll-$revision"
$memoryProject = @(Get-ChildItem -LiteralPath $source -Recurse -Filter Memory.csproj)
if ($memoryProject.Count -ne 1) { throw 'Expected one Memory.csproj.' }
$memoryBuild = Join-Path $unpacked.FullName 'build'
& $Dotnet build $memoryProject[0].FullName -c Release -p:GeneratePackageOnBuild=false -p:Platform=x64 -p:PlatformTarget=x64 "-p:SourceRevisionId=$revision" -o $memoryBuild
if ($LASTEXITCODE -ne 0) { throw "Memory.dll build exited $LASTEXITCODE" }

$package = New-Item -ItemType Directory -Path $Output
$agent = Join-Path $package.FullName 'p81-agent'
& $Dotnet publish "$root/QQFO/P81Agent/P81Agent.csproj" -c Release -r win-x64 --self-contained true "-p:MemoryDllPath=$memoryBuild/Memory.dll" -o $agent
if ($LASTEXITCODE -ne 0) { throw "P8.1 publish exited $LASTEXITCODE" }

$analysis = Join-Path $package.FullName 'x86-analysis'
& $Dotnet publish "$root/QQFO/Tests/X86AnalysisSmoke/X86AnalysisSmoke.csproj" -c Release -p:RestoreLockedMode=true -o $analysis
if ($LASTEXITCODE -ne 0) { throw "x86 analysis publish exited $LASTEXITCODE" }

$excluded = @('agent', 'appsettings.json', 'backup', 'config', 'debug', 'interface.json', 'interface.jsonc', 'MoveToFixture.exe', 'MoveToFixture.pdb', 'x86-analysis', 'fixture-config',
    'logs', 'p81-agent', 'p81-provenance.json', 'p81-resource', 'resource', 'temp')
Get-ChildItem -LiteralPath $desktop | Where-Object { $_.Name -notin $excluded } | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $package.FullName -Recurse
}
Copy-Item -LiteralPath 'QQFO/P81Resources/interface.json' -Destination $package.FullName
Copy-Item -LiteralPath 'QQFO/P81Resources/启动无客户端测试窗口.cmd' -Destination $package.FullName
Copy-Item -LiteralPath 'docs/validation/P81_MAA_TEST.md' -Destination $package.FullName
Copy-Item -LiteralPath 'docs/validation/P82_MAA_TEST.md' -Destination $package.FullName
Copy-Item -LiteralPath 'docs/validation/P83_MAA_TEST.md','docs/validation/P83_ACCEPTANCE.md' -Destination $package.FullName
Copy-Item -LiteralPath 'docs/validation/P831_ACTION_TEST.md' -Destination $package.FullName
Copy-Item -LiteralPath 'docs/validation/P612_OWNED_FIXTURE.md','artifacts/p832-native/MoveToFixture.exe','artifacts/p832-native/MoveToFixture.pdb' -Destination $package.FullName
$fixtureConfig = New-Item -ItemType Directory -Path (Join-Path $package.FullName 'fixture-config')
Copy-Item -LiteralPath 'QQFO/MoveToFixture/absolute.json','QQFO/MoveToFixture/relative.json' -Destination $fixtureConfig.FullName
$profile = & $Dotnet (Join-Path $analysis 'X86AnalysisSmoke.dll') profile (Join-Path $package.FullName 'MoveToFixture.exe')
if ($LASTEXITCODE -ne 0) { throw "PE32 fixture profile generation exited $LASTEXITCODE" }
$profile | Set-Content -LiteralPath (Join-Path $fixtureConfig.FullName 'pe32-target.json') -Encoding utf8
Copy-Item -LiteralPath 'docs/validation/P612_X86_LOCAL_ANALYSIS.md' -Destination $package.FullName
$resources = New-Item -ItemType Directory -Path (Join-Path $package.FullName 'p81-resource')
Copy-Item -LiteralPath 'QQFO/P81Resources/pipeline' -Destination $resources.FullName -Recurse
Copy-Item -LiteralPath (Join-Path $source 'LICENSE') -Destination (Join-Path $agent 'Memory.LICENSE.txt')
Copy-Item -LiteralPath $zip -Destination (Join-Path $agent 'Memory.source.zip')
@{
    sourceCommit = (git rev-parse HEAD)
    sdk = $sdk
    memorySourceCommit = $revision
    memorySourceSha256 = $expected
    memoryDllSha256 = (Get-FileHash -LiteralPath (Join-Path $agent 'Memory.dll')).Hash
    moveToFixtureSha256 = (Get-FileHash -LiteralPath (Join-Path $package.FullName 'MoveToFixture.exe')).Hash
    frameworkDllSha256 = (Get-FileHash -LiteralPath (Join-Path $desktop 'runtimes/win-x64/native/MaaFramework.dll')).Hash
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $package.FullName 'p81-provenance.json') -Encoding UTF8
Write-Host $package.FullName
