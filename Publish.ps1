param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts/HarnessBridge-Windows'),
    [string]$Dotnet = 'dotnet',
    [string]$PortableArchive
)
$ErrorActionPreference = 'Stop'
$target = [IO.Path]::GetFullPath($OutputDirectory)
foreach ($name in @('Desktop','Mcp','Panel')) {
    $project = Join-Path $PSScriptRoot "src/$name/$name.csproj"
    & $Dotnet publish $project -c Release --self-contained false -o (Join-Path $target $name)
    if ($LASTEXITCODE -ne 0) { throw "发布 $name 失败。" }
}
& (Join-Path $PSScriptRoot 'Write-HostExamples.ps1') -PackageDirectory $target
function Copy-PackageAsset([string]$Name, [string]$Folder = '') {
    $destination = [IO.Directory]::CreateDirectory((Join-Path $target $Folder))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $Name) -Destination $destination.FullName -Recurse -Force
}
Copy-PackageAsset 'Write-HostExamples.ps1'
Copy-PackageAsset 'README.md'
foreach ($document in (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'docs/portable.txt'))) {
    Copy-PackageAsset "docs/$document" 'docs'
}
foreach ($file in 'THIRD-PARTY-NOTICES.txt','LICENSE','Install-Dispatch.ps1','Install-Pi.ps1') {
    Copy-PackageAsset $file
}
Copy-PackageAsset 'src/Pi/index.ts' 'Pi'
Copy-PackageAsset 'skills/harness-dispatch/SKILL.md' 'skills/harness-dispatch'
Copy-PackageAsset 'plugins/harness-bridge' 'plugins'
if ($PortableArchive) {
    & (Join-Path $PSScriptRoot 'Export-Portable.ps1') -PackageDirectory $target -ArchivePath $PortableArchive
}
