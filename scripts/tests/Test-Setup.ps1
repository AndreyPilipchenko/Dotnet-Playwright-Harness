<#
.SYNOPSIS
End-to-end checks for setup.ps1 and update.ps1. Run on both Windows PowerShell 5.1 and PowerShell 7:

  powershell -NoProfile -NonInteractive -File scripts/tests/Test-Setup.ps1
  pwsh -NoProfile -NonInteractive -File scripts/tests/Test-Setup.ps1

Works in a temporary folder and never touches this repository. Exits 1 on the first failed check.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ('harness-setup-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null
$shell = (Get-Process -Id $PID).Path
$failures = 0

function Check([string]$What, [bool]$Condition) {
    if ($Condition) { Write-Host "  ok    $What" }
    else { Write-Host "  FAIL  $What" -ForegroundColor Red; $script:failures++ }
}

function Invoke-Script([string]$Path, [string[]]$Arguments) {
    # Runs a script in a child process of the same PowerShell edition; returns exit code and output.
    $ErrorActionPreference = 'Continue'
    $output = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Path @Arguments 2>&1 | Out-String
    return @{ Code = $LASTEXITCODE; Output = $output }
}

function Test-ClaudeMdImport([string]$Project) {
    # The root CLAUDE.md imports the harness instructions exactly once, and the imported file exists.
    $path = Join-Path $Project 'CLAUDE.md'
    if (-not (Test-Path -LiteralPath $path)) { return $false }
    $lines = @([IO.File]::ReadAllLines($path) | Where-Object { $_.Trim() -eq '@.harness/templates/CLAUDE.harness.md' })
    return ($lines.Count -eq 1) -and (Test-Path (Join-Path $Project '.harness\templates\CLAUDE.harness.md'))
}

function Read-Json([string]$Path) { return [IO.File]::ReadAllText($Path) | ConvertFrom-Json }

function Get-HarnessHandlerCount([string]$SettingsPath) {
    $text = [IO.File]::ReadAllText($SettingsPath)
    return ([regex]::Matches($text, 'Harness\.Tools\.dll')).Count
}

try {
    Write-Host "PowerShell $($PSVersionTable.PSVersion) ($($PSVersionTable.PSEdition)); work folder $work"

    # A copy of the harness, so update.ps1 can be tested against a "newer" harness.
    $harness = Join-Path $work 'harness'
    New-Item -ItemType Directory -Path $harness | Out-Null
    foreach ($item in @('scripts', 'templates', '.claude', 'LICENSE', 'NOTICE.md')) {
        Copy-Item -Recurse -LiteralPath (Join-Path $repo $item) -Destination $harness
    }
    New-Item -ItemType Directory -Path (Join-Path $harness 'tools') | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'tools\Directory.Build.props'), (Join-Path $repo 'tools\Directory.Packages.props') -Destination (Join-Path $harness 'tools')
    $toolCopy = Join-Path $harness 'tools\Harness.Tools'
    New-Item -ItemType Directory -Path $toolCopy | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $repo 'tools\Harness.Tools') | Where-Object { $_.Name -notin @('bin', 'obj') } |
        Copy-Item -Recurse -Destination $toolCopy

    # Local files a maintainer may leave under .claude (a Claude Code worktree, a plan) must not ship.
    $stray = Join-Path $harness '.claude\worktrees\spike'
    New-Item -ItemType Directory -Force -Path $stray | Out-Null
    Set-Content -LiteralPath (Join-Path $stray 'notes.md') -Value 'local'

    $project = Join-Path $work 'shop-tests'
    $setup = Join-Path $harness 'scripts\setup.ps1'

    Write-Host 'First install without -Framework, non-interactive'
    $r = Invoke-Script $setup @('-Target', $project)
    Check 'fails' ($r.Code -ne 0)
    Check 'says to pass -Framework' ($r.Output -match '-Framework')

    Write-Host 'Refuses to install into the harness itself'
    $r = Invoke-Script $setup @('-Target', $harness, '-Framework', 'nunit')
    Check 'fails' ($r.Code -ne 0)

    Write-Host 'First install into a project that already has Playwright tests, without -Framework'
    $existing = Join-Path $work 'existing-tests'
    New-Item -ItemType Directory -Path (Join-Path $existing 'Shop.Tests') | Out-Null
    Set-Content -LiteralPath (Join-Path $existing 'Shop.Tests\Shop.Tests.csproj') -Value @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>
  <ItemGroup>
    <PackageReference Include='Microsoft.Playwright.NUnit' Version='1.0.0' />
    <PackageReference Include="NUnit" Version="4.0.0" />
  </ItemGroup>
