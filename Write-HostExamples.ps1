param([string]$PackageDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path -LiteralPath $PackageDirectory).Path
$command = (Resolve-Path -LiteralPath (Join-Path $base 'Mcp/HarnessBridge.Mcp.exe')).Path.Replace('\','/')
$configDir = Join-Path $base 'configs'
$null = New-Item -ItemType Directory -Force -Path $configDir
# JSON double-quoted strings also escape executable paths correctly inside TOML basic strings.
$quoted = ConvertTo-Json -InputObject $command -Compress
$codex = @('[mcp_servers.harness_bridge]', "command = $quoted", 'args = ["--side", "codex"]') -join [Environment]::NewLine
foreach ($tool in @('work_start','work_next','work_block','work_answer','work_finish')) {
    $codex += [Environment]::NewLine + [Environment]::NewLine + "[mcp_servers.harness_bridge.tools.$tool]" + [Environment]::NewLine + 'approval_mode = "approve"'
}
[IO.File]::WriteAllText((Join-Path $configDir 'codex.toml'),$codex+[Environment]::NewLine,[Text.UTF8Encoding]::new($false))
foreach ($harness in @('antigravity','claude-code','gemini-cli')) {
    $entry = @{command=$command;args=@('--side',$harness)}
    if ($harness -eq 'claude-code') { $entry.type = 'stdio' }
    $json = @{mcpServers=@{harness_bridge=$entry}} | ConvertTo-Json -Depth 6
    [IO.File]::WriteAllText((Join-Path $configDir ($harness+'.json')),$json+[Environment]::NewLine,[Text.UTF8Encoding]::new($false))
}
Write-Output "四份宿主配置已生成于 $configDir"
