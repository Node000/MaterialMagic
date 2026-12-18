param([Parameter(Mandatory)][string]$Unity)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$stage = Join-Path $root "Library/Locus/tmp/publisher-$stamp"
$output = Join-Path $root "Builds/OxyDungeon-EN-$stamp"
New-Item -ItemType Directory -Path "$stage/Packages" | Out-Null
Copy-Item "$root/Packages/manifest.json","$root/Packages/packages-lock.json" "$stage/Packages"
foreach ($folder in 'ProjectSettings','Assets') {
    robocopy "$root/$folder" "$stage/$folder" /E /XJ /XD LocalSettings Docs /XF LocalSettings.meta Docs.meta /R:0 /NFL /NDL /NJH /NJS
    if ($LASTEXITCODE -ge 8) { throw "Copy failed for $folder" }
}
Copy-Item "$PSScriptRoot/PublisherBuild.cs" "$stage/Assets/Editor"
$previous = $env:OXY_PUBLISHER_OUTPUT
try {
    $env:OXY_PUBLISHER_OUTPUT = $output
    $process = Start-Process -FilePath $Unity -WindowStyle Hidden -PassThru -ArgumentList (
        '-batchmode -quit -projectPath "' + $stage +
        '" -buildTarget Win64 -executeMethod PublisherBuild.Build -logFile "' + $stage + '/build.log"')
    $process.WaitForExit()
    if ($process.ExitCode -ne 0 -or !(Test-Path "$output/OxyDungeon.exe")) {
        throw "Unity build failed. See $stage/build.log"
    }
} finally {
    $env:OXY_PUBLISHER_OUTPUT = $previous
}
$files = Get-ChildItem -LiteralPath $output | Where-Object Name -NotLike '*DoNotShip*'
Compress-Archive -LiteralPath $files.FullName -DestinationPath "$output.zip"
Write-Output "$output.zip"
