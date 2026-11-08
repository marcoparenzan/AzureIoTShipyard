<#
.SYNOPSIS
    Crea una cartella/zip self-contained di Azure IoT Shipyard per installare AIO su una VM Windows.
.EXAMPLE
    ./scripts/Publish-AioWindowsPackage.ps1
.EXAMPLE
    ./scripts/Publish-AioWindowsPackage.ps1 -OutputPath D:\packages\aio-vm -NoArchive
#>
param(
    [string]$OutputPath,
    [switch]$NoArchive
)

$ErrorActionPreference = 'Stop'
# Il root è derivato dalla posizione dello script, quindi il publisher funziona
# indipendentemente dalla current directory della shell.
$repositoryRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutputPath) { $OutputPath = Join-Path $repositoryRoot 'artifacts\azure-aio-windows' }
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)

if (Test-Path -LiteralPath $OutputPath) {
    # Non sovrascrivere un package precedente: potrebbe essere il solo artefatto collaudato.
    throw "La destinazione esiste gia': '$OutputPath'. Scegliere un'altra cartella o rimuoverla esplicitamente."
}

$project = Join-Path $repositoryRoot 'src\AzureIoTShipyard.Console\AzureIoTShipyard.Console.csproj'
dotnet publish $project -c Release -f net11.0 -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=None -o $OutputPath
if ($LASTEXITCODE -ne 0) { throw "dotnet publish ha restituito exit code $LASTEXITCODE" }

$proceduresTarget = Join-Path $OutputPath 'procedures'
# Il package VM include solo runtime condiviso e procedura AIO, riducendo superficie e dimensione.
New-Item -ItemType Directory -Path $proceduresTarget | Out-Null
Copy-Item -Recurse -LiteralPath (Join-Path $repositoryRoot 'procedures\_shared') -Destination $proceduresTarget
Copy-Item -Recurse -LiteralPath (Join-Path $repositoryRoot 'procedures\azure-aio') -Destination $proceduresTarget
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'packaging\azure-aio-windows\Start-AzureIoTShipyard.cmd') -Destination $OutputPath
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'packaging\azure-aio-windows\README.md') -Destination (Join-Path $OutputPath 'README.md')
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'scripts\Initialize-AzureIoTShipyard.ps1') -Destination $OutputPath

if (-not $NoArchive) {
    # Anche l'archivio non viene sostituito implicitamente.
    $archivePath = "$OutputPath.zip"
    if (Test-Path -LiteralPath $archivePath) { throw "L'archivio esiste gia': '$archivePath'." }
    Compress-Archive -Path (Join-Path $OutputPath '*') -DestinationPath $archivePath
    Write-Host "Archivio creato: $archivePath" -ForegroundColor Green
}
Write-Host "Pacchetto creato: $OutputPath" -ForegroundColor Green
