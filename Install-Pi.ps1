[CmdletBinding()]
param(
    [string]$PackageDirectory = $PSScriptRoot,
    [string]$AgentDirectory = (Join-Path $env:USERPROFILE '.pi/agent'),
    [string]$DataRoot = (Join-Path $env:LOCALAPPDATA 'HarnessBridge'),
    [string[]]$Workspace = @(),
    [switch]$AutoLaunch
)
$ErrorActionPreference = 'Stop'
$adapter = (Resolve-Path -LiteralPath (Join-Path $PackageDirectory 'Mcp/HarnessBridge.Mcp.exe')).Path
$entry = (Resolve-Path -LiteralPath (Join-Path $PackageDirectory 'Pi/index.ts')).Path
$agent = (Resolve-Path -LiteralPath $AgentDirectory).Path
$folder = Join-Path $agent 'extensions/bifrost'
$settings = Join-Path $folder 'bridge.json'
$extension = Join-Path $folder 'index.ts'
if (Test-Path -LiteralPath $folder) {
    if (!(Test-Path -LiteralPath $settings -PathType Leaf)) { throw "Existing unrecognized extension at $folder" }
    $existing = Get-Content -LiteralPath $settings -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($existing.managedBy -ne 'Bifrost' -or ((Test-Path -LiteralPath $extension) -and
        $existing.sha256 -ne (Get-FileHash -LiteralPath $extension -Algorithm SHA256).Hash)) {
        throw "Refusing to replace an unmanaged or locally modified extension at $folder"
    }
}
$scopes = @($Workspace | ForEach-Object {
    $item = Get-Item -LiteralPath $_
    if (!$item.PSIsContainer) { throw "Expected a project folder: $_" }
    $item.FullName
})
if ($AutoLaunch -and !(Test-Path -LiteralPath (Join-Path $agent 'bin/pi-launcher.js') -PathType Leaf)) {
    throw 'AutoLaunch requires the official Pi installation for Windows. Omit -AutoLaunch to use /bifrost in an open session.'
}
$cfg = [ordered]@{
    managedBy = 'Bifrost'
    sha256 = (Get-FileHash -LiteralPath $entry -Algorithm SHA256).Hash
    command = $adapter
    data = [IO.Path]::GetFullPath($DataRoot)
    autoLaunch = [bool]$AutoLaunch
    workspaces = $scopes
}
$null = [IO.Directory]::CreateDirectory($folder)
$utf8 = [Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText($settings,($cfg | ConvertTo-Json -Depth 5),$utf8)
[IO.File]::Copy($entry,$extension,$true)
Write-Output "Pi extension: $extension"
Write-Output "Bifrost data: $($cfg.data)"
Write-Output "Open chats: /reload, then /bifrost in the project. Auto-launch dedicated Pi sessions: $($cfg.autoLaunch)"
