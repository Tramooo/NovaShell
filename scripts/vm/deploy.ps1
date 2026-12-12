# Copia dist\NovaShell nella VM, in C:\NovaShell. Nella VM NovaShell deve essere chiusa.
#   powershell -ExecutionPolicy Bypass -File scripts\vm\deploy.ps1
param([string]$Name = 'NovaShell-Test', [string]$Destination = 'C:\NovaShell')

$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'dist\NovaShell'
if (-not (Test-Path $src)) { throw 'Esegui prima scripts\publish.ps1' }

$files = @(Get-ChildItem $src -Recurse -File)
foreach ($f in $files) {
    $rel = $f.FullName.Substring($src.Length + 1)
    Copy-VMFile -Name $Name -SourcePath $f.FullName -DestinationPath "$Destination\$rel" -CreateFullPath -FileSource Host -Force
}
Write-Host "Copiati $($files.Count) file in $Destination nella VM $Name."
