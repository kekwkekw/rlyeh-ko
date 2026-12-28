# Standalone PowerShell 5.1/7 regression checks for installer/Install.ps1.
# Exercises Find-GameRoots, Safe-Path (junction vs OneDrive), package-in-game-root refusal,
# and minimal VerifyPackage/Plan/Install/Restore in special-character paths.
param(
    [string]$InstallScript = (Join-Path (Split-Path $PSScriptRoot -Parent) 'installer\Install.ps1')
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

if ($env:GITHUB_ACTIONS -eq 'true') {
    $scripts = git ls-files '*.ps1'
    if ($LASTEXITCODE -ne 0 -or !$scripts) { throw 'Failed to list PowerShell scripts' }
    foreach ($path in $scripts) {
        $tokens = $null
        $errors = $null
        $null = [Management.Automation.Language.Parser]::ParseFile((Resolve-Path -LiteralPath $path).Path,[ref]$tokens,[ref]$errors)
        if ($errors.Count) { throw "$path $errors" }
    }
}

$InstallScript = (Resolve-Path -LiteralPath $InstallScript).Path
$scriptText = Get-Content -LiteralPath $InstallScript -Raw -Encoding UTF8
$shell = (Get-Process -Id $PID).Path
$passed = 0

function Assert([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw "FAIL: $Message" }
    $script:passed++
    Write-Host "PASS: $Message"
}

function Sha256([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

# 1. Static regression guards on Install.ps1
Assert ($scriptText -notmatch '\bJoin-Path\b') 'Install.ps1 avoids PS 5.1 Join-Path drive-lookup pitfalls'
Assert ($scriptText -match '\.r-.*Substring\(0,\s*8\)') 'Atomic-Copy uses short temp suffix for MAX_PATH headroom'

# Extract Safe-Path and Find-GameRoots definitions via AST for direct unit testing.
$tokens = $null; $parseErrors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseInput($scriptText, [ref]$tokens, [ref]$parseErrors)
Assert ($parseErrors.Count -eq 0) 'Install.ps1 parses with zero syntax errors'
foreach ($fnName in @('Safe-Path', 'Find-GameRoots')) {
    $fnAst = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $fnName }, $false)
    Assert ($null -ne $fnAst) "Loaded function $fnName from Install.ps1"
    Invoke-Expression $fnAst.Extent.Text
}

$work = [IO.Path]::Combine([IO.Path]::GetTempPath(), 'rlyeh-inst-unit-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
[IO.Directory]::CreateDirectory($work) | Out-Null
try {
    # 2. Find-GameRoots with missing drive Z:\ in dmmgame.cnf + real game fixture
    $fakeAppData = [IO.Path]::Combine($work, 'appdata')
    $dmmDir = [IO.Path]::Combine($fakeAppData, 'dmmgameplayer5')
    $fakeGame = [IO.Path]::Combine($work, 'discovered_game')
    [IO.Directory]::CreateDirectory($dmmDir) | Out-Null
    [IO.Directory]::CreateDirectory($fakeGame) | Out-Null
    [IO.File]::WriteAllText([IO.Path]::Combine($fakeGame, 'rlyehshoujotaix_cl.exe'), 'fixture')
    $dmmJson = @{
        defaultInstallDir = 'Z:\MissingDriveDefault'
        contents = @(
            @{ productId = 'missing'; detail = @{ path = 'Z:\MissingDrive\rlyehshoujotaix_cl' } },
            @{ productId = 'rlyehshoujotaix_cl'; detail = @{ path = $fakeGame } }
        )
    } | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText([IO.Path]::Combine($dmmDir, 'dmmgame.cnf'), $dmmJson, (New-Object Text.UTF8Encoding($false)))

    $oldAppData = $env:APPDATA
    $oldUserProfile = $env:USERPROFILE
    try {
        $env:APPDATA = $fakeAppData
        $env:USERPROFILE = 'Z:\MissingProfileDrive'
        $found = @(Find-GameRoots)
    } finally {
        $env:APPDATA = $oldAppData
        $env:USERPROFILE = $oldUserProfile
    }
    Assert ($found -contains $fakeGame) 'Find-GameRoots ignores missing drives (Z:) and finds valid DMM game folder'

    # 3. Safe-Path blocks real Junctions, allows normal paths and OneDrive cloud-filter ancestor
    $realDir = [IO.Path]::Combine($work, 'real_target')
    $juncDir = [IO.Path]::Combine($work, 'junc_root')
    [IO.Directory]::CreateDirectory($realDir) | Out-Null
    New-Item -ItemType Junction -Path $juncDir -Target $realDir | Out-Null
    try {
        $threw = $false
        try {
            $null = Safe-Path $work 'junc_root/file.txt'
        } catch {
            $threw = $_.Exception.Message -match 'Linked paths are not supported'
        }
        Assert $threw 'Safe-Path rejects real directory junction inside root'
    } finally {
        [IO.Directory]::Delete($juncDir)
    }

    $oneDrive = if ($env:USERPROFILE) { [IO.Path]::Combine($env:USERPROFILE, 'OneDrive') } else { $null }
    if ($oneDrive -and (Test-Path -LiteralPath $oneDrive -PathType Container)) {
        $odItem = Get-Item -LiteralPath $oneDrive -Force
        if (($odItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -and !$odItem.LinkType) {
            $resolved = Safe-Path $oneDrive 'rlyeh-test/package.json'
            Assert ($resolved.EndsWith('\rlyeh-test\package.json')) 'Safe-Path allows OneDrive cloud-filter ReparsePoint ancestor'
        }
    }

    # Helper: build minimal valid package at $PkgDir
    function Build-MinimalPackage([string]$PkgDir) {
        $pay = [IO.Path]::Combine($PkgDir, 'payload')
        [IO.Directory]::CreateDirectory($pay) | Out-Null
        Copy-Item -LiteralPath $InstallScript -Destination ([IO.Path]::Combine($PkgDir, 'Install.ps1')) -Force
        $cfg = [IO.Path]::Combine($pay, 'doorstop_config.ini')
        [IO.File]::WriteAllText($cfg, "[General]`r`nenabled = true`r`n", (New-Object Text.UTF8Encoding($false)))
        $manifest = @{
            schema = 1
            version = '0.3.4-test'
            files = @(
                @{ path = 'payload/doorstop_config.ini'; size = (Get-Item -LiteralPath $cfg).Length; sha256 = (Sha256 $cfg) }
            )
        } | ConvertTo-Json -Depth 5
        [IO.File]::WriteAllText([IO.Path]::Combine($PkgDir, 'package.json'), $manifest, (New-Object Text.UTF8Encoding($false)))
    }

    function Run-Installer([string]$PkgDir, [string[]]$ArgsList) {
        $fullArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', ([IO.Path]::Combine($PkgDir, 'Install.ps1'))) + $ArgsList
        $oldPref = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            $out = & $shell @fullArgs 2>&1
            $code = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $oldPref
        }
        return [pscustomobject]@{ Code = $code; Output = ($out | Out-String) }
    }

    # 4. Refuse package extracted directly inside or under game folder
    $inGame = [IO.Path]::Combine($work, 'in_game_root')
    Build-MinimalPackage $inGame
    [IO.File]::WriteAllText([IO.Path]::Combine($inGame, 'rlyehshoujotaix_cl.exe'), 'fixture')
    $resDirect = Run-Installer $inGame @('-Mode', 'Install', '-GameRoot', $inGame)
    Assert ($resDirect.Code -ne 0 -and $resDirect.Output -match 'Installer package is inside the game folder') 'Install refuses package extracted directly inside game folder'

    $subGame = [IO.Path]::Combine($work, 'sub_game_root')
    $subPkg = [IO.Path]::Combine($subGame, 'Rlyeh-Korean-sub')
    [IO.Directory]::CreateDirectory($subGame) | Out-Null
    [IO.File]::WriteAllText([IO.Path]::Combine($subGame, 'rlyehshoujotaix_cl.exe'), 'fixture')
    Build-MinimalPackage $subPkg
    $resSub = Run-Installer $subPkg @('-Mode', 'Plan', '-GameRoot', $subGame)
    Assert ($resSub.Code -ne 0 -and $resSub.Output -match 'Installer package is inside the game folder') 'Plan refuses package extracted in a subfolder of game folder'

    # 5. End-to-end minimal VerifyPackage -> Install -> No-op Reinstall -> Restore with Korean, spaces, brackets, and &
    $korean = -join ([char[]](0xD14C, 0xC2A4, 0xD2B8))
    $pkgSpecial = [IO.Path]::Combine($work, "$korean [1] & pkg")
    $gameSpecial = [IO.Path]::Combine($work, "$korean [2] & game")
    Build-MinimalPackage $pkgSpecial
    [IO.Directory]::CreateDirectory($gameSpecial) | Out-Null
    [IO.File]::WriteAllText([IO.Path]::Combine($gameSpecial, 'rlyehshoujotaix_cl.exe'), 'fixture')

    $rVerify = Run-Installer $pkgSpecial @('-Mode', 'VerifyPackage')
    Assert ($rVerify.Code -eq 0 -and $rVerify.Output -match 'Package verified: 0\.3\.4-test, 1 files') 'VerifyPackage succeeds in Korean/space/bracket/& path'

    $rInstall = Run-Installer $pkgSpecial @('-Mode', 'Install', '-GameRoot', $gameSpecial)
    Assert ($rInstall.Code -eq 0 -and $rInstall.Output -match 'Installed\.') 'Install succeeds in Korean/space/bracket/& path'
    $receipt = [regex]::Match($rInstall.Output, '(?m)^Recovery receipt: ([^\r\n]+)').Groups[1].Value
    Assert (![string]::IsNullOrWhiteSpace($receipt) -and (Test-Path -LiteralPath $receipt -PathType Leaf)) 'Install records valid recovery receipt'

    $rAgain = Run-Installer $pkgSpecial @('-Mode', 'Install', '-GameRoot', $gameSpecial)
    Assert ($rAgain.Code -eq 0 -and $rAgain.Output -match '0 will change') 'Identical reinstall is a no-op'

    $rRestore = Run-Installer $pkgSpecial @('-Mode', 'Restore', '-GameRoot', $gameSpecial, '-Receipt', $receipt)
    Assert ($rRestore.Code -eq 0 -and !(Test-Path -LiteralPath ([IO.Path]::Combine($gameSpecial, 'doorstop_config.ini')))) 'Restore removes newly installed managed file cleanly'

    # Two installs touching different files: hashes alone cannot enforce LIFO.
    function Fixture([string]$Mode,[string]$Record='') {
        $params = @{ Mode=$Mode; GameRoot=$gameSpecial }
        if ($Record) { $params.Receipt=$Record }
        & ([IO.Path]::Combine($pkgSpecial,'Install.ps1')) @params
    }
    function Expect-Error([scriptblock]$Action,[string]$Pattern) {
        $message = ''
        try { & $Action } catch { $message = $_.Exception.Message }
        Assert ($message -match $Pattern) "Expected refusal $Pattern ($message)"
    }
    $payload = "$pkgSpecial\payload"
    [IO.File]::WriteAllText("$payload\desktop.ini",'os metadata')
    Fixture VerifyPackage
    $dll = "$gameSpecial\BepInEx\plugins\other.dll"
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dll)) | Out-Null
    [IO.File]::WriteAllText($dll,'fixture')
    [IO.File]::SetAttributes($dll,[IO.FileAttributes]::Hidden)
    $secondDll = "$gameSpecial\BepInEx\plugins\more.dll"
    [IO.File]::WriteAllText($secondDll,'fixture')
    & "$pkgSpecial\Install.ps1" -Mode Plan -GameRoot $gameSpecial -WarningVariable warnings
    $messages = $warnings -join ' '
    Assert ($messages.Contains('more.dll') -and $messages.Contains('other.dll')) "Plan lists both conflicts ($messages)"
    Expect-Error { Fixture Install } 'Other plugin'
    [IO.File]::Delete($secondDll)
    [IO.File]::Delete($dll)
    $cfg = "$gameSpecial\doorstop_config.ini"
    [IO.File]::WriteAllText($cfg,'before')
    [IO.File]::SetAttributes($cfg,[IO.FileAttributes]::ReadOnly)
    try { Expect-Error { Fixture Install } 'Read-only target' }
    finally { [IO.File]::SetAttributes($cfg,[IO.FileAttributes]::Normal) }
    $backups = "$gameSpecial\RlyehPatchBackups"
    $abandoned = "$backups\.stage-0123456789abcdefabcd"
    [IO.Directory]::CreateDirectory($abandoned) | Out-Null
    [IO.File]::WriteAllText("$abandoned\manifest.json",'{')
    Fixture Install
    function Latest-Record {
        return (Get-ChildItem -LiteralPath "$gameSpecial\RlyehPatchBackups" -Recurse -Filter manifest.json | Sort-Object FullName -Descending | Select-Object -First 1).FullName
    }
    $first = Latest-Record
    $json = "$pkgSpecial\package.json"
    [IO.File]::Move("$payload\doorstop_config.ini","$payload\winhttp.dll")
    [IO.File]::WriteAllText($json,[IO.File]::ReadAllText($json).Replace('doorstop_config.ini','winhttp.dll'))
    Fixture Install
    $second = Latest-Record
    Assert ($first -ne $second) 'Separate backup per install'
    Expect-Error { Fixture Restore $first } 'newest receipt first'
    $saved = [IO.File]::ReadAllText($second)
    [IO.File]::Move($second,"$second.saved")
    Expect-Error { Fixture Restore $first } 'Missing recovery record'
    Expect-Error { Fixture Install } 'Missing recovery record'
    [IO.File]::Move("$second.saved",$second)
    [IO.File]::WriteAllText($second,$saved.Replace('"installed"','"installing"'))
    Expect-Error { Fixture Install } 'RESTORE.cmd'
    [IO.File]::WriteAllText($second,'{')
    Expect-Error { Fixture Install } 'Unreadable recovery record'
    [IO.File]::WriteAllText($second,$saved.Replace('"installed"','"unknown"'))
    Expect-Error { Fixture Install } 'Unknown recovery status'
    [IO.File]::WriteAllText($second,$saved)
    $other = "$work\moved"
    Copy-Item -LiteralPath $gameSpecial -Destination $other -Recurse -Force
    $tool = "$pkgSpecial\Install.ps1"
    Expect-Error { & $tool -Mode Install -GameRoot $other } 'different game folder'
    Expect-Error { & $tool -Mode Relink -GameRoot $other -PreviousRoot $other } 'PreviousRoot'
    $movedCfg = "$other\doorstop_config.ini"
    $original = [IO.File]::ReadAllBytes($movedCfg)
    [IO.File]::WriteAllText($movedCfg,'modified')
    Expect-Error { & $tool -Mode Relink -GameRoot $other -PreviousRoot $gameSpecial } 'Moved files differ'
    [IO.File]::WriteAllBytes($movedCfg,$original)
    & $tool -Mode Relink -GameRoot $other -PreviousRoot $gameSpecial
    & $tool -Mode Restore -Receipt $second.Replace($gameSpecial,$other)
    & $tool -Mode Restore -Receipt $first.Replace($gameSpecial,$other)
    Assert ([IO.File]::ReadAllText($movedCfg) -eq 'before') 'Restore after confirmed relocation'
    $backupIni = "$payload\winhttp.dll"
    $contents = [IO.File]::ReadAllBytes($backupIni)
    [IO.File]::Delete($backupIni)
    Expect-Error { Fixture VerifyPackage } 'Missing package file'
    [IO.File]::WriteAllText($backupIni,'bad')
    Expect-Error { Fixture VerifyPackage } 'checksum mismatch'
    [IO.File]::WriteAllBytes($backupIni,$contents)
    [IO.File]::WriteAllText($second,'{"schema":2}')
    Expect-Error { Fixture Restore $first } 'Newer installer required'
    [IO.File]::WriteAllText($second,$saved)
    Fixture Restore $second
    Fixture Restore $first
    Assert (![IO.File]::Exists("$gameSpecial\winhttp.dll") -and [IO.File]::ReadAllText($cfg) -eq 'before') 'Strict reverse recovery'

    Fixture Install
    $last = Latest-Record
    $future = "$backups\20990101-010101-01234567"
    [IO.Directory]::Move([IO.Path]::GetDirectoryName($last),$future)
    [IO.File]::WriteAllText("$gameSpecial\winhttp.dll",'changed')
    Fixture Install
    $top = (Get-ChildItem -LiteralPath $backups -Directory -Filter '20990101-010101001-*' | Get-ChildItem -Filter manifest.json).FullName
    Assert ($top.Contains('20990101-010101001-')) 'Clock rollback and old second precision'
    Expect-Error { Fixture Restore "$future\manifest.json" } 'newest receipt first'
    Fixture Restore $top
    Assert ([IO.File]::ReadAllText("$gameSpecial\winhttp.dll") -eq 'changed') 'Newest rollback restores edited state'
    Write-Host "ALL $passed INSTALLER UNIT CHECKS PASSED ($($PSVersionTable.PSVersion))"
} finally {
    if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
