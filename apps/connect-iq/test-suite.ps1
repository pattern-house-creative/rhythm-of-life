#Requires -Version 7.2
# Run against the committed checkout with the Fenix simulator already open.
$ErrorActionPreference = 'Stop'
$compiler = (Get-Command monkeyc.bat).Source
$runner = (Get-Command monkeydo.bat).Source
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$projects = [ordered]@{
    'rhythm-sky'         = 'sample.jungle'
    'rhythm-daily'       = 'tests.jungle'
    'rhythm-training'    = 'tests.jungle'
    'rhythm-glucose-now' = 'tests.jungle'
}

$tempRoot = [IO.Path]::GetTempPath()
$run = [guid]::NewGuid().ToString('N')
$scratch = Join-Path $tempRoot "rhythm-ciq-$run"
New-Item -ItemType Directory -Path $scratch | Out-Null
try {
    $archive = Join-Path $scratch 'source.zip'
    $paths = @('apps/connect-iq') + @($projects.Keys | ForEach-Object { "apps/$_" })
    git -C $root archive --format=zip "--output=$archive" HEAD -- @paths
    if ($LASTEXITCODE -ne 0) { throw 'Could not export the committed watch sources.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $scratch

    # The release-mode builds check the real manifests. Only fixture PRGs run.
    $testKey = Join-Path $scratch 'simulator.der'
    $rsa = [Security.Cryptography.RSA]::Create(4096)
    try { [IO.File]::WriteAllBytes($testKey, $rsa.ExportPkcs8PrivateKey()) }
    finally { $rsa.Dispose() }

    foreach ($project in $projects.Keys) {
        Push-Location (Join-Path $scratch "apps/$project")
        try {
            Write-Output "Building $project for fenix6xpro"
            & $compiler -f monkey.jungle -d fenix6xpro -r -w -y $testKey -o (Join-Path $scratch "$project.prg")
            if ($LASTEXITCODE -ne 0) { throw "$project release-mode build failed." }

            # Keep test storage and background registrations away from operator apps.
            $manifestFile = if ($project -eq 'rhythm-glucose-now') { 'fixture/manifest.xml' } else { 'manifest.xml' }
            $manifestPath = (Resolve-Path $manifestFile).Path
            [xml]$manifest = Get-Content -Raw -LiteralPath $manifestPath
            $manifest.DocumentElement.application.SetAttribute('id', [guid]::NewGuid().ToString())
            $manifest.Save($manifestPath)
            $fixture = Join-Path $scratch "$project-$run.prg"
            & $compiler -f $projects[$project] -d fenix6xpro -t -w -y $testKey -o $fixture
            if ($LASTEXITCODE -ne 0) { throw "$project fixture build failed." }
            $result = & $runner $fixture fenix6xpro /t 2>&1
            $result | Write-Output
            if ($LASTEXITCODE -ne 0 -or !($result -match 'PASSED \(passed=[1-9]\d*, failed=0, errors=0\)')) {
                throw "$project simulator suite did not report a clean pass."
            }
        } finally {
            Pop-Location
        }
    }
} finally {
    $created = (Resolve-Path -LiteralPath $scratch).Path
    if ([IO.Path]::GetDirectoryName($created) -eq [IO.Path]::TrimEndingDirectorySeparator($tempRoot) -and
        [IO.Path]::GetFileName($created) -eq "rhythm-ciq-$run") {
        Remove-Item -LiteralPath $created -Recurse -Force
    }
}
