param(
    [Parameter(Mandatory)][string]$Id,
    [Parameter(Mandatory)][string]$ProjectRoot,
    [Parameter(Mandatory)]
    [ValidateSet('test', 'production')][string]$Environment,
    [string]$PhpExecutable = 'php',
    [string]$DataDirectory,
    [string]$DefaultCompanyConfigKey,
    [switch]$Replace
)
$ErrorActionPreference = 'Stop'
$arguments = @((Join-Path $PSScriptRoot 'setup.py'), 'register',
    '--id', $Id, '--project-root', $ProjectRoot,
    '--environment', $Environment, '--php', $PhpExecutable)
if ($DataDirectory) { $arguments += @('--data-dir', $DataDirectory) }
if ($DefaultCompanyConfigKey) {
    $arguments += @('--default-company-config-key', $DefaultCompanyConfigKey)
}
if ($Replace) { $arguments += '--replace' }
& python @arguments
if ($LASTEXITCODE -ne 0) { throw 'Project registration failed.' }
