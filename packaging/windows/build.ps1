# Build on Windows with the .NET 10 SDK and NSIS 3 installed.
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.0.1')
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$nsis = Get-Command makensis.exe -ErrorAction SilentlyContinue
if ($nsis) { $compiler = $nsis.Source }
else {
    $compiler = Join-Path ${env:ProgramFiles(x86)} 'NSIS/makensis.exe'
    if (-not (Test-Path $compiler)) { throw 'Install NSIS 3 or add makensis.exe to PATH.' }
}
Get-Command dotnet -ErrorAction Stop | Out-Null
$out = Join-Path $root 'artifacts/windows'
$work = Join-Path $out ('.build.' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$name = "QueryLens-$Version-win-x64-Setup.exe"
try {
    $publish = Join-Path $work 'publish'
    & dotnet publish (Join-Path $root 'src/QueryLens.Desktop/QueryLens.Desktop.csproj') `
        --configuration Release --runtime win-x64 --self-contained true `
        '-p:UseAppHost=true' '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' `
        '-p:DebugType=None' '-p:DebugSymbols=false' "-p:Version=$Version" --output $publish
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
    $installer = Join-Path $work $name
    $icon = Join-Path $root 'src/QueryLens.Desktop/Assets/icon.ico'
    & $compiler /V3 /WX "/DVERSION=$Version" "/DPUBLISH_DIR=$publish" "/DOUTPUT_FILE=$installer" `
        "/DICON_FILE=$icon" (Join-Path $PSScriptRoot 'QueryLens.nsi')
    if ($LASTEXITCODE -ne 0) { throw 'NSIS compilation failed.' }
    $destination = Join-Path $out $name
    Move-Item -LiteralPath $installer -Destination $destination -Force
    $hash = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText("$destination.sha256", "$hash  $name`n", [Text.Encoding]::ASCII)
    Write-Host "Created: $destination"
    Write-Host 'Unsigned build. Verify installation, upgrade and removal on Windows before distribution.'
}
finally { Remove-Item -LiteralPath $work -Recurse -Force }
