param([string]$PackageDirectory = $PSScriptRoot, [string]$UserDirectory = $env:USERPROFILE)
$ErrorActionPreference = 'Stop'
$adapter = (Resolve-Path -LiteralPath (Join-Path $PackageDirectory 'Mcp/HarnessBridge.Mcp.exe')).Path
& (Join-Path $PackageDirectory 'Write-HostExamples.ps1') -PackageDirectory $PackageDirectory
& $adapter --install-dispatch --user-dir $UserDirectory
if ($LASTEXITCODE -ne 0) { throw 'Harness Bridge 安装未完成。' }
