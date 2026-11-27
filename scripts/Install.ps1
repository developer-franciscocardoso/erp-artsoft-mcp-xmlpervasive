param(
    [string]$DataDirectory,
    [switch]$WithOdbc,
    [switch]$RegisterCodex
)
$ErrorActionPreference = 'Stop'
$arguments = @((Join-Path $PSScriptRoot 'setup.py'), 'install')
if ($DataDirectory) { $arguments += @('--data-dir', $DataDirectory) }
if ($WithOdbc) { $arguments += '--with-odbc' }
if ($RegisterCodex) { $arguments += '--register-codex' }
& python @arguments
if ($LASTEXITCODE -ne 0) { throw 'Installation failed.' }
