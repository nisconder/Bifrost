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
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Write-HostExamples.ps1') -Destination $target -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $target -Force
$docs = [IO.Directory]::CreateDirectory((Join-Path $target 'docs'))
foreach ($document in (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'docs/portable.txt'))) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "docs/$document") -Destination $docs.FullName -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt') -Destination $target -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $target -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-Dispatch.ps1') -Destination $target -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install-Pi.ps1') -Destination $target -Force
$piDir = [IO.Directory]::CreateDirectory((Join-Path $target 'Pi'))
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'src/Pi/index.ts') -Destination $piDir.FullName -Force
$skill = Join-Path $target 'skills/harness-dispatch'
$null = New-Item -ItemType Directory -Force -Path $skill
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'skills/harness-dispatch/SKILL.md') -Destination $skill -Force
$pluginDir=Join-Path $target 'plugins'
$null=[IO.Directory]::CreateDirectory($pluginDir)
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'plugins/harness-bridge') -Destination $pluginDir -Recurse -Force
if ($PortableArchive) {
    & (Join-Path $PSScriptRoot 'Export-Portable.ps1') -PackageDirectory $target -ArchivePath $PortableArchive
}
