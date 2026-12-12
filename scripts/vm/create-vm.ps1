# Crea la macchina virtuale di test per NovaShell. Va eseguito come amministratore.
#   powershell -ExecutionPolicy Bypass -File scripts\vm\create-vm.ps1 -IsoPath "C:\percorso\Win11.iso"
#
# La VM ha 4 processori, da 4 a 8 GB di RAM, un disco da 64 GB (occupa solo lo spazio usato),
# TPM e Secure Boot (richiesti da Windows 11) e la rete "Default Switch".

param(
    [Parameter(Mandatory = $true)][string]$IsoPath,
    [string]$Name = 'NovaShell-Test',
    [int]$Cpu = 4,
    [long]$DiskGB = 64
)

$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
$hyperVAdmins = New-Object Security.Principal.SecurityIdentifier('S-1-5-32-578')
if (-not ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or $principal.IsInRole($hyperVAdmins))) {
    throw 'Serve PowerShell come amministratore, oppure essere nel gruppo Amministratori Hyper-V (lo fa enable-hyperv.ps1).'
}
if (-not (Get-Command New-VM -ErrorAction SilentlyContinue)) {
    throw 'Hyper-V non è attivo: esegui prima scripts\vm\enable-hyperv.ps1 e riavvia.'
}
if (-not (Test-Path $IsoPath)) { throw "ISO non trovata: $IsoPath" }
if (Get-VM -Name $Name -ErrorAction SilentlyContinue) { throw "Esiste già una VM chiamata $Name." }

$vhdFolder = (Get-VMHost).VirtualHardDiskPath
$vhdPath = Join-Path $vhdFolder "$Name.vhdx"

$switch = Get-VMSwitch -Name 'Default Switch' -ErrorAction SilentlyContinue
$vmArgs = @{
    Name               = $Name
    Generation         = 2
    MemoryStartupBytes = 4GB
    NewVHDPath         = $vhdPath
    NewVHDSizeBytes    = $DiskGB * 1GB
}
if ($switch) { $vmArgs.SwitchName = $switch.Name }
$vm = New-VM @vmArgs

Set-VMProcessor -VM $vm -Count $Cpu
Set-VMMemory -VM $vm -DynamicMemoryEnabled $true -MinimumBytes 2GB -StartupBytes 4GB -MaximumBytes 8GB

# Windows 11 richiede TPM e Secure Boot
Set-VMKeyProtector -VM $vm -NewLocalKeyProtector
Enable-VMTPM -VM $vm
Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate 'MicrosoftWindows'

# ISO di installazione come primo dispositivo di avvio
$dvd = Add-VMDvdDrive -VM $vm -Path (Resolve-Path $IsoPath).Path -Passthru
Set-VMFirmware -VM $vm -FirstBootDevice $dvd

# Sessione base: quella avanzata non mostrava la schermata di accesso (account Microsoft/PIN).
# I file si copiano con scripts\vm\deploy.ps1.
Set-VMHost -EnableEnhancedSessionMode $false
Set-VM -VM $vm -CheckpointType Standard -AutomaticCheckpointsEnabled $false

# Permette di copiare file nella VM dal tuo PC (Copy-VMFile)
Enable-VMIntegrationService -VM $vm -Name (Get-VMIntegrationService -VM $vm | Where-Object { $_.Id -match '6C09BB55-D683-4DA0-8931-C9BF705F6480' }).Name

Write-Host ''
Write-Host "VM '$Name' creata."
Write-Host 'Aprila da Gestione Hyper-V, premi Avvia e poi un tasto quando compare "Press any key to boot from CD or DVD".'
