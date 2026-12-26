# Files copied verbatim from the repository to both local and portable distributions.
'Write-HostExamples.ps1','README.md','THIRD-PARTY-NOTICES.txt','LICENSE','Install-Dispatch.ps1','Install-Pi.ps1'
'skills/harness-dispatch/SKILL.md'
foreach ($document in (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'docs/portable.txt'))) {
    "docs/$document"
}
