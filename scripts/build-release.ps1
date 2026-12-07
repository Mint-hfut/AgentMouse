$ErrorActionPreference = 'Stop'
$projectDir = Split-Path -Parent $PSScriptRoot
Push-Location $projectDir
try {
    node scripts/build-native.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Native build failed.' }
    npm.cmd test
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    & (Join-Path $projectDir 'dist/AgentMouse.Cli.exe') --state-self-test
    if ($LASTEXITCODE -ne 0) { throw 'Native state checks failed.' }
    $releaseDir = Join-Path $projectDir 'release'
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
    $stagingDir = Join-Path $releaseDir ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stagingDir | Out-Null
    npm.cmd pack --ignore-scripts --pack-destination $stagingDir | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Packaging failed.' }
    $archive = Get-ChildItem -LiteralPath $stagingDir -Filter '*.tgz' | Select-Object -First 1
    tar.exe -xzf $archive.FullName -C $stagingDir
    if ($LASTEXITCODE -ne 0) { throw 'Archive extraction failed.' }
    $version = (Get-Content -LiteralPath (Join-Path $projectDir 'package.json') -Raw | ConvertFrom-Json).version
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zipPath = Join-Path $releaseDir "AgentMouse-$version-windows-x64.zip"
    if (Test-Path -LiteralPath $zipPath) { throw "Release already exists: $zipPath" }
    $pkgRoot = [System.IO.Path]::GetFullPath((Join-Path $stagingDir 'package')).TrimEnd('\', '/')
    $activeGuard = ([IO.File]::ReadAllText((Join-Path $pkgRoot 'dist/AgentMouse.Guard.current'))).Trim()
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem -LiteralPath $pkgRoot -Recurse -File) {
            $name = $file.FullName.Substring($pkgRoot.Length + 1).Replace('\', '/')
            if ($name.StartsWith('dist/guards/') -and $name -ne "dist/guards/$activeGuard") { continue }
            $entry = $zip.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal)
            $output = $entry.Open()
            try {
                $input = [System.IO.File]::OpenRead($file.FullName)
                try { $input.CopyTo($output) } finally { $input.Dispose() }
            } finally { $output.Dispose() }
        }
    } finally { $zip.Dispose() }
    $hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [System.IO.File]::WriteAllText("$zipPath.sha256", "$hash  $([System.IO.Path]::GetFileName($zipPath))`n")
    Write-Output "Built $zipPath"
} finally { Pop-Location }
