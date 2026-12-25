[CmdletBinding()]
param([string]$Tag = '', [string]$OutputDirectory = 'artifacts/release')
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $project = 'src/QuotaBar.App/QuotaBar.App.csproj'
    $version = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$' -or ($Tag -and $Tag -cne "v$version")) { throw 'Tag/version mismatch.' }
    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
    if (Test-Path -LiteralPath $output) { throw 'Choose a new release directory.' }
    $build = Join-Path $PWD "artifacts/build-$([guid]::NewGuid().ToString('N'))"
    $bundle = Join-Path $build 'app'
    dotnet tool restore
    if ($LASTEXITCODE) { throw 'Cannot restore vpk.' }
    # Isolate the RID-specific restore and exclude all untracked files.
    foreach ($path in git ls-files src Directory.Build.props) {
        $dest = Join-Path $build $path
        [IO.Directory]::CreateDirectory((Split-Path -Parent $dest)) | Out-Null
        Copy-Item -LiteralPath $path -Destination $dest
    }
    $project = Join-Path $build $project
    dotnet restore $project --locked-mode
    if ($LASTEXITCODE) { throw 'Locked restore failed.' }
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:ContinuousIntegrationBuild=true -o $bundle
    if ($LASTEXITCODE) { throw 'Publish failed.' }
    $exe = Join-Path $bundle 'QuotaBar.exe'
    $test = Start-Process $exe -ArgumentList '--smoke-test' -PassThru -WindowStyle Hidden
    if (!$test.WaitForExit(45000) -or $test.ExitCode -ne 0) { throw 'WPF smoke test failed.' }
    Copy-Item -LiteralPath 'LICENSE','docs/START.txt','licenses' -Destination $bundle -Recurse
    $assets = Get-Content -Raw "$build/src/QuotaBar.App/obj/project.assets.json" | ConvertFrom-Json
    $runtime = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
        Where-Object name -eq 'Microsoft.NETCore.App.Runtime.win-x64' | Select-Object -First 1
    $runtimeVersion = ($runtime.version -split '[,\]]')[0].TrimStart('[')
    $cache = $assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
    $base = Join-Path $cache "microsoft.netcore.app.runtime.win-x64/$runtimeVersion"
    foreach ($notice in 'LICENSE.TXT','THIRD-PARTY-NOTICES.TXT') {
        Copy-Item -LiteralPath (Join-Path $base $notice) -Destination (Join-Path $bundle "licenses/DOTNET-$notice")
    }
    dotnet vpk pack --packId QuotaBar.Desktop --packTitle QuotaBar --packAuthors 'QuotaBar contributors' --packVersion $version --packDir $bundle --mainExe QuotaBar.exe --runtime win-x64 --icon src/QuotaBar.App/Assets/QuotaBar.ico --outputDir $output
    if ($LASTEXITCODE) { throw 'Velopack failed.' }
    $files = Get-ChildItem -LiteralPath $output -File
    $setup = $files | Where-Object Name -like '*-Setup.exe'
    $portable = $files | Where-Object Name -like '*-Portable.zip'
    Rename-Item -LiteralPath $setup.FullName -NewName 'QuotaBar-Setup-x64.exe'
    Rename-Item -LiteralPath $portable.FullName -NewName 'QuotaBar-Portable-x64.zip'
    $index = Join-Path $output 'assets.win.json'
    (Get-Content -Raw $index).Replace($setup.Name,'QuotaBar-Setup-x64.exe').Replace($portable.Name,'QuotaBar-Portable-x64.zip') |
        Set-Content -LiteralPath $index -Encoding utf8
    $feed = Get-Content -Raw -LiteralPath "$output/releases.win.json" | ConvertFrom-Json
    $full = $feed.Assets | Where-Object Type -eq 'Full'
    if ($full.Version -ne $version -or $full.PackageId -ne 'QuotaBar.Desktop' -or
        (Get-FileHash -LiteralPath "$output/$($full.FileName)").Hash -ne $full.SHA256) { throw 'Invalid feed.' }
    Get-ChildItem -LiteralPath $output -File | Sort-Object Name | ForEach-Object {
        (Get-FileHash -LiteralPath $_.FullName).Hash + '  ' + $_.Name
    } | Set-Content -Encoding ascii -LiteralPath "$output/SHA256SUMS.txt"
    Get-ChildItem -LiteralPath $output
} finally { Pop-Location }
