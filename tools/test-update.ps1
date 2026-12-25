[CmdletBinding()]
param([string]$Release = 'artifacts/release', [switch]$GitHub)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $source = (Resolve-Path -LiteralPath $Release).Path
    $sandbox = Join-Path $PWD "artifacts/test-$([guid]::NewGuid().ToString('N'))"
    $current = Join-Path $sandbox 'current'
    $manifest = Join-Path $current 'sq.version'
    $app = Join-Path $current 'QuotaBar.exe'
    New-Item -ItemType Directory -Path $sandbox | Out-Null
    tar.exe -xf "$source/QuotaBar-Portable-x64.zip" -C $sandbox
    if ($LASTEXITCODE) { throw 'Portable extraction failed.' }
    $version = ([xml](Get-Content -Raw $manifest)).package.metadata.version
    $expected = (Get-FileHash "$current/QuotaBar.dll").Hash
    dotnet build tools/UpdateProbe -c Release -p:RestoreLockedMode=true -o "$sandbox/probe"
    if ($LASTEXITCODE) { throw 'Probe build failed.' }
    Copy-Item "$sandbox/probe/QuotaBar.dll" -Destination $current -Force
    (Get-Content -Raw $manifest).Replace("<version>$version</version>",'<version>0.0.1</version>') | Set-Content $manifest -Encoding utf8
    $arg = if ($GitHub) { '--github' } else { '"' + $source + '"' }
    $probe = Start-Process $app -ArgumentList $arg -PassThru -WindowStyle Hidden
    if (!$probe.WaitForExit(120000) -or $probe.ExitCode -ne 0) { throw "Probe failed ($($probe.ExitCode))." }
    $stop = [DateTime]::UtcNow.AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 500
        if ([DateTime]::UtcNow -gt $stop) { throw 'Update did not replace the probe.' }
    } until ((Test-Path $manifest) -and (Get-Content -Raw $manifest).Contains("<version>$version</version>"))
    if ((Get-FileHash "$current/QuotaBar.dll").Hash -ne $expected) { throw 'Updated assembly mismatch.' }
    $test = Start-Process $app -ArgumentList '--smoke-test' -PassThru -WindowStyle Hidden
    if (!$test.WaitForExit(45000) -or $test.ExitCode -ne 0) { throw 'Post-update WPF test failed.' }
    Write-Output "Velopack updated 0.0.1 to $version. Assembly and WPF smoke test passed."
} finally { Pop-Location }
