# Attiva NovaShell SOLO per l'utente corrente. Usalo prima in una macchina virtuale.
#
#   install-shell.ps1                  NovaShell parte con Windows, sopra a explorer nascosto (consigliato)
#   install-shell.ps1 -PerPrima        NovaShell parte prima di explorer e lo carica dietro, senza che si veda
#   install-shell.ps1 -SenzaExplorer   NovaShell prende il posto di explorer: meno RAM, ma Impostazioni
#                                      e le app UWP non si aprono
#
# Per tornare a explorer: restore-explorer.ps1
# Se vedi uno schermo vuoto: Ctrl+Alt+Canc > Gestione attività > Esegui nuova attività > powershell,
# poi lancia restore-explorer.ps1.

param([string]$ExePath, [switch]$SenzaExplorer, [switch]$PerPrima)

$ErrorActionPreference = 'Stop'

if (-not $ExePath) {
    # Nella VM lo script sta accanto a NovaShell.exe; nel progetto l'exe è in dist\NovaShell
    $nextToScript = Join-Path $PSScriptRoot 'NovaShell.exe'
    $ExePath = if (Test-Path $nextToScript) { $nextToScript }
               else { Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\NovaShell\NovaShell.exe' }
}
if (-not (Test-Path $ExePath)) {
    throw "NovaShell.exe non trovato in $ExePath. Esegui prima scripts\publish.ps1"
}
$ExePath = (Resolve-Path $ExePath).Path

$winlogon = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
foreach ($key in $winlogon, $run) {
    if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
}

# Le modalità si escludono: attivandone una si tolgono le altre
if ($SenzaExplorer) {
    Remove-ItemProperty -Path $run -Name 'NovaShell' -ErrorAction SilentlyContinue
    Set-ItemProperty -Path $winlogon -Name 'Shell' -Value "`"$ExePath`""
    Write-Host "NovaShell prende il posto di explorer per l'utente $env:USERNAME."
} elseif ($PerPrima) {
    Remove-ItemProperty -Path $run -Name 'NovaShell' -ErrorAction SilentlyContinue
    Set-ItemProperty -Path $winlogon -Name 'Shell' -Value "`"$ExePath`" --first"
    Write-Host "NovaShell parte per prima, con explorer nascosto dietro, per l'utente $env:USERNAME."
} else {
    Remove-ItemProperty -Path $winlogon -Name 'Shell' -ErrorAction SilentlyContinue
    Set-ItemProperty -Path $run -Name 'NovaShell' -Value "`"$ExePath`""
    Write-Host "NovaShell parte con Windows, sopra a explorer, per l'utente $env:USERNAME."
}
Write-Host 'Disconnettiti e rientra per usarla.'
