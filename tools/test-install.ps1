#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Older,
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$Report,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:YUZU_LAUNCH_TEST -ne 'github-hosted' -or
        $env:GITHUB_REPOSITORY_ID -ne '1498957608' -or $env:GITHUB_REPOSITORY_OWNER -ne 'wangling-miao') {
    throw 'Installer acceptance runs only in the disposable GitHub-hosted Windows job.'
}
$root = Join-Path $env:LOCALAPPDATA 'Programs\YuzuDesktopPet'
$profileDir = Join-Path $env:LOCALAPPDATA 'YuzuDesktopPet'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'Yuzu 桌宠.lnk'
$arp = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\YuzuDesktopPet-3DECE8C9-7BA0-4974-B100-48A5322D7984'
$exe = Join-Path $root 'Yuzu.exe'
$uninstaller = Join-Path $root 'Uninstall.exe'
$settings = Join-Path $profileDir 'settings.json'
$log = Join-Path $Report 'installer.txt'
$fixture = Join-Path $env:RUNNER_TEMP ("Yuzu 角色 " + [guid]::NewGuid().ToString('N'))
$external = Join-Path $fixture '自选角色.glb'
$foreign = Join-Path $root 'Characters\留给用户.glb'
$cache = Join-Path $profileDir 'models\keep.txt'
$sibling = Join-Path (Split-Path $root) ('AnotherApp-' + [guid]::NewGuid().ToString('N'))
$unrelated = Join-Path $sibling 'keep.txt'
function Confirm-Test($ok, [string]$what) {
    if (!$ok) { throw "FAIL $what" }
    "PASS $what" | Tee-Object -FilePath $log -Append | Write-Host
}
function Wait-Test([scriptblock]$test, [string]$description, [int]$seconds=40) {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do {
        $value = & $test
        if ($value) { return $value }
        Start-Sleep -Milliseconds 150
    } while ($clock.Elapsed.TotalSeconds -lt $seconds)
    throw "Timeout: $description"
}
function Start-Program([string]$path, [string[]]$paramsList=@()) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $path
    $start.WorkingDirectory = Split-Path $path
    $start.UseShellExecute = $false
    foreach ($arg in $paramsList) { $start.ArgumentList.Add($arg) }
    return [Diagnostics.Process]::Start($start)
}
function Assert-Exit($process, [string]$description, [bool]$shouldPass=$true) {
    if (!$process.WaitForExit(142000)) { throw "Timeout: $description" }
    Confirm-Test (($process.ExitCode -eq 0) -eq $shouldPass) "$description / exit code $($process.ExitCode)"
    $process.Dispose()
}
function Get-Snapshot {
    $list=@()
    foreach ($path in 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
                       'HKCU:\Software\Microsoft\Windows\CurrentVersion\RunOnce') {
        if (Test-Path $path) {
            $key=Get-Item $path
            foreach ($name in $key.GetValueNames()) {
                if ("$name $($key.GetValue($name))" -match 'Yuzu') { $list+="$path $name $($key.GetValue($name))" }
            }
        }
    }
    $list+=@(Get-ChildItem ([Environment]::GetFolderPath('Startup')) -Filter '*Yuzu*' | ForEach-Object Name)
    return ($list -join '|')
}
foreach ($path in $root,$link,$arp,$settings,$fixture,$sibling,$cache) {
    if (Test-Path -LiteralPath $path) { throw 'Test needs an empty runner profile' }
}
$autoBefore=Get-Snapshot
function Confirm-Install([string]$expected) {
    $marker=Get-Content -LiteralPath (Join-Path $root 'installation.ini')
    Confirm-Test ($marker -contains 'Id=YuzuDesktopPet-3DECE8C9-7BA0-4974-B100-48A5322D7984' -and
        $marker -contains "Version=$expected") 'ownership marker and version on disk'
    $key=Get-ItemProperty $arp
    Confirm-Test ($key.DisplayName -eq 'Yuzu 桌宠' -and $key.DisplayVersion -eq $expected -and
        $key.InstallLocation -eq $root -and $key.UninstallString -eq ('"'+$uninstaller+'"') -and
        $key.QuietUninstallString -eq ('"'+$uninstaller+'" /S')) "per-user uninstall registration $expected"
    $machinePath=$arp -replace '^HKCU:', 'HKLM:'
    Confirm-Test (!(Test-Path -LiteralPath $machinePath)) 'no machine-level uninstall key'
    $autoAfter=Get-Snapshot
    Confirm-Test ($autoBefore -eq $autoAfter) 'unchanged Yuzu startup entries'
    $found=@(Get-ChildItem ([Environment]::GetFolderPath('Programs')) -Filter 'Yuzu*.lnk' -File | ForEach-Object Name)
    "Start menu expected=$link, found=$($found -join ' | ')" | Tee-Object -FilePath $log -Append | Write-Host
    Confirm-Test (Test-Path -LiteralPath $link -PathType Leaf) 'current user Start menu shortcut exists'
    $target=[InstallerWindow]::LinkTarget($link)
    "Shortcut target=$target, expected=$exe" | Tee-Object -FilePath $log -Append | Write-Host
    Confirm-Test ($target -eq $exe) 'Start menu points to installed EXE'
    $total=0
    Get-ChildItem $Stage -Recurse -File | ForEach-Object {
        $relative=[IO.Path]::GetRelativePath($Stage,$_.FullName)
        $target=Join-Path $root $relative
        if ((Get-FileHash $_.FullName).Hash -ne (Get-FileHash $target).Hash) { throw "Installed file mismatch: $relative" }
        $total++
    }
    Confirm-Test ($total -gt 300 -and (Test-Path $uninstaller)) "$total installed files identical to portable package including licenses"
}
function Confirm-Uninstalled {
    Wait-Test { !(Test-Path $arp) -and !(Test-Path $uninstaller) -and !(Test-Path $exe) -and !(Test-Path $link) } 'uninstall registry, EXEs and shortcut' | Out-Null
    Confirm-Test ((Get-Snapshot) -eq $autoBefore) 'uninstalled, no registered startup entry'
}
function Close-Wizard($process, [string]$description) {
    Wait-Test {
        $process.Refresh()
        if ($process.HasExited) { throw "Yuzu exited early with $($process.ExitCode)" }
        $process.MainWindowTitle -match 'Yuzu\s+·\s+桌宠设置' -and $process.Responding
    } 'installed application wizard' | Out-Null
    Confirm-Test ($process.MainModule.FileName -eq $exe -and !(Test-Path $settings)) "$description, responsive first-run wizard before consent"
    # NSIS or Explorer may be the parent. Keep a live OS handle before
    # requesting close. Get-Process alone need not retain an exit code.
    $handle=$process.SafeHandle
    if ($handle.IsInvalid -or $handle.IsClosed) { throw 'No process handle for application exit check' }
    if (!$process.CloseMainWindow()) { throw 'Cannot close installed application' }
    $exitCode=[InstallerWindow]::WaitForExit($handle)
    Confirm-Test ($exitCode -eq 0) "close installed application / exit code $exitCode"
    $process.Dispose()
    Confirm-Test (!(Test-Path $settings)) 'no completed settings without consent'
}

