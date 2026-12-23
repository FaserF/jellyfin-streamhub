# Standardized local build & test script for FaserF Jellyfin plugins.
$ErrorActionPreference = "Stop"

if (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") {
    $env:PATH = "$env:USERPROFILE\.dotnet;" + $env:PATH
}

$testProj = Get-ChildItem -Directory -Filter "*.Tests" | Select-Object -First 1
$nugetToken = if ($env:GITHUB_TOKEN) { $env:GITHUB_TOKEN } elseif (Get-Command gh -ErrorAction SilentlyContinue) { (gh auth token 2>$null) } else { "" }

if (Get-Command dotnet -ErrorAction SilentlyContinue) {
    $sdks = dotnet --list-sdks 2>$null
    if ($sdks) {
        Write-Host "Running local build via installed .NET SDK..." -ForegroundColor Cyan
        $tmpCfg = Join-Path $env:TEMP "faserf-nuget-$([guid]::NewGuid().ToString('N')).config"
        Copy-Item "nuget.config" $tmpCfg -Force
        try {
            if ($nugetToken) {
                dotnet nuget update source github-faserf --username x-access-token --password $nugetToken --store-password-in-clear-text --configfile $tmpCfg | Out-Null
            }
            dotnet restore --configfile $tmpCfg
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            dotnet build -c Release --no-restore
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            if ($testProj) {
                dotnet test "$($testProj.Name)" -c Release --no-build
            }
            exit $LASTEXITCODE
        } finally {
            Remove-Item $tmpCfg -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Host "Running local build via mcr.microsoft.com/dotnet/sdk:10.0..." -ForegroundColor Cyan
$srcDir = $PWD.Path.Replace("\", "/")
$testCmd = if ($testProj) { "dotnet test '$($testProj.Name)' -c Release --no-build" } else { "true" }
$dockerEnv = if ($nugetToken) { @("-e", "GH_TOK=$nugetToken") } else { @() }
$authCmd = if ($nugetToken) { 'dotnet nuget update source github-faserf --username x-access-token --password "$GH_TOK" --store-password-in-clear-text --configfile /tmp/nc.xml >/dev/null;' } else { "" }
docker run --rm @dockerEnv -v "${srcDir}:/src" -v "faserf-nuget-cache:/root/.nuget/packages" -w /src mcr.microsoft.com/dotnet/sdk:10.0 bash -c "set -e; cp /src/nuget.config /tmp/nc.xml; $authCmd dotnet restore --configfile /tmp/nc.xml; dotnet build -c Release --no-restore; $testCmd"

if ($LASTEXITCODE -eq 0) {
    Write-Host "Local build & tests completed successfully!" -ForegroundColor Green
} else {
    Write-Host "Build or tests failed with exit code $LASTEXITCODE" -ForegroundColor Red
    exit $LASTEXITCODE
}
