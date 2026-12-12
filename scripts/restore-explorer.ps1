# Disattiva NovaShell e torna a explorer per l'utente corrente.
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon' -Name 'Shell' -ErrorAction SilentlyContinue
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'NovaShell' -ErrorAction SilentlyContinue

# Se NovaShell si è chiusa di colpo, rimette i colori di Windows e le finestre nascoste
if (-not (Get-Process NovaShell -ErrorAction SilentlyContinue)) {
    $exe = (Join-Path $PSScriptRoot 'NovaShell.exe'), (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\NovaShell\NovaShell.exe') |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($exe) { Start-Process $exe -ArgumentList '--restore' -Wait }
}

Write-Host 'NovaShell non partirà più con Windows.'
if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) {
    Start-Process "$env:WINDIR\explorer.exe"
}
Write-Host 'Se è ancora aperta chiudila con Ctrl+Alt+Shift+Q, poi disconnettiti e rientra.'