</Project>
'@
    # A junction back to the project root must not send either scan into a loop.
    New-Item -ItemType Junction -Path (Join-Path $existing 'Shop.Tests\loop') -Target $existing | Out-Null
    $r = Invoke-Script $setup @('-Target', $existing)
    Check "exits 0 $(if ($r.Code -ne 0) { $r.Output })" ($r.Code -eq 0)
    $existingJson = Read-Json (Join-Path $existing '.harness\project.json')
    Check 'records the project''s framework, target framework and runner' ($existingJson.framework -eq 'nunit' -and $existingJson.targetFramework -eq 'net8.0' -and $existingJson.runner -eq 'vstest')
    Check 'points to adopting, not scaffolding' ($r.Output -match 'adopt' -and $r.Output -notmatch 'scaffold --framework')
    $existingSetup = Join-Path $existing '.harness\setup.ps1'
    $r = Invoke-Script $existingSetup @()
    Check "re-run before the layout still points to adopting $(if ($r.Code -ne 0) { $r.Output })" ($r.Code -eq 0 -and $r.Output -match 'adopt' -and $r.Output -notmatch 'scaffold --framework')
    $existingJson | Add-Member -NotePropertyName 'layout' -NotePropertyValue ([pscustomobject]@{ tests = @('Shop.Tests') })
    [IO.File]::WriteAllText((Join-Path $existing '.harness\project.json'), ($existingJson | ConvertTo-Json -Depth 5))
    $r = Invoke-Script $existingSetup @()
    Check "re-run with a layout prints neither hint $(if ($r.Code -ne 0) { $r.Output })" ($r.Code -eq 0 -and $r.Output -notmatch 'adopt' -and $r.Output -notmatch 'scaffold --framework')

    Write-Host 'First install'
    $r = Invoke-Script $setup @('-Target', $project, '-Framework', 'nunit', '-Name', 'Acme.Shop')
    Check "exits 0 $(if ($r.Code -ne 0) { $r.Output })" ($r.Code -eq 0)
    Check 'builds the tool' (Test-Path (Join-Path $project '.harness\tools\bin\Harness.Tools.dll'))
    Check 'copies setup and update' ((Test-Path (Join-Path $project '.harness\setup.ps1')) -and (Test-Path (Join-Path $project '.harness\update.ps1')))
    Check 'copies the templates' (Test-Path (Join-Path $project '.harness\templates\settings.harness.json'))
    Check 'copies the agents' (Test-Path (Join-Path $project '.claude\agents\suite-runner.md'))
    Check 'copies the skills' (Test-Path (Join-Path $project '.claude\skills\pom-architecture\SKILL.md'))
    Check 'copies nothing else from .claude' (-not (Test-Path (Join-Path $project '.claude\worktrees')))
    $projectJson = Read-Json (Join-Path $project '.harness\project.json')
    Check 'records the framework' ($projectJson.framework -eq 'nunit' -and $projectJson.name -eq 'Acme.Shop')
    Check 'prints the scaffold command with the recorded values' ($r.Output -match 'scaffold --framework nunit --name Acme\.Shop ')
    $settings = Join-Path $project '.claude\settings.json'
    Check 'merges 8 harness hooks' ((Get-HarnessHandlerCount $settings) -eq 8)
    $manifest = [IO.File]::ReadAllText((Join-Path $project '.harness\manifest.json'))
    Check 'writes the manifest, without build output' ($manifest -match 'Harness.Tools.csproj' -and $manifest -notmatch '/(bin|obj)/')
    $firstSettings = [IO.File]::ReadAllText($settings)
    Check 'CLAUDE.md imports the harness once' (Test-ClaudeMdImport $project)
    $firstClaudeMd = [IO.File]::ReadAllText((Join-Path $project 'CLAUDE.md'))

    Write-Host 'Re-run is a no-op'
    $r = Invoke-Script $setup @('-Target', $project)
    Check 'exits 0' ($r.Code -eq 0)
    Check 'copies nothing' ($r.Output -match ' 0 copied or updated, 0 conflicts')
    Check 'settings unchanged' ([IO.File]::ReadAllText($settings) -eq $firstSettings)

    Write-Host 'Changing the framework is refused'
    $r = Invoke-Script $setup @('-Target', $project, '-Framework', 'xunit')
    Check 'fails' ($r.Code -ne 0)
    Check 'names the recorded framework' ($r.Output -match 'nunit')

    Write-Host 'Update keeps local changes and reports conflicts'
    $localFile = Join-Path $project '.harness\templates\build\dot.editorconfig'
    Add-Content -LiteralPath $localFile -Value '# local change'
    Add-Content -LiteralPath (Join-Path $harness 'templates\build\dot.editorconfig') -Value '# harness change'
    Add-Content -LiteralPath (Join-Path $harness 'templates\build\global.json') -Value ' '
    $userSettings = Read-Json $settings
    $userSettings | Add-Member -NotePropertyName 'model' -NotePropertyValue 'opus'
    [IO.File]::WriteAllText($settings, ($userSettings | ConvertTo-Json -Depth 20))
    $r = Invoke-Script (Join-Path $harness 'scripts\update.ps1') @('-Target', $project)
    Check "exits 0 $(if ($r.Code -ne 0) { $r.Output })" ($r.Code -eq 0)
    Check 'keeps the local version' ([IO.File]::ReadAllText($localFile) -match 'local change')
    Check 'writes .harness-new' ([IO.File]::ReadAllText($localFile + '.harness-new') -match 'harness change')
    Check 'reports the conflict' ($r.Output -match 'dot\.editorconfig')
    $globalJson = [IO.File]::ReadAllText((Join-Path $project '.harness\templates\build\global.json')).Replace("`r", '')
    Check 'takes unchanged files from the harness' ($globalJson -eq [IO.File]::ReadAllText((Join-Path $harness 'templates\build\global.json')).Replace("`r", ''))
    Check 'keeps user settings' ((Read-Json $settings).model -eq 'opus')
    Check 'still 8 harness hooks' ((Get-HarnessHandlerCount $settings) -eq 8)
    Check 'CLAUDE.md still imports the harness once' (Test-ClaudeMdImport $project)
    Check 'CLAUDE.md unchanged' ([IO.File]::ReadAllText((Join-Path $project 'CLAUDE.md')) -eq $firstClaudeMd)

    Write-Host 'A clone rebuilds from the committed source'
    Remove-Item -Recurse -Force (Join-Path $project '.harness\tools\bin')
    $r = Invoke-Script (Join-Path $project '.harness\setup.ps1') @()
    Check "exits 0 $(if ($r.Code -ne 0) { $r.Output })" ($r.Code -eq 0)
    Check 'rebuilds the tool' (Test-Path (Join-Path $project '.harness\tools\bin\Harness.Tools.dll'))
    Check 'still 8 harness hooks' ((Get-HarnessHandlerCount $settings) -eq 8)

    Write-Host 'update.ps1 from a project needs -Source'
    $r = Invoke-Script (Join-Path $project '.harness\update.ps1') @()
    Check 'fails' ($r.Code -ne 0)
    $r = Invoke-Script (Join-Path $project '.harness\update.ps1') @('-Source', $harness)
    Check "with -Source exits 0 $(if ($r.Code -ne 0) { $r.Output })" ($r.Code -eq 0)
}
finally {
    Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue
}

if ($failures -gt 0) {
    Write-Host "$failures checks failed." -ForegroundColor Red
    exit 1
}
Write-Host 'All checks passed.'
