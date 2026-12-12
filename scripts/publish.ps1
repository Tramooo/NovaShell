# Compila NovaShell in una cartella pronta da usare: dist\NovaShell\NovaShell.exe
# e crea dist\NovaShell.zip da copiare nella macchina virtuale.
# La versione è autonoma (contiene .NET), quindi nella VM non serve installare niente.
# I file .NET, ManagedShell compreso, stanno dentro NovaShell.exe: accanto restano solo librerie firmate da Microsoft.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'dist\NovaShell'
$zip = Join-Path $root 'dist\NovaShell.zip'

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish (Join-Path $root 'src\NovaShell\NovaShell.csproj') -c Release -r win-x64 --self-contained true `
    -p:DebugType=none -p:PublishSingleFile=true -o $out --nologo
if ($LASTEXITCODE -ne 0) { throw 'Compilazione non riuscita' }

# Gli script servono anche dentro la VM; le licenze vanno distribuite con il programma
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'THIRD-PARTY-NOTICES.md'), (Join-Path $root 'PRIVACY.md'), (Join-Path $root 'README.md') $out
Copy-Item (Join-Path $root 'licenses') $out -Recurse
$dotnet = Split-Path (Get-Command dotnet).Source -Parent
Copy-Item (Join-Path $dotnet 'LICENSE.txt') (Join-Path $out 'licenses\dotnet-LICENSE.txt')
Copy-Item (Join-Path $dotnet 'ThirdPartyNotices.txt') (Join-Path $out 'licenses\dotnet-ThirdPartyNotices.txt')
Copy-Item (Join-Path $PSScriptRoot 'install-shell.ps1'), (Join-Path $PSScriptRoot 'restore-explorer.ps1') $out

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$out\*" -DestinationPath $zip

Write-Host "Pronto: $out\NovaShell.exe"
Write-Host "Da copiare nella VM: $zip"
