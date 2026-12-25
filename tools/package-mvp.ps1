[CmdletBinding()]
param([string]$Revision = 'HEAD', [string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts' }
$target = [System.IO.Path]::GetFullPath($OutputDirectory)
$build = Join-Path $target ('build-' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $build 'source'
$bundle = Join-Path $build 'bundle'
New-Item -ItemType Directory -Path $source, $bundle | Out-Null
$tree = git -C $root rev-parse --verify --end-of-options "$Revision^{tree}"
if ($LASTEXITCODE) { throw 'Invalid revision.' }
$archive = Join-Path $build 'source.zip'
git -C $root archive --format=zip -o $archive $tree -- src Directory.Build.props docs/START.txt
if ($LASTEXITCODE) { throw 'Could not export source.' }
tar.exe -xf $archive -C $source
if ($LASTEXITCODE) { throw 'Could not unpack source.' }
Push-Location $source
try {
    $project = 'src/QuotaBar.App/QuotaBar.App.csproj'
    $version = ([xml](Get-Content -Raw -LiteralPath $project)).Project.PropertyGroup.Version
    $name = "QuotaBar-$version-win-x64"
    $zip = Join-Path $target "$name.zip"
    if (Test-Path -LiteralPath $zip) { throw 'Output ZIP already exists. Choose a new output directory.' }
    dotnet restore $project --locked-mode -v quiet
    if ($LASTEXITCODE) { throw 'Locked restore failed.' }
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $bundle -v quiet
    if ($LASTEXITCODE) { throw 'Publish failed.' }
    $exe = Join-Path $bundle 'QuotaBar.exe'
    $smoke = Start-Process -FilePath $exe -ArgumentList '--smoke-test' -PassThru -WindowStyle Hidden
    if (!$smoke.WaitForExit(20000) -or $smoke.ExitCode -ne 0) { throw 'Startup check failed.' }
    $quick = Join-Path $bundle 'START.txt'
    Copy-Item -LiteralPath 'docs/START.txt' -Destination $quick
    $hashes = Join-Path $bundle 'SHA256.txt'
    Get-FileHash -LiteralPath $exe, $quick -Algorithm SHA256 | ForEach-Object {
        $_.Hash + '  ' + [System.IO.Path]::GetFileName($_.Path)
    } | Set-Content -Encoding ASCII -LiteralPath $hashes
    Compress-Archive -LiteralPath $exe, $quick, $hashes -DestinationPath $zip -CompressionLevel NoCompression
    Write-Output "Tree $tree"
    Get-FileHash -LiteralPath $zip -Algorithm SHA256
}
finally { Pop-Location }
