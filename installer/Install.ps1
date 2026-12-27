# Rlyeh Korean installer. Copyright (c) 2026 kekwkekw. AGPL-3.0-only.
# Windows PowerShell 5.1 and PowerShell 7. No download, game launch or global setting change.
[CmdletBinding()]
param(
    [ValidateSet('VerifyPackage','Plan','Install','Restore')][string]$Mode = 'VerifyPackage',
    [string]$GameRoot,
    [string]$Receipt
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2
$PackageRoot = $PSScriptRoot

function Safe-Path([string]$Root, [string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative) -or
        $Relative.Contains(':') -or ($Relative -split '[\\/]' | Where-Object { $_ -in @('..','.','') })) {
        throw "Unsafe relative path: $Relative"
    }
    $rootPath = [IO.Path]::GetFullPath($Root).TrimEnd('\')
    try { $full = [IO.Path]::GetFullPath([IO.Path]::Combine($rootPath + '\', $Relative)) }
    catch [IO.PathTooLongException] { throw "Cannot prepare path. Use a shorter path: $Root / $Relative. $_" }
    if (!$full.StartsWith($rootPath + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Path escapes root' }
    for ($part = $full; $part; $part = [IO.Path]::GetDirectoryName($part)) {
        # Only reparse points need the provider's link details. Check every
        # ancestor on each call rather than caching old link information.
        try { $attr = [IO.File]::GetAttributes($part) }
        catch [IO.FileNotFoundException] { continue }
        catch [IO.DirectoryNotFoundException] { continue }
        if (!($attr -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $item = Get-Item -LiteralPath $part -Force -ErrorAction Stop
        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
            $item.PSObject.Properties['LinkType'] -and $item.LinkType -in @('SymbolicLink','Junction')) {
            throw "Linked paths are not supported: $part"
        }
    }
    return $full
}
function Retry-IO([scriptblock]$Action) {
    for ($i=0; ; $i++) {
        try { return (& $Action) }
        catch {
            $reason = $_.Exception.GetBaseException()
            if ($reason -isnot [IO.IOException] -or ($reason.HResult -band 65535) -notin @(32,33)) { throw }
            if ($i -ge 5) { throw "File in use. Close the game and retry. $($reason.Message)" }
            Start-Sleep -Milliseconds (50 -shl $i)
        }
    }
}
function Hash([string]$Path) {
    Retry-IO {
        try { $stream = [IO.File]::OpenRead($Path) }
        catch [IO.FileNotFoundException] { return $null }
        catch [IO.DirectoryNotFoundException] { return $null }
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
            finally { $sha.Dispose() }
        } finally { $stream.Dispose() }
    }
}
function Allowed([string]$Path) {
    return $Path -match '^(BepInEx/core/[^/]+|dotnet/[^/]+|BepInEx/plugins/Rlyeh\.Localizer/(Rlyeh\.Localizer(\.Core)?\.dll|glossary/[^/]+|fonts/[^/]+|native/hdTransEngine\.dll|native/hdtrans-data/(dicts\.hdsnap|user/(names\.txt|userdict\.txt|hdtrans\.config\.yaml))|images/catalog\.json|images/files/[a-f0-9]{64}\.png|scenario/reviewed\.json)|winhttp\.dll|doorstop_config\.ini|\.doorstop_version)$'
}
function Temp-Path([string]$Target) {
    return $Target + '.r-' + [guid]::NewGuid().ToString('N').Substring(0,8) + '.tmp'
}
function Clear-Temp([string]$Temp) {
    try { Retry-IO { [IO.File]::Delete($Temp) } }
    catch { Write-Warning "Temporary file retained: $Temp. $_" }
}
function Commit-Temp([string]$Temp,[string]$Target) {
    if ([IO.File]::Exists($Target)) { Retry-IO { [IO.File]::Replace($Temp,$Target,[NullString]::Value) } }
    else { Retry-IO { [IO.File]::Move($Temp,$Target) } }
}
function Atomic-Copy([string]$Source, [string]$Target, [string]$Expected) {
    if ((Hash $Source) -ne $Expected) { throw "Source changed: $Source" }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Target)) | Out-Null
    $temp = Temp-Path $Target
    try {
        Retry-IO { [IO.File]::Copy($Source, $temp) }
        if ((Hash $temp) -ne $Expected) { throw "Copy verification failed: $Target" }
        Commit-Temp $temp $Target
    } finally { Clear-Temp $temp }
}
function Save-Receipt($Value, [string]$Path) {
    $temp = Temp-Path $Path
    try {
        $json = $Value | ConvertTo-Json -Depth 7
        Retry-IO { [IO.File]::WriteAllText($temp, $json, (New-Object Text.UTF8Encoding($false))) }
        Commit-Temp $temp $Path
    } finally { Clear-Temp $temp }
}
function Complete-Receipt($Value,[string]$Path) {
    try { Save-Receipt $Value $Path }
    catch { throw "Files verified, but receipt status NOT finalized. Keep this receipt and retry recovery before installing again: $Path. $_" }
}
function Check-Targets($Entries,[string]$Game,[string]$Backup,[string]$RecordPath,[bool]$Undo) {
    $longest = @{}
    $longest[[IO.Path]::GetDirectoryName($RecordPath)] = $RecordPath
    foreach ($entry in $Entries) {
        $target = Safe-Path $Game $entry.path
        if ($Undo -and (Hash $target) -eq $entry.before) { continue }
        if ([IO.File]::Exists($target)) {
            if ([IO.File]::GetAttributes($target) -band [IO.FileAttributes]::ReadOnly) { throw "Read-only target: $target" }
            try { Retry-IO { [IO.File]::Open($target,'Open','Write','ReadWrite').Dispose() } }
            catch { throw "Cannot write target. Check permissions and close programs using $target. $_" }
        }
        $paths = @($target)
        if (!$Undo -and $entry.before) { $paths += Safe-Path $Backup ('before/' + $entry.path) }
        foreach ($path in $paths) {
            $dir = [IO.Path]::GetDirectoryName($path)
            if (!$longest.ContainsKey($dir) -or $longest[$dir].Length -lt $path.Length) { $longest[$dir]=$path }
        }
    }
    foreach ($dir in $longest.Keys) {
        $probe = Temp-Path $longest[$dir]
        try {
            [IO.Directory]::CreateDirectory($dir) | Out-Null
            [IO.File]::Open($probe,'CreateNew','Write','None').Dispose()
            Retry-IO { [IO.File]::Delete($probe) }
        } catch { throw "Cannot prepare path ($($probe.Length) characters). Check permissions or use a shorter path: $dir. $_" }
    }
}
function Open-OperationLock([string]$Game) {
    $path = Safe-Path $Game 'RlyehPatchBackups/operation.lock'
    try {
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
        return [IO.File]::Open($path,'OpenOrCreate','ReadWrite','None')
    } catch { throw "Cannot lock backup folder. Check write permissions or another installer: $path. $_" }
}
function Find-GameRoots {
    $candidates = New-Object System.Collections.Generic.List[string]
    $seen = @{}
    $add = {
        param([string]$Dir)
        if ([string]::IsNullOrWhiteSpace($Dir)) { return }
        try {
            if (!(Test-Path -LiteralPath $Dir -PathType Container)) { return }
            $full = (Resolve-Path -LiteralPath $Dir).Path.TrimEnd('\')
            if ($seen.ContainsKey($full.ToLowerInvariant())) { return }
            if (Test-Path -LiteralPath ([IO.Path]::Combine($full, 'rlyehshoujotaix_cl.exe')) -PathType Leaf) {
                $seen[$full.ToLowerInvariant()] = $true
                $candidates.Add($full) | Out-Null
            }
        } catch {}
    }
    try {
        if ($env:APPDATA) {
            $dmmCfg = [IO.Path]::Combine($env:APPDATA, 'dmmgameplayer5\dmmgame.cnf')
            if (Test-Path -LiteralPath $dmmCfg -PathType Leaf) {
                $cfg = Get-Content -LiteralPath $dmmCfg -Raw -Encoding UTF8 | ConvertFrom-Json
                foreach ($item in @($cfg.contents)) {
                    if ($item -and $item.PSObject.Properties['detail'] -and $item.detail -and $item.detail.PSObject.Properties['path']) {
                        & $add ([string]$item.detail.path)
                    }
                }
                if ($cfg -and $cfg.PSObject.Properties['defaultInstallDir'] -and $cfg.defaultInstallDir) {
                    & $add ([IO.Path]::Combine([string]$cfg.defaultInstallDir, 'rlyehshoujotaix_cl'))
                }
            }
        }
    } catch {}
    if ($env:USERPROFILE) { & $add ([IO.Path]::Combine($env:USERPROFILE, 'rlyehshoujotaix_cl')) }
    try {
        foreach ($drive in @([IO.DriveInfo]::GetDrives())) {
            try {
                if ($drive.DriveType -ne [IO.DriveType]::Fixed -or !$drive.IsReady) { continue }
                $driveRoot = $drive.RootDirectory.FullName
                foreach ($sub in @('Games','DMMGamePlayer','')) {
                    $base = if ($sub) { [IO.Path]::Combine($driveRoot, $sub) } else { $driveRoot }
                    & $add ([IO.Path]::Combine($base, 'rlyehshoujotaix_cl'))
                }
            } catch {}
        }
    } catch {}
    if ($env:ProgramFiles) { & $add ([IO.Path]::Combine($env:ProgramFiles, 'DMMGamePlayer\Games\rlyehshoujotaix_cl')) }
    if (${env:ProgramFiles(x86)}) { & $add ([IO.Path]::Combine(${env:ProgramFiles(x86)}, 'DMMGamePlayer\Games\rlyehshoujotaix_cl')) }
    return @($candidates.ToArray())
}
function Open-FolderDialog([string]$InitialPath) {
    if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne [Threading.ApartmentState]::STA) { return $null }
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        $owner = New-Object System.Windows.Forms.Form
        $owner.TopMost = $true
        $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
        $dlg.Description = 'Select the game folder containing rlyehshoujotaix_cl.exe'
        $dlg.ShowNewFolderButton = $false
        if ($InitialPath -and (Test-Path -LiteralPath $InitialPath -PathType Container)) { $dlg.SelectedPath = $InitialPath }
        try {
            if ($dlg.ShowDialog($owner) -eq [System.Windows.Forms.DialogResult]::OK) { return $dlg.SelectedPath }
        } finally { $dlg.Dispose(); $owner.Dispose() }
    } catch {}
    return $null
}
function Open-ReceiptDialog([string]$InitialDir) {
    if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne [Threading.ApartmentState]::STA) { return $null }
    try {
        Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
        $owner = New-Object System.Windows.Forms.Form
        $owner.TopMost = $true
        $dlg = New-Object System.Windows.Forms.OpenFileDialog
        $dlg.Title = 'Select backup receipt (manifest.json)'
        $dlg.Filter = 'Backup receipt (manifest.json)|manifest.json|JSON files (*.json)|*.json'
        $dlg.CheckFileExists = $true
        if ($InitialDir -and (Test-Path -LiteralPath $InitialDir -PathType Container)) { $dlg.InitialDirectory = $InitialDir }
        try {
            if ($dlg.ShowDialog($owner) -eq [System.Windows.Forms.DialogResult]::OK) { return $dlg.FileName }
        } finally { $dlg.Dispose(); $owner.Dispose() }
    } catch {}
    return $null
}
function Select-GameRoot {
    $found = @(Find-GameRoots)
    for ($i = 0; $i -lt $found.Count; $i++) { Write-Host ("  [{0}] {1}" -f ($i + 1), $found[$i]) }
    while ($true) {
        $answer = Read-Host 'Game folder, number (Enter for first), B to browse, Q to cancel'
        if ($null -eq $answer -or $answer -ieq 'Q') { throw 'Selection cancelled' }
        $answer = $answer.Trim().Trim('"').Trim("'")
        if (!$answer -and $found.Count) { return $found[0] }
        if ($answer -match '^\d{1,6}$' -and [int]$answer -ge 1 -and [int]$answer -le $found.Count) { return $found[[int]$answer-1] }
        if ($answer -ieq 'B' -or !$answer) {
            $answer = Open-FolderDialog ''
            if (!$answer) { Write-Warning 'Picker unavailable or cancelled. Paste the folder path or type Q.'; continue }
        }
        try {
            if ([IO.File]::Exists([IO.Path]::Combine($answer, 'rlyehshoujotaix_cl.exe'))) { return $answer }
        } catch {}
        Write-Warning 'Choose the folder containing rlyehshoujotaix_cl.exe.'
    }
}
function Check-Schema($Value,[string]$Path) {
    if ($Value.schema -gt 1) { throw "Newer installer required for schema $($Value.schema): $Path" }
    if ($Value.schema -ne 1) { throw "Unsupported schema: $Path" }
}
function Active-Receipts([string]$Game) {
    $root = Safe-Path $Game 'RlyehPatchBackups'
    if (![IO.Directory]::Exists($root)) { return }
    foreach ($dir in (Get-ChildItem -LiteralPath $root -Force -Directory | Sort-Object Name -Descending)) {
        $mp = Safe-Path $root ($dir.Name + '/manifest.json')
        if (!(Test-Path -LiteralPath $mp -PathType Leaf)) { continue }
        $rec = Get-Content -LiteralPath $mp -Raw -Encoding UTF8 | ConvertFrom-Json
        Check-Schema $rec $mp
        if ($rec.status -eq 'restored') { continue }
        if ($rec.status -notin @('installed','installing') -or $rec.gameRoot -ne $Game -or
            $dir.Name -notmatch '^\d{8}-\d{6}(?:\d{3})?-[a-f0-9]{8}$') { throw "Check recovery record: $mp" }
        [pscustomobject]@{ id=$dir.Name; path=$mp; package=$rec.package; status=$rec.status; count=@($rec.files).Count }
    }
}
function Select-RestoreReceipt([string]$Game) {
    $backupRoot = Safe-Path $Game 'RlyehPatchBackups'
    $list = @(Active-Receipts $Game)
    if ($list.Count -gt 0) {
        Write-Host 'Available backup receipts (newest first):'
        for ($i = 0; $i -lt $list.Count; $i++) {
            $r = $list[$i]
            Write-Host ("  [{0}] {1}  (package {2}, {3} files, status: {4})" -f ($i + 1), $r.id, $r.package, $r.count, $r.status)
        }
        $answer = ([string](Read-Host 'Press Enter for [1], enter a number, type B to browse for manifest.json, or paste a path')).Trim().Trim('"')
        $chosen = $null
        if ([string]::IsNullOrWhiteSpace($answer)) { $chosen = $list[0].path }
        elseif ($answer -match '^\d+$') {
            $idx = [int]$answer - 1
            if ($idx -lt 0 -or $idx -ge $list.Count) { throw "Invalid selection: $answer" }
            $chosen = $list[$idx].path
        } elseif ($answer -ieq 'B') {
            $chosen = Open-ReceiptDialog $backupRoot
            if (!$chosen) { throw 'Receipt selection cancelled' }
        } else { $chosen = $answer }
        $confirm = ([string](Read-Host ("Restore using {0}? Type Y to continue" -f $chosen))).Trim()
        if ($confirm -ine 'Y') { throw 'Restore cancelled by user' }
        return $chosen
    }
    Write-Host "No backup receipts found under: $backupRoot"
    $answer = ([string](Read-Host 'Press Enter or B to browse for manifest.json, or paste its path')).Trim().Trim('"')
    if ([string]::IsNullOrWhiteSpace($answer) -or $answer -ieq 'B') {
        $picked = Open-ReceiptDialog $backupRoot
        if (!$picked) { throw 'Restore requires -Receipt <manifest.json>' }
        return $picked
    }
    return $answer
}
function Verify-Package {
    $manifest = Get-Content -LiteralPath ([IO.Path]::Combine($PackageRoot, 'package.json')) -Raw -Encoding UTF8 | ConvertFrom-Json
    Check-Schema $manifest 'package.json'
    $seen = @{}
    $marked = $false
    foreach ($file in $manifest.files) {
        if ($seen.ContainsKey($file.path)) { throw "Duplicate package path: $($file.path)" }
        $seen[$file.path] = $true
        $path = Safe-Path $PackageRoot $file.path
        if (!$marked -and (Get-Item -LiteralPath $path -Stream Zone.Identifier -ErrorAction SilentlyContinue)) {
            Write-Warning 'Internet mark detected. Verify the ZIP and publisher, then use ZIP Properties > Unblock and extract again if needed.'
            $marked = $true
        }
        if ((Hash $path) -ne $file.sha256) { throw "Package checksum mismatch: $($file.path)" }
        if ((Get-Item -LiteralPath $path).Length -ne $file.size) { throw "Package size mismatch: $($file.path)" }
        if ($file.path.StartsWith('payload/') -and !(Allowed $file.path.Substring(8))) { throw "Unexpected payload path: $($file.path)" }
    }
    foreach ($file in Get-ChildItem -LiteralPath ([IO.Path]::Combine($PackageRoot, 'payload')) -File -Recurse -Force) {
        $relative = $file.FullName.Substring($PackageRoot.Length + 1).Replace('\','/')
        if (!$seen.ContainsKey($relative) -and $file.Name -in @('Thumbs.db','desktop.ini','.DS_Store')) {
            Write-Warning "Ignoring OS metadata: $relative"
            continue
        }
        if (!$seen.ContainsKey($relative)) { throw "Unlisted payload file: $relative" }
    }
    Write-Host "Package verified: $($manifest.version), $(@($manifest.files).Count) files"
    return $manifest
}

$interactive = !$GameRoot -and !$Receipt
if ($GameRoot) { $GameRoot = $GameRoot.Trim().Trim('"').Trim("'") }
if ($Mode -eq 'VerifyPackage') { $null = Verify-Package; return }

if ($Mode -eq 'Restore') {
    if (!$Receipt) {
        if (!$GameRoot) { $GameRoot = Select-GameRoot }
        $GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path.TrimEnd('\')
        if (!(Test-Path -LiteralPath (Safe-Path $GameRoot 'rlyehshoujotaix_cl.exe') -PathType Leaf)) { throw 'Wrong game folder' }
        $Receipt = Select-RestoreReceipt $GameRoot
    }
    $Receipt = (Resolve-Path -LiteralPath $Receipt).Path
    $record = Get-Content -LiteralPath $Receipt -Raw -Encoding UTF8 | ConvertFrom-Json
    Check-Schema $record $Receipt
    if (!$GameRoot) { $GameRoot = $record.gameRoot }
}
if (!$GameRoot) { $GameRoot = Select-GameRoot }
$GameRoot = (Resolve-Path -LiteralPath $GameRoot).Path.TrimEnd('\')
if (!(Test-Path -LiteralPath (Safe-Path $GameRoot 'rlyehshoujotaix_cl.exe') -PathType Leaf)) { throw 'Wrong game folder' }
$pkgFull = [IO.Path]::GetFullPath($PackageRoot).TrimEnd('\')
if ($Mode -ne 'Restore' -and ($pkgFull.Equals($GameRoot, [StringComparison]::OrdinalIgnoreCase) -or $pkgFull.StartsWith($GameRoot + '\', [StringComparison]::OrdinalIgnoreCase))) {
    throw "Installer package is inside the game folder ($GameRoot). Extract the ZIP into a new folder outside the game folder (for example C:\rlyeh-ko) and run INSTALL.cmd from there."
}
if ($Mode -ne 'Restore') {
    if ($GameRoot.StartsWith($pkgFull + '\payload\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Move the game outside the payload folder.' }
    $manifest = Verify-Package
}
while ($Mode -ne 'Plan' -and (Get-Process -Name 'rlyehshoujotaix_cl' -ErrorAction SilentlyContinue)) {
    if (!$interactive -or (Read-Host 'Close the game first. Type Y to retry') -ine 'Y') { throw 'Close the game first' }
}

if ($Mode -eq 'Restore') {
    if ($GameRoot -ne $record.gameRoot) { throw 'Receipt belongs to a different game folder' }
    $backup = Split-Path $Receipt -Parent
    $backupRoot = Safe-Path $GameRoot 'RlyehPatchBackups'
    if (!$Receipt.StartsWith($backupRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Receipt must stay in its original backup folder' }
    $lock = Open-OperationLock $GameRoot
    try {
        $active = @(Active-Receipts $GameRoot)
        if (!$active.Count) { throw 'No active recovery receipt' }
        if ($Receipt -ne $active[0].path) { throw "Restore newest receipt first: $($active[0].path)" }
        $record = Get-Content -LiteralPath $Receipt -Raw -Encoding UTF8 | ConvertFrom-Json
        Check-Schema $record $Receipt
        if ($GameRoot -ne $record.gameRoot -or !@($record.files).Count) { throw 'Invalid receipt' }
        $seen = @{}
        foreach ($entry in $record.files) {
            if (!(Allowed $entry.path) -or $seen.ContainsKey($entry.path)) { throw 'Invalid recovery path or incompatible layout. Use the matching or newer installer.' }
            if ($entry.after -notmatch '^[a-f0-9]{64}$' -or ($null -ne $entry.before -and $entry.before -notmatch '^[a-f0-9]{64}$')) { throw 'Invalid receipt hashes' }
            $seen[$entry.path] = $true
            $current = Hash (Safe-Path $GameRoot $entry.path)
            if ($current -ne $entry.before -and $current -ne $entry.after) { throw "File changed since installation; preserve it before recovery: $($entry.path)" }
            if ($entry.before -and (Hash (Safe-Path $backup ('before/' + $entry.path))) -ne $entry.before) { throw "Invalid backup: $($entry.path)" }
        }
        Check-Targets $record.files $GameRoot $backup $Receipt $true
        foreach ($entry in $record.files) {
            $target = Safe-Path $GameRoot $entry.path
            $current = Hash $target
            if ($current -eq $entry.before) { continue }
            if ($current -ne $entry.after) { throw "File changed during recovery: $($entry.path)" }
            if ($entry.before) { Atomic-Copy (Safe-Path $backup ('before/' + $entry.path)) $target $entry.before }
            else { Retry-IO { [IO.File]::Delete($target) } }
            if ((Hash $target) -ne $entry.before) { throw "Restore verification failed: $target" }
        }
        $record.status = 'restored'
        Complete-Receipt $record $Receipt
        Write-Host 'Restored original files. Generated cache, config, interop and logs are retained.'
    } finally { $lock.Dispose() }
    return
}

# Do not combine this plugin with legacy translators or unknown patchers.
if (Test-Path -LiteralPath (Safe-Path $GameRoot 'BepInEx/core/XUnity.Common.dll')) {
    Write-Warning 'Legacy XUnity.Common.dll found in core. Check old translator files; none will be removed.'
}
foreach ($folder in @('BepInEx/plugins','BepInEx/patchers')) {
    $path = Safe-Path $GameRoot $folder
    if (Test-Path -LiteralPath $path) {
        foreach ($dll in Get-ChildItem -LiteralPath $path -Filter '*.dll' -Recurse -File -Force) {
            $relative = $dll.FullName.Substring($GameRoot.Length + 1).Replace('\','/')
            if ($relative -notin @('BepInEx/plugins/Rlyeh.Localizer/Rlyeh.Localizer.dll','BepInEx/plugins/Rlyeh.Localizer/Rlyeh.Localizer.Core.dll','BepInEx/plugins/Rlyeh.Localizer/native/hdTransEngine.dll')) {
                throw "Other plugin found. Back up/remove the old patch before installing: $relative"
            }
        }
    }
}
try {
    $config = Safe-Path $GameRoot 'BepInEx/config/local.rlyeh.korean.cfg'
    if (Test-Path -LiteralPath $config) {
        $content = Get-Content -LiteralPath $config -Raw -Encoding UTF8
        if ($content -match '(?m)^[ \t]*Dictionary[ \t]*=[ \t]*[^ \t\r\n]') {
            Write-Warning 'Existing Dictionary override is preserved. Clear its value to use the bundled dictionary.'
        }
    }
 } catch { Write-Warning "Optional Dictionary setting unavailable. Config preserved. $_" }
$files = @($manifest.files | Where-Object {$_.path.StartsWith('payload/')} | ForEach-Object {
    $relative = $_.path.Substring(8)
    [pscustomobject]@{path=$relative;before=(Hash (Safe-Path $GameRoot $relative));after=$_.sha256}
})
$changed = @($files | Where-Object {$_.before -ne $_.after})
foreach ($entry in $changed) {
    if ($entry.before -and $entry.path -like '*/native/hdtrans-data/user/*') {
        Write-Warning "Existing dictionary input differs. Install will back up and replace $($entry.path)"
    }
}
Write-Host "Plan: $($files.Count) managed files; $($changed.Count) will change."
if ($Mode -eq 'Plan' -or !$changed.Count) { return }
$backupRoot = Safe-Path $GameRoot 'RlyehPatchBackups'
$lock = Open-OperationLock $GameRoot
try {
    $active = @(Active-Receipts $GameRoot)
    if ($active.Count -and $active[0].status -eq 'installing') { throw "Resolve incomplete installation first: $($active[0].path)" }
    # Recheck after acquiring the lock; another installer must not invalidate our plan.
    foreach ($entry in $files) { if ((Hash (Safe-Path $GameRoot $entry.path)) -ne $entry.before) { throw 'Game files changed during planning' } }
    $id = (Get-Date -Format 'yyyyMMdd-HHmmssfff') + '-' + [guid]::NewGuid().ToString('N').Substring(0,8)
    $backup = Safe-Path $backupRoot $id
    if ($active.Count -and $id.Substring(0,18) -le ($active[0].id -split '-[a-f0-9]{8}$')[0]) { throw 'Check system clock and retry; backup order uncertain.' }
    $Receipt = Safe-Path $backup 'manifest.json'
    Check-Targets $changed $GameRoot $backup $Receipt $false
    foreach ($entry in $changed) {
        if ($entry.before) { Atomic-Copy (Safe-Path $GameRoot $entry.path) (Safe-Path $backup ('before/' + $entry.path)) $entry.before }
    }
    $record = [pscustomobject]@{schema=1;package=$manifest.version;gameRoot=$GameRoot;status='installing';files=$changed}
    Save-Receipt $record $Receipt
    Write-Host "Recovery receipt: $Receipt"
    foreach ($entry in $changed) {
        $target = Safe-Path $GameRoot $entry.path
        if ((Hash $target) -ne $entry.before) { throw "File changed during installation: $($entry.path)" }
        Atomic-Copy (Safe-Path $PackageRoot ('payload/' + $entry.path)) $target $entry.after
    }
    foreach ($entry in $files) { if ((Hash (Safe-Path $GameRoot $entry.path)) -ne $entry.after) { throw 'Installed hash mismatch' } }
    $record.status = 'installed'
    Complete-Receipt $record $Receipt
    Write-Host 'Installed. Start the game with your normal DMM launcher.'
} finally { $lock.Dispose() }
