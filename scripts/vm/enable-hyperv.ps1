# Attiva Hyper-V. Va eseguito come amministratore e richiede un riavvio.
#   powershell -ExecutionPolicy Bypass -File scripts\vm\enable-hyperv.ps1

$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Apri PowerShell come amministratore e rilancia lo script.'
}

$feature = Get-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All
if ($feature.State -ne 'Enabled') {
    Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V-All -All -NoRestart | Out-Null
    Write-Host 'Hyper-V attivato.'
} else {
    Write-Host 'Hyper-V è già attivo.'
}

# Aggiunge il tuo utente al gruppo "Amministratori Hyper-V" (SID S-1-5-32-578, il nome cambia con la lingua):
# così le VM si gestiscono senza aprire PowerShell come amministratore.
$group = Get-LocalGroup -SID 'S-1-5-32-578'
$me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
if (-not (Get-LocalGroupMember -Group $group -ErrorAction SilentlyContinue | Where-Object Name -eq $me)) {
    Add-LocalGroupMember -Group $group -Member $me
    Write-Host "Aggiunto $me al gruppo $($group.Name)."
}

Write-Host 'Riavvia il PC per completare.'
