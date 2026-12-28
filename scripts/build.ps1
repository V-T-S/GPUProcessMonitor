[CmdletBinding()]
param(
    [switch]$Offline,
    [switch]$Live,
    [switch]$Publish,
    [ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$OutputName = "win-x64"
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $localSdk = Join-Path $root '.dotnet'
    if (Test-Path "$localSdk\dotnet.exe") {
        $env:DOTNET_ROOT = $localSdk
        $env:PATH = "$localSdk;$env:PATH"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_CLI_HOME = "$root\.cache"
    $env:NUGET_PACKAGES = "$root\.cache\packages"
    $env:VSTEST_ARTIFACTS_DIRECTORY = "$root\.cache\test-artifacts"
    New-Item -ItemType Directory -Force $env:VSTEST_ARTIFACTS_DIRECTORY | Out-Null
    $restore = @('restore', 'GPUProcessMonitor.slnx', '-r', 'win-x64', '--locked-mode')
    if ($Offline) { $restore += @('--source', $env:NUGET_PACKAGES, '-p:NuGetAudit=false') }
    & dotnet @restore
    if ($LASTEXITCODE) { throw 'Restore failed' }
    & dotnet build GPUProcessMonitor.slnx -c Release --no-restore
    if ($LASTEXITCODE) { throw 'Build failed' }
    if ($Live) { $env:GPU_REQUIRE_COUNTERS = '1'; $env:GPU_PROBE_SENSORS = '1' }
    & dotnet test GPUProcessMonitor.slnx -c Release --no-build --logger 'trx' --results-directory "$root\artifacts\tests"
    if ($LASTEXITCODE) { throw 'Tests failed' }
    if ($Publish) {
        $out = "$root\artifacts\$OutputName"
        $stage = "$root\.cache\publish-$([Guid]::NewGuid().ToString('N'))"
        & dotnet publish GPUProcessMonitor.App/GPUProcessMonitor.App.csproj -c Release -r win-x64 --self-contained true --no-restore -p:DebugType=None -p:DebugSymbols=false -o $stage
        if ($LASTEXITCODE) { throw 'Publish failed' }
        New-Item -ItemType Directory -Force $out | Out-Null
        Copy-Item -Path "$stage\*" -Destination $out -Force -Recurse
        foreach ($file in 'README.md','THIRD-PARTY-NOTICES.md') { Copy-Item -LiteralPath $file -Destination $out -Force }
        foreach ($folder in 'docs','licenses') {
            New-Item -ItemType Directory -Force "$out\$folder" | Out-Null
            Copy-Item -Path "$folder\*" -Destination "$out\$folder" -Recurse -Force
        }
        $zip = "$root\artifacts\GPUProcessMonitor-win-x64.zip"
        & tar.exe -a -cf $zip -C $out .
        if ($LASTEXITCODE) { throw 'Packaging failed' }
        $digest=Get-FileHash -LiteralPath $zip -Algorithm SHA256
        $digest.Hash | Set-Content -LiteralPath "$zip.sha256" -Encoding ASCII
        $digest
    }
} finally { Pop-Location }

