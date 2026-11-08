<#
.SYNOPSIS
    Prepara PowerShell e il percorso di configurazione per Azure IoT Shipyard.
.EXAMPLE
    ./scripts/Initialize-AzureIoTShipyard.ps1 -ConfigPath D:\Configurations\AzureIoTShipyard -InstallAzAccounts -PersistEnvironment
#>
param(
    [string]$ConfigPath = $(
        if ($env:AZURE_IOT_SHIPYARD_CONFIG_PATH) { $env:AZURE_IOT_SHIPYARD_CONFIG_PATH }
        elseif ($IsWindows -or $env:OS -eq 'Windows_NT') { 'D:\Configurations\AzureIoTShipyard' }
        else { Join-Path $HOME '.config/AzureIoTShipyard' }
    ),
    [switch]$InstallAzAccounts,
    [switch]$PersistEnvironment
)

$ErrorActionPreference = 'Stop'
# Normalizzare subito il path evita divergenze fra processo corrente e variabile persistita.
$ConfigPath = [System.IO.Path]::GetFullPath($ConfigPath)

if (-not (Test-Path -LiteralPath $ConfigPath)) {
    New-Item -ItemType Directory -Path $ConfigPath -Force | Out-Null
}
New-Item -ItemType Directory -Path (Join-Path $ConfigPath 'logs') -Force | Out-Null

if (-not (Get-Module -ListAvailable -Name Az.Accounts)) {
    # L'installazione è opt-in: lo script non modifica automaticamente il profilo PowerShell.
    if ($InstallAzAccounts) {
        Install-Module Az.Accounts -Scope CurrentUser -Repository PSGallery -Force
    }
    else {
        Write-Warning "Az.Accounts non installato. Per il login/browse: Install-Module Az.Accounts -Scope CurrentUser"
    }
}
else {
    Write-Host 'Az.Accounts disponibile.' -ForegroundColor Green
}

if (-not (Get-Command az -ErrorAction SilentlyContinue)) {
    Write-Warning "Azure CLI non installata. E' richiesta dagli step IoT specifici. Su Windows: winget install Microsoft.AzureCLI"
}
else {
    Write-Host 'Azure CLI disponibile.' -ForegroundColor Green
}

if ($PersistEnvironment) {
    # La persistenza è esplicita e a livello utente, non machine-wide.
    [Environment]::SetEnvironmentVariable('AZURE_IOT_SHIPYARD_CONFIG_PATH', $ConfigPath, 'User')
    Write-Host 'Variabile utente AZURE_IOT_SHIPYARD_CONFIG_PATH aggiornata.' -ForegroundColor Green
}

Write-Host "Configurazione: $ConfigPath" -ForegroundColor Cyan
