param(
    [string]$DotnetPath = "",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$Root = $PSScriptRoot
$PublishRoot = Join-Path $Root "publish"
$WorkerStage = Join-Path $PublishRoot "_worker"
$PatchStage = Join-Path $PublishRoot "_patch"
$AppStage = Join-Path $PublishRoot "app"
$FullZipPath = Join-Path $PublishRoot "WinBuds-win-x64.zip"
$FullShaPath = Join-Path $PublishRoot "WinBuds-win-x64.zip.sha256"
$PatchZipPath = Join-Path $PublishRoot "WinBuds-app.zip"
$PatchShaPath = Join-Path $PublishRoot "WinBuds-app.zip.sha256"
$SetupExe = Join-Path $PublishRoot "WinBudsSetup.exe"
$RuntimeId = "net10.0-wasdk2.3.1"

if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        $DotnetPath = $cmd.Source
    } elseif (Test-Path "C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe") {
        $DotnetPath = "C:\Users\Admin\AppData\Local\Microsoft\dotnet\dotnet.exe"
    } else {
        throw "dotnet executable not found. Install .NET 10 SDK or pass -DotnetPath."
    }
}

Write-Host "==> Cleaning previous publish output..." -ForegroundColor Cyan
Get-Process -Name "WinBuds*" -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($PublishRoot, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300
foreach ($dir in @($WorkerStage, $PatchStage, $AppStage)) {
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
}
if (Test-Path $SetupExe) { Remove-Item -Force $SetupExe }
New-Item -ItemType Directory -Force -Path $PublishRoot | Out-Null

Write-Host "==> Running WinBuds test suite..." -ForegroundColor Cyan
& $DotnetPath test (Join-Path $Root "tests\WinBuds.Tests\WinBuds.Tests.csproj") -p:Platform=x64 -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

Write-Host "==> Publishing WinBuds.Worker (self-contained win-x64)..." -ForegroundColor Cyan
& $DotnetPath publish (Join-Path $Root "src\WinBuds.Worker\WinBuds.Worker.csproj") -p:Platform=x64 -c $Configuration -o $WorkerStage
if ($LASTEXITCODE -ne 0) { throw "WinBuds.Worker publish failed." }

Write-Host "==> Publishing WinBuds.UI (self-contained win-x64)..." -ForegroundColor Cyan
& $DotnetPath publish (Join-Path $Root "src\WinBuds.UI\WinBuds.UI.csproj") -p:Platform=x64 -c $Configuration -o $AppStage
if ($LASTEXITCODE -ne 0) { throw "WinBuds.UI publish failed." }

Write-Host "==> Merging Worker & UI into unified release folder..." -ForegroundColor Cyan
Copy-Item -Path (Join-Path $WorkerStage "*") -Destination $AppStage -Recurse -Force
$RuntimeId | Out-File -FilePath (Join-Path $AppStage ".runtime-id") -Encoding ascii -NoNewline

Write-Host "==> Creating full archive $FullZipPath..." -ForegroundColor Cyan
if (Test-Path $FullZipPath) { Remove-Item -Force $FullZipPath }
Compress-Archive -Path (Join-Path $AppStage "*") -DestinationPath $FullZipPath -CompressionLevel Optimal
$fullHash = (Get-FileHash -Path $FullZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$fullHash  WinBuds-win-x64.zip" | Out-File -FilePath $FullShaPath -Encoding ascii

Write-Host "==> Creating lightweight delta patch $PatchZipPath..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $PatchStage | Out-Null
Get-ChildItem -Path $AppStage -File | Where-Object {
    $_.Name -like "WinBuds*" -or $_.Name -in @("app.ico", "tray.ico", ".runtime-id")
} | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $PatchStage $_.Name) -Force
}
$assetsSrc = Join-Path $AppStage "Assets"
if (Test-Path $assetsSrc) {
    Copy-Item -Path $assetsSrc -Destination (Join-Path $PatchStage "Assets") -Recurse -Force
}

