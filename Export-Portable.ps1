param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$ArchivePath
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$target = [IO.Path]::GetFullPath($ArchivePath)
$null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
$temporary = $target + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
$members = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)

function Add-MemberFile([string]$name, [string]$base) {
    $path = Join-Path $base $name
    if (-not [IO.File]::Exists($path)) { throw "Missing release file $name" }
    $members[$name.Replace('\','/')] = $path
}

# Take runtime assets from the build manifest. Personal settings and field-test records
# can live beside an installed release and are outside this distribution manifest.
foreach ($component in @('Desktop','Mcp','Panel')) {
    $assembly = "HarnessBridge.$component"
    foreach ($suffix in @('.exe','.deps.json','.runtimeconfig.json')) {
        Add-MemberFile "$component/$assembly$suffix" $package
    }
    $deps = Get-Content -LiteralPath (Join-Path $package "$component/$assembly.deps.json") -Encoding UTF8 -Raw | ConvertFrom-Json
    $libraries = $deps.targets.PSObject.Properties[$deps.runtimeTarget.name].Value
    foreach ($library in $libraries.PSObject.Properties) {
        foreach ($asset in $library.Value.runtime.PSObject.Properties) {
            if ($asset.Name -like '*.dll') {
                Add-MemberFile "$component/$([IO.Path]::GetFileName($asset.Name))" $package
            }
        }
        foreach ($asset in $library.Value.runtimeTargets.PSObject.Properties) {
            if ($asset.Value.rid -eq 'win-x64') { Add-MemberFile "$component/$($asset.Name)" $package }
        }
    }
}
foreach ($asset in @(
    'README.md','LICENSE','THIRD-PARTY-NOTICES.txt','Write-HostExamples.ps1','Install-Dispatch.ps1','Install-Pi.ps1',
    'configs/codex.toml','configs/antigravity.json','configs/claude-code.json','configs/gemini-cli.json',
    'skills/harness-dispatch/SKILL.md','plugins/harness-bridge/plugin.json','plugins/harness-bridge/hooks.json',
    'plugins/harness-bridge/scripts/observe.cmd','plugins/harness-bridge/skills/harness-worker/SKILL.md'
)) { Add-MemberFile $asset $PSScriptRoot }

foreach ($document in (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'docs/portable.txt'))) {
    Add-MemberFile "docs/$document" $PSScriptRoot
}
Add-MemberFile 'Pi/index.ts' $package
try {
    $zip = [IO.Compression.ZipFile]::Open($temporary,[IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($asset in $members.GetEnumerator()) {
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$asset.Value,('HarnessBridge-Windows/'+$asset.Key))
        }
    } finally { $zip.Dispose() }
    if ([IO.File]::Exists($target)) { [IO.File]::Replace($temporary,$target,[System.Management.Automation.Language.NullString]::Value) }
    else { [IO.File]::Move($temporary,$target) }
} finally {
    if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
}
Get-FileHash -LiteralPath $target -Algorithm SHA256