# Render only the known NSIS window. Never read the desktop or any other app.
Add-Type -Path (Join-Path $PSScriptRoot 'InstallerWindow.cs')
Add-Type -AssemblyName System.Drawing
function Test-Dialog([uint32]$ownerId,[string]$caption,[string]$page,[string]$name) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $nextLog=2
    do {
        $handle=[InstallerWindow]::Find($ownerId,$caption,$page)
        if ($handle -ne [IntPtr]::Zero) { break }
        $seconds=[int]$timer.Elapsed.TotalSeconds
        if ($seconds -ge $nextLog) {
            $dialogs=[InstallerWindow]::Report($ownerId,$caption)
            $count=@(Get-ChildItem -LiteralPath $root -Recurse -Force -File -ErrorAction SilentlyContinue).Count
            $status="Waiting for $name after $seconds s, files=$count, EXE=$(Test-Path $exe), registration=$(Test-Path $arp)"
            "$status`n$dialogs" | Tee-Object -FilePath $log -Append | Write-Host
            if ($ownerId -ne 0 -and !(Get-Process -Id $ownerId -ErrorAction SilentlyContinue)) {
                throw "Installer exited before $page"
            }
            if ($seconds -ge 125) { throw "Timeout: installer page $page" }
            $nextLog+=10
        }
        Start-Sleep -Milliseconds 180
    } while ($true)
    Start-Sleep -Milliseconds 650
    $rect=[InstallerWindow]::Bounds($handle)
    $bitmap=[Drawing.Bitmap]::new(($rect.Right-$rect.Left),($rect.Bottom-$rect.Top),[Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g=[Drawing.Graphics]::FromImage($bitmap)
    $dc=$g.GetHdc()
    try {
        if (![InstallerWindow]::PrintWindow($handle,$dc,0)) { throw "Could not render $page" }
    } finally {
        $g.ReleaseHdc($dc)
        $g.Dispose()
    }
    $bitmap.Save((Join-Path $Report "$name.png"),[Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    $visible=[InstallerWindow]::VisibleText($handle)
    Add-Content -Path (Join-Path $Report 'installer-pages.txt') -Value "$name`n$visible"
    Confirm-Test ($visible.Contains($page)) "ordinary UI $name / $page"
    [InstallerWindow]::Next($handle)
}

# First run via the ordinary Chinese UI, including the final Open Yuzu action.
$install=Start-Program $Setup
Test-Dialog $install.Id '安装 Yuzu 桌宠' '安装到你的 Windows 账户' 'install-start'
Test-Dialog $install.Id '安装 Yuzu 桌宠' '安装完成' 'install-finish'
Assert-Exit $install 'interactive per-user installation'
Confirm-Install $Version
$app=Wait-Test { Get-Process -Name Yuzu -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | Select-Object -First 1 } 'launch from installer'
Close-Wizard $app 'installer finish action'
$shell=[Diagnostics.ProcessStartInfo]::new()
$shell.FileName=$link
$shell.UseShellExecute=$true
[void][Diagnostics.Process]::Start($shell)
$app=Wait-Test { Get-Process -Name Yuzu -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | Select-Object -First 1 } 'launch from Start menu link'
Close-Wizard $app 'ordinary Start menu shortcut'
$app=Start-Program $exe
Wait-Test { $app.Refresh(); $app.MainWindowTitle -match 'Yuzu\s+·\s+桌宠设置' } 'second launch from installed EXE' | Out-Null
Assert-Exit (Start-Program $Setup @('/S')) 'running application blocks overwriting live files' $false
Close-Wizard $app 'direct installed EXE, no arguments'
$remove=Start-Program $uninstaller
# NSIS starts a temporary uninstaller copy to unlock the original executable.
Test-Dialog 0 '卸载 Yuzu 桌宠' '将移除应用' 'uninstall-start'
Test-Dialog 0 '卸载 Yuzu 桌宠' '卸载完成' 'uninstall-finish'
Assert-Exit $remove 'uninstall launcher'
Confirm-Uninstalled
Wait-Test { !(Test-Path $root) } 'empty program folder removed' | Out-Null
Confirm-Test (!(Test-Path $settings)) 'fresh uninstall left no installed directory or completed profile'

# Use the same installer script and full payload under
# a lower, never-published test version. Replace one owned file to prove upgrade.
Assert-Exit (Start-Program $Older @('/S')) 'install private test baseline silently'
Confirm-Install '0.2.99'
New-Item -Type Directory -Path $fixture,$sibling,(Split-Path $cache) -Force | Out-Null
Copy-Item (Join-Path $root 'Characters\Orbit.glb') $external
Copy-Item (Join-Path $root 'Characters\Mint.glb') $foreign
Set-Content $cache 'test model cache'
Set-Content $unrelated 'another application'
@{
    Version=1; Complete=$true; CameraId='synthetic-ci'; StartTracking=$false; AvatarPath=$external
    Mirror=$false; PreviewMirror=$true; Size=1.25; Topmost=$false; Mode=1
    Zero=@{ ClosedL=0.67; ClosedR=0.63; ElbowsCalibrated=$false }
} | ConvertTo-Json | Set-Content -Path $settings -Encoding utf8NoBOM
$kept=@{}
foreach ($path in $settings,$external,$foreign,$cache,$unrelated) { $kept[$path]=(Get-FileHash $path).Hash }
function Confirm-UserFiles([string]$operation) {
    foreach ($path in $kept.Keys) {
        if (!(Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path).Hash -ne $kept[$path]) {
            throw "A user or unrelated file changed during $operation"
        }
    }
    Confirm-Test $true "$operation preserved settings, external GLB, extra character, cache, sibling app"
}
Set-Content (Join-Path $root 'README.md') 'previous test version'
Assert-Exit (Start-Program $Setup @('/S')) "in-place upgrade 0.2.99 to $Version"
Confirm-Install $Version
Confirm-UserFiles 'upgrade'
$checker=Start-Program $exe @('--check-avatar',$external)
Wait-Test {
    $checker.Refresh()
    if ($checker.HasExited) { throw "Comparison exited early with $($checker.ExitCode)" }
    $checker.MainWindowTitle -match 'Yuzu\s+·\s+检查角色' -and $checker.Responding
} 'offline character check from installed EXE' | Out-Null
if (!$checker.CloseMainWindow()) { throw 'Cannot close the character comparison' }
Assert-Exit $checker 'installed EXE --check-avatar with external GLB under Unicode path'
Confirm-UserFiles 'offline comparison'
Assert-Exit (Start-Program $Older @('/S')) 'downgrade refused' $false
Assert-Exit (Start-Program $Setup @('/S')) 'same-version repair'
Confirm-UserFiles 'repair'
Assert-Exit (Start-Program $uninstaller @('/S')) 'silent uninstall launcher'
Confirm-Uninstalled
Confirm-UserFiles 'uninstall'
$remaining=@(Get-ChildItem $root -File -Recurse -Force)
Confirm-Test ($remaining.Count -eq 1 -and $remaining[0].FullName -eq $foreign) 'only the extra user GLB remains in program directory'
Assert-Exit (Start-Program $Setup @('/S')) 'nonempty unowned directory rejected' $false
Confirm-UserFiles 'collision refusal'
Confirm-Test (!(Test-Path $arp) -and !(Test-Path $link) -and !(Test-Path $exe)) 'no registration left after collision test'
'PASS installer acceptance complete' | Tee-Object -FilePath $log -Append | Write-Host