if (Test-Path $PatchZipPath) { Remove-Item -Force $PatchZipPath }
Compress-Archive -Path (Join-Path $PatchStage "*") -DestinationPath $PatchZipPath -CompressionLevel Optimal
$patchHash = (Get-FileHash -Path $PatchZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$patchHash  WinBuds-app.zip" | Out-File -FilePath $PatchShaPath -Encoding ascii

foreach ($dir in @($WorkerStage, $PatchStage)) {
    if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
}

Write-Host "==> Running WinBuds.Worker smoke test..." -ForegroundColor Cyan
$WorkerOutExe = Join-Path $AppStage "WinBuds.Worker.exe"
$smokeProc = Start-Process -FilePath $WorkerOutExe -ArgumentList "--smoke-test" -PassThru -Wait -NoNewWindow
if ($smokeProc.ExitCode -ne 0) { throw "WinBuds.Worker.exe --smoke-test failed with exit code $($smokeProc.ExitCode)." }

$cargoExe = $null
$cargoCmd = Get-Command cargo -ErrorAction SilentlyContinue
if ($cargoCmd) {
    $cargoExe = $cargoCmd.Source
} elseif (Test-Path "$env:USERPROFILE\.cargo\bin\cargo.exe") {
    $cargoExe = "$env:USERPROFILE\.cargo\bin\cargo.exe"
}

if ($cargoExe) {
    Write-Host "==> Building pure Rust Dark Mica installer (installer-rs)..." -ForegroundColor Cyan
    $CargoManifest = Join-Path $Root "installer-rs\Cargo.toml"
    & $cargoExe test --manifest-path $CargoManifest
    if ($LASTEXITCODE -ne 0) { throw "installer-rs cargo test failed." }

    & $cargoExe build --release --manifest-path $CargoManifest
    if ($LASTEXITCODE -ne 0) { throw "installer-rs cargo build failed." }

    Copy-Item -Path (Join-Path $Root "installer-rs\target\release\WinBudsSetup.exe") -Destination $SetupExe -Force

    Write-Host "==> Running WinBudsSetup.exe delta package smoke tests..." -ForegroundColor Cyan
    $emptyTarget = Join-Path ([System.IO.Path]::GetTempPath()) ("winbuds-smoke-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $emptyTarget | Out-Null
    try {
        $verifyDeltaFail = Start-Process -FilePath $SetupExe -ArgumentList "--verify-package `"$PatchZipPath`" --install-dir `"$emptyTarget`"" -PassThru -Wait -NoNewWindow
        if ($verifyDeltaFail.ExitCode -ne 2) { throw "WinBudsSetup.exe delta-into-empty check expected exit 2, got $($verifyDeltaFail.ExitCode)." }

        New-Item -ItemType File -Path (Join-Path $emptyTarget "coreclr.dll") | Out-Null
        $verifyDeltaOk = Start-Process -FilePath $SetupExe -ArgumentList "--verify-package `"$PatchZipPath`" --install-dir `"$emptyTarget`"" -PassThru -Wait -NoNewWindow
        if ($verifyDeltaOk.ExitCode -ne 0) { throw "WinBudsSetup.exe delta-with-coreclr check expected exit 0, got $($verifyDeltaOk.ExitCode)." }
    }
    finally {
        Remove-Item -Recurse -Force $emptyTarget -ErrorAction SilentlyContinue
    }
}
else {
    Write-Warning "cargo not found locally — skipped WinBudsSetup.exe compile. Push to GitHub to build the <4 MB Rust WinBudsSetup.exe via GitHub Actions."
}

Write-Host ""
Write-Host "Build complete! Ready artifacts in .\publish\:" -ForegroundColor Green
if (Test-Path $SetupExe) {
    $setupSizeMb = [Math]::Round((Get-Item $SetupExe).Length / 1MB, 2)
    Write-Host "  - WinBudsSetup.exe ($setupSizeMb MB — Rust Mica + WebView2)"
}
Write-Host "  - WinBuds-win-x64.zip"
Write-Host "  - WinBuds-app.zip (delta patch)"
Write-Host "  - app\ (portable / merged binaries)"
