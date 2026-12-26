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
$assets = @(& (Join-Path $PSScriptRoot 'Get-ReleaseFiles.ps1')) + @('src/Pi/index.ts','plugins/harness-bridge')
foreach ($asset in $assets) {
    $relative = $asset -replace '^src/',''
    $folder = [IO.Path]::GetDirectoryName((Join-Path $target $relative))
    $null = [IO.Directory]::CreateDirectory($folder)
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $asset) -Destination $folder -Recurse -Force
}
if ($PortableArchive) {
    & (Join-Path $PSScriptRoot 'Export-Portable.ps1') -PackageDirectory $target -ArchivePath $PortableArchive
}
