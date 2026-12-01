param(
    [Parameter(Mandatory)][string]$Workspace,
    [Parameter(Mandatory)][string]$BaselineExe,
    [Parameter(Mandatory)][string]$CandidateExe,
    [string]$PreviousCandidateExe,
    [switch]$MigrateServerNames
)
$ErrorActionPreference='Stop'
$folder=[IO.Path]::GetFullPath($Workspace)
$bins=[ordered]@{
    baseline=(Resolve-Path -LiteralPath $BaselineExe).Path
    candidate=(Resolve-Path -LiteralPath $CandidateExe).Path
}
$utf8=[Text.UTF8Encoding]::new($false)
function Test-ProfileText([string]$Path,[string]$Expected) {
    $actual=[IO.File]::ReadAllText($Path)
    if ([IO.Path]::GetExtension($Path) -ieq '.json') {
        return $actual.Replace("`r`n","`n").TrimEnd([char]10) -ceq $Expected.Replace("`r`n","`n").TrimEnd([char]10)
    }
    return $actual -ceq $Expected
}
function Get-ManagedText([string]$Path,[string]$Key) {
    if (![IO.File]::Exists($Path)) {return}
    foreach ($profileFiles in $knownProfiles) {
        $candidate=$profileFiles[$Key]
        if ($candidate -and (Test-ProfileText $Path $candidate)) {return $candidate}
    }
    throw "Benchmark profile file already exists with different content: $Path"
}
function Write-ProfileFile([string]$Path,[string]$Body,[string]$Old) {
    if ($Old) {
        if ($Old -ceq $Body) {return}
        $temp=$Path+'.'+[Guid]::NewGuid().ToString('N')+'.tmp'
        try {
            [IO.File]::WriteAllText($temp,$Body,$utf8)
            if (!(Test-ProfileText $Path $old)) {throw "Benchmark profile changed during update: $Path"}
            [IO.File]::Replace($temp,$Path,[System.Management.Automation.Language.NullString]::Value)
        } finally {if ([IO.File]::Exists($temp)) {[IO.File]::Delete($temp)}}
        return
    }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path)) | Out-Null
    $stream=[IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $bytes=$utf8.GetBytes($Body)
        $stream.Write($bytes,0,$bytes.Length)
    } finally {$stream.Dispose()}
}
$plugin=Join-Path $folder '.agents/plugins/bifrost-perf'
$legacy=Join-Path $plugin 'mcp_config.json'
$direct=Join-Path $folder '.agents/mcp_config.json'
function New-DesktopProfile([bool]$Scoped,[string]$CandidateBin) {
    $files=[ordered]@{}
    $servers=[ordered]@{}
    $toml=[Collections.Generic.List[string]]::new()
    $ports=@{baseline=47261;candidate=47263}
    foreach ($key in $bins.Keys) {
        $exe=if ($key -eq 'candidate') {$CandidateBin} else {$bins[$key]}
        $exe=$exe.Replace('\','/')
        $data=(Join-Path $folder "data/$key").Replace('\','/')
        $server='bifrost_perf_'+$key
        if ($Scoped) {
            $sha=[Security.Cryptography.SHA256]::Create()
            try { $digest=$sha.ComputeHash($utf8.GetBytes($data.ToUpperInvariant())) } finally { $sha.Dispose() }
            $server+='_'+[BitConverter]::ToString($digest,0,8).Replace('-','').ToLowerInvariant()
        }
        $port=[string]$ports[$key]
        $entry=[ordered]@{command=$exe;args=@('--side','antigravity','--data',$data,'--base-port',$port)}
        $manifest=[ordered]@{display_name="Bifrost perf $key";command=$exe;args=@('--antigravity-sidecar','--data',$data);restart_policy='always'}
        $toml.Add("[mcp_servers.$server]")
        $toml.Add("command = "+(ConvertTo-Json $exe -Compress))
        $toml.Add("args = "+(ConvertTo-Json @('--side','codex','--data',$data,'--base-port',$port) -Compress))
        if ($Scoped) {
            $entry.env=@{HARNESSBRIDGE_MCP_SERVER=$server}
            $manifest.env=$entry.env
            $toml.Add("[mcp_servers.$server.env]")
            $toml.Add("HARNESSBRIDGE_MCP_SERVER = "+(ConvertTo-Json $server -Compress))
        }
        $toml.Add('')
        $servers[$server]=$entry
        $files[(Join-Path $plugin "sidecars/$key/sidecar.json")]=$manifest|ConvertTo-Json -Depth 5
    }
    $files[$direct]=@{mcpServers=$servers}|ConvertTo-Json -Depth 8
    $files[(Join-Path $folder '.codex/config.toml')]=$toml -join "`n"
    return $files
}
$registration=if ([IO.File]::Exists($direct)) {$direct} elseif ([IO.File]::Exists($legacy)) {$legacy}
$useScoped=$true
if ($registration -and !$MigrateServerNames) {
    $registered=ConvertFrom-Json ([IO.File]::ReadAllText($registration))
    $useScoped=$registered.mcpServers.PSObject.Properties.Name -cnotcontains 'bifrost_perf_candidate'
}
$files=New-DesktopProfile $useScoped $bins.candidate
$files[(Join-Path $folder 'perf_trace.py')]=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'perf_trace.py'))
$meta=[ordered]@{name='bifrost-perf';displayName='Bifrost perf';version='1.0.0';description='Isolated benchmark adapters for this project.'}
$files[(Join-Path $plugin 'plugin.json')]=$meta|ConvertTo-Json
$knownProfiles=@($files)
if ($MigrateServerNames) { $knownProfiles+=New-DesktopProfile $false $bins.candidate }
if ($PreviousCandidateExe) {
    $previousBin=(Resolve-Path -LiteralPath $PreviousCandidateExe).Path
    $knownProfiles+=New-DesktopProfile $useScoped $previousBin
    if ($MigrateServerNames) { $knownProfiles+=New-DesktopProfile $false $previousBin }
}
$previousPlugin=Get-ManagedText $legacy $direct
$before=@{}
foreach ($file in $files.GetEnumerator()) {
    $before[$file.Key]=Get-ManagedText $file.Key $file.Key
}
foreach ($file in $files.GetEnumerator()) {
    Write-ProfileFile $file.Key $file.Value $before[$file.Key]
}
# Remove only an identical generated registration after the direct project configuration is in place.
if ($previousPlugin -and (Test-ProfileText $legacy $previousPlugin) -and (Test-ProfileText $direct $files[$direct])) {
    [IO.File]::Delete($legacy)
}
Write-Output $folder
