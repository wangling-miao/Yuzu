# Run from PowerShell 7 on Windows x64 with VS 2022 or 2026 C++ tools.
# Public dependencies stay in the build directory. Only the temporary GitHub-hosted job tests actual installation.
#Requires -Version 7.2
[CmdletBinding()]
param([switch]$SkipUiTests)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$oldPath = $env:Path
$version = ([xml](Get-Content 'Directory.Build.props' -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Unexpected installer version' }
$hosted = $env:GITHUB_ACTIONS -eq 'true' -and $env:YUZU_LAUNCH_TEST -eq 'github-hosted'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:OPENVINO_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$build = Join-Path $root ('build/windows-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$stage = Join-Path $build 'Yuzu'
$test = Join-Path $build 'weights'
$report = Join-Path $root 'artifacts/checks'
New-Item -Type Directory -Force -Path $stage,$test,$report | Out-Null
function Assert-ExitCode {
    if ($LASTEXITCODE -ne 0) { throw "Native tool exited with $LASTEXITCODE" }
}

Write-Host '::group::Verify OpenVINO SDK and public model hashes'
python -m pip download --disable-pip-version-check --no-deps --only-binary=:all: --platform win_amd64 --python-version 3.12 openvino==2026.5.1 -d "$build"
Assert-ExitCode
$wheel = (Get-ChildItem $build -Filter 'openvino-*-win_amd64.whl' | Select-Object -First 1).FullName
if ((Get-FileHash $wheel -Algorithm SHA256).Hash -ne '4820625a8b4e1070738ada559b0007200e6942fd73694102cef897397a1aa969') {
    throw 'Unexpected OpenVINO wheel, refusing to use it'
}
[IO.Compression.ZipFile]::ExtractToDirectory($wheel,"$build/sdk")
$ov = Join-Path $build 'sdk/openvino'
python tools/ort_headers.py "$build/ort-headers"
Assert-ExitCode
python tools/fetch_models.py "$test" --test-pose
Assert-ExitCode
python -m pip install --disable-pip-version-check --require-hashes --only-binary=:all: --no-deps --target "$build/converter" -r tools/amd-models-requirements.txt
Assert-ExitCode
$previousPythonPath=$env:PYTHONPATH
try {
    $env:PYTHONPATH="$build/sdk;$build/converter"
    python tools/amd_models.py "$test"
    Assert-ExitCode
} finally { $env:PYTHONPATH=$previousPythonPath }
python tools/atlas_fixture.py "$test/atlas.glb"
Assert-ExitCode
python tools/make_icon.py build/yuzu.ico
Assert-ExitCode
python tools/make_examples.py "$stage/Characters"
Assert-ExitCode
Write-Host '::endgroup::'

Write-Host '::group::MSVC x64 build and real OpenVINO inference'
$env:Path = "$ov/libs;$oldPath"
$vswhere = "${env:ProgramFiles(x86)}/Microsoft Visual Studio/Installer/vswhere.exe"
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -format json | ConvertFrom-Json
if (!$installation) { throw 'Visual Studio x64 C++ build tools are required' }
$vs = $installation.installationPath
$generator = switch (([version]$installation.installationVersion).Major) {
    17 { 'Visual Studio 17 2022' }
    18 { 'Visual Studio 18 2026' }
    default { throw "Unsupported Visual Studio version $($installation.installationVersion)" }
}
Write-Host "MSVC generator: $generator"
cmake -S native -B "$build/native" -G $generator -A x64 "-DOpenVINO_DIR=$ov/cmake" "-DYUZU_TEST_MODELS=$test" "-DYUZU_ORT_INCLUDE=$build/ort-headers"
Assert-ExitCode
cmake --build "$build/native" --config Release --parallel 2
Assert-ExitCode
ctest --test-dir "$build/native" -C Release -V --output-on-failure
Assert-ExitCode
Copy-Item "$build/native/Testing/Temporary/LastTest.log" "$report/native.txt"
$env:Path = "$build/native/Release;$env:Path"
dotnet run -c Release --project tests/Yuzu.Tests -- "$test" "$stage/Characters" | Tee-Object "$report/managed.txt"
Assert-ExitCode
$env:Path = $oldPath
Write-Host '::endgroup::'

Write-Host '::group::Publish self-contained WPF and stage runtime dependencies'
dotnet publish src/Yuzu -r win-x64 -c Release --self-contained true -p:DebugType=none -p:DebugSymbols=false -o "$stage"
Assert-ExitCode
Copy-Item "$build/native/Release/yuzu_tracker.dll" $stage
$needed = @('openvino.dll','openvino_intel_cpu_plugin.dll','openvino_tensorflow_lite_frontend.dll',
    'openvino_onnx_frontend.dll','openvino_ir_frontend.dll','openvino_intel_npu_plugin.dll',
    'openvino_intel_npu_compiler.dll','openvino_intel_npu_compiler_loader.dll','openvino_intel_npu_vm_runtime.dll',
    'tbb12.dll','tbbbind_2_5.dll','tbbmalloc.dll','tbbmalloc_proxy.dll')
foreach ($dll in $needed) { Copy-Item "$ov/libs/$dll" $stage }
# App-local release CRT from the build toolchain's redistributable directory.
$crt = Get-Item "$vs/VC/Redist/MSVC/*/x64/Microsoft.VC14*.CRT" | Sort-Object FullName -Descending | Select-Object -First 1
if (!$crt) { throw 'Visual C++ x64 release CRT not found' }
Copy-Item "$($crt.FullName)/*.dll" $stage -Force
New-Item -Type Directory -Force -Path "$stage/models","$stage/docs" | Out-Null
Copy-Item "$test/*.tflite" "$stage/models"
Copy-Item "$test/tongue-v1.onnx" "$stage/models"
Copy-Item "$test/amd" "$stage/models/amd" -Recurse
Copy-Item LICENSE,NOTICE,THIRD_PARTY.md $stage
Copy-Item 'docs/*.md','docs/*.txt' "$stage/docs"
# Package the offline guide. Repository screenshots stay on GitHub.
$guide = (Get-Content 'docs/START.md' -Raw -Encoding utf8).Replace('(../','(')
foreach ($doc in 'AVATAR','EXAMPLES','WINDOWS-RUNTIME','TONGUE','BUILD') {
    $guide = $guide.Replace("($doc.md","(docs/$doc.md")
}
$guide | Set-Content -NoNewline -Encoding utf8NoBOM "$stage/README.md"
$source = if ($env:GITHUB_ACTIONS -eq 'true' -and $env:GITHUB_SHA -match '^[0-9a-f]{40}$') { $env:GITHUB_SHA } else { 'local' }
$origin='https://github.com/wangling-miao/Yuzu'
$sourceInfo=@("Yuzu $version","Revision $source")
if ($source -ne 'local') {
    $sourceInfo += "$origin/tree/$source","$origin/archive/$source.zip"
} else { $sourceInfo += $origin }
$sourceInfo += 'AGPL-3.0-only','Build: pwsh -File tools/build.ps1','Runtime notices: THIRD_PARTY.md'
$sourceInfo | Set-Content -Encoding utf8NoBOM "$stage/SOURCE.txt"
python tools/installer.py prepare "$build" "$stage"
Assert-ExitCode
$notice = (Get-Item "$build/sdk/openvino-*.dist-info/licenses" | Select-Object -First 1).FullName
Copy-Item $notice "$stage/docs/OpenVINO" -Recurse
$nuget = (dotnet nuget locals global-packages --list) -replace '^.*?:\s+', ''
python tools/stage_notices.py "$stage" "$nuget"
Assert-ExitCode
if ((Get-FileHash "$stage/docs/CC0-1.0.txt" -Algorithm SHA256).Hash -ne 'a2010f343487d3f7618affe54f789f5487602331c0a8d03f49e9a7c547cf0499') {
    throw 'CC0 1.0 legal text is missing or changed'
}
foreach ($entry in 'Mint','Orbit','1.2.0','CC0','tools/make_examples.py') {
    if (!(Select-String -SimpleMatch $entry -Path "$stage/docs/EXAMPLES.md")) { throw "Missing example attribution $entry" }
}
Write-Host 'PASS CC0 text and both model attributions'
python tools/verify_package.py --models-only "$stage"
Assert-ExitCode
$forbidden = Get-ChildItem $stage -Recurse -File | Where-Object { $_.Extension -in '.pt','.task','.avi','.mp4','.jpg','.vrm' }
if ($forbidden) { throw 'Unexpected weights or private data in package' }
$examples = @(Get-ChildItem $stage -Recurse -File -Filter '*.glb')
if ($examples.Count -ne 2 -or ($examples.Name | Sort-Object) -join ',' -ne 'Mint.glb,Orbit.glb') { throw 'Unexpected avatar in package' }
$manifest = Get-ChildItem $stage -Recurse -File | Sort-Object FullName | ForEach-Object {
    (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetRelativePath($stage,$_.FullName)
}
$manifest | Set-Content -Encoding utf8NoBOM "$stage/SHA256SUMS.txt"
Copy-Item "$stage/SHA256SUMS.txt" "$report/files.txt"
Write-Host '::endgroup::'

$archive = Join-Path $build 'Yuzu-win-x64.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($stage,$archive)
python tools/verify_package.py "$archive"
Assert-ExitCode
$entryFailure = $null
if (!$SkipUiTests) {
    Write-Host '::group::Extract into a fresh Unicode path, launch the real executable and check the UI'
    $unpacked = Join-Path $build '测试 路径'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,$unpacked)
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = Join-Path $unpacked 'Yuzu.exe'
    $info.WorkingDirectory = $unpacked
    $info.UseShellExecute = $false
    # Launch exactly as a user would, on an isolated GitHub-hosted machine
    # only. Never reuse a developer profile or click the camera consent button.
    if ($hosted) {
        $settings = Join-Path $env:LOCALAPPDATA 'YuzuDesktopPet/settings.json'
        if (Test-Path $settings) { throw 'The test runner already has a user profile' }
        $plain = [Diagnostics.Process]::Start($info)
        try {
            $timer = [Diagnostics.Stopwatch]::StartNew()
            do {
                if ($plain.HasExited) { throw "Early exit on first launch: $($plain.ExitCode)" }
                Start-Sleep -Milliseconds 150
                $plain.Refresh()
            } until (($plain.MainWindowTitle -match 'Yuzu\s+·\s+桌宠设置' -and $plain.Responding) -or $timer.Elapsed.TotalSeconds -ge 30)
            if ($plain.MainWindowTitle -notmatch 'Yuzu\s+·\s+桌宠设置' -or !$plain.Responding) {
                throw "No responsive first-run window. Observed: $($plain.MainWindowTitle)"
            }
            if (!$plain.CloseMainWindow() -or !$plain.WaitForExit(15000)) { throw 'Closing the wizard failed' }
            if ($plain.ExitCode -ne 0 -or (Test-Path $settings)) { throw 'Closing before consent saved settings or failed' }
            'PASS Yuzu.exe, no arguments, responsive setup window, closed before consent, no settings, exit code 0' |
                Tee-Object "$report/launch.txt"
        }
        finally {
            if (!$plain.HasExited) { $plain.Kill($true) }
            $plain.Dispose()
        }
    }
    foreach ($argument in @('--self-test',$report,$test)) { $info.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($info)
    if (!$process.WaitForExit(390000)) { $process.Kill($true); throw 'Yuzu UI self-test timed out' }
    foreach ($log in 'smoke.txt','timing.txt','failure.txt','shutdown-error.txt') {
        if (Test-Path "$report/$log") { Get-Content "$report/$log" }
    }
    Write-Host "Yuzu.exe --self-test exit code $($process.ExitCode)"
    if ($process.ExitCode -ne 0 -or !(Test-Path "$report/smoke.txt") -or !(Select-String 'PASS tray quit' "$report/smoke.txt")) {
        $entryFailure="Packaged UI failed, exit code $($process.ExitCode)"
        Write-Warning $entryFailure
        # Run the independent installer checks on the same disposable host.
        # The final gate below blocks all package artifact uploads on failure.
    }
    Write-Host '::endgroup::'
}

Write-Host '::group::Build the Chinese per-user installer from the checked portable payload'
python tools/installer.py generate "$build" "$stage"
Assert-ExitCode
$compiler=Join-Path $build 'nsis-3.13/makensis.exe'
$icon=Join-Path $root 'build/yuzu.ico'
$setup=Join-Path $build "Yuzu-Setup-$version-win-x64.exe"
function New-YuzuSetup([string]$file, [string]$productVersion) {
    & $compiler /V3 /WX /INPUTCHARSET UTF8 "/DWORK=$build" "/DSTAGE=$stage" "/DICON=$icon" "/DOUTPUT=$file" "/DVERSION=$productVersion" "$root/tools/Yuzu.nsi"
    Assert-ExitCode
    if (!(Test-Path $file) -or (Get-Item $file).Length -lt 100MB) { throw 'Incomplete Windows setup' }
}
New-YuzuSetup $setup $version
if ($hosted -and !$SkipUiTests) {
    $older=Join-Path $build 'UpgradeFixture.exe'
    New-YuzuSetup $older '0.2.99'
    & "$root/tools/test-install.ps1" -Setup $setup -Older $older -Stage $stage -Report $report -Version $version
    if (!(Select-String 'PASS installer acceptance complete' -Path "$report/installer.txt")) {
        throw 'Installation tests incomplete'
    }
}
Write-Host '::endgroup::'
if ($entryFailure) { throw $entryFailure }
$digests = foreach ($file in $setup,$archive) {
    Copy-Item $file "$root/artifacts/" -Force
    (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($file)
}
$digests | Set-Content -Encoding utf8NoBOM "$root/artifacts/SHA256SUMS.txt"
Copy-Item "$root/artifacts/SHA256SUMS.txt" "$report/SHA256SUMS.txt"
Write-Host 'Unsigned binaries. Compare these SHA-256 values with the downloaded files.'
$digests | Write-Host
