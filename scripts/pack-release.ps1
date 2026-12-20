#requires -Version 5.1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem
[AppContext]::SetSwitch('Switch.System.IO.Compression.ZipFile.UseBackslash', $false)
# Process.CloseMainWindow skips hidden windows. Also support the smoke test's
# hidden WinForms window, checking the owning PID before sending WM_CLOSE.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class GalToolWindow {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, uint msg, IntPtr w, IntPtr l);
    public static bool Close(int id) {
        IntPtr hwnd = IntPtr.Zero;
        while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, null, "GalTool")) != IntPtr.Zero) {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == id) return PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }
        return false;
    }
}
'@
$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root 'release'
$name = 'GalTool-v0.2.0-win-x64'
$out = Join-Path $release $name
$zip = "$out.zip"
$data = Join-Path $out 'data'

function Stop-GalTool {
    foreach ($p in Get-Process -Name GalTool.Desktop -ErrorAction SilentlyContinue) {
        if ($p.HasExited) { continue }
        if (!$p.CloseMainWindow()) {
            for ($i = 0; $i -lt 25 -and !$p.HasExited; $i++) {
                if ([GalToolWindow]::Close($p.Id)) { break }
                Start-Sleep -Milliseconds 200
            }
        }
        if (!$p.WaitForExit(15000)) { throw "Close GalTool.Desktop (PID $($p.Id)) before packaging." }
    }
    # Desktop closes the worker's stdin on shutdown. Allow any orphan to exit too.
    foreach ($p in Get-Process -Name GalTool.UnpackWorker -ErrorAction SilentlyContinue) {
        if (!$p.WaitForExit(5000)) {
            Stop-Process -InputObject $p
            $p.WaitForExit()
        }
    }
}

function Remove-ReleaseTree([string]$path) {
    if ($path -notin @($out, $data)) { throw "Unexpected cleanup target: $path" }
    if (!(Test-Path -LiteralPath $path)) { return }
    $resolved = (Resolve-Path -LiteralPath $path).ProviderPath
    if ($resolved -ne $path -or !( $resolved.StartsWith("$release\", [StringComparison]::OrdinalIgnoreCase))) {
        throw "Unsafe cleanup path: $resolved"
    }
    foreach ($item in @($release, $out, $path)) {
        if ((Get-Item -Force -LiteralPath $item).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing to clean a linked directory: $item"
        }
    }
    for ($i = 0; $i -lt 20; $i++) {
        try {
            Remove-Item -LiteralPath $resolved -Recurse -Force
            return
        } catch {
            if (!(Test-Path -LiteralPath $resolved)) { return }
            if ($i -eq 19) { throw }
            Start-Sleep -Milliseconds 500
        }
    }
}

function Copy-Notices {
    $notices = New-Item -ItemType Directory -Path "$out\licenses" -Force
    foreach ($pkg in 'react','react-dom','lucide-react','tailwindcss','vite') {
        $file = if ($pkg -eq 'vite') { 'LICENSE.md' } else { 'LICENSE' }
        Copy-Item -LiteralPath "src\frontend\node_modules\$pkg\$file" -Destination "$notices\$pkg-$file.txt"
    }
    $assets = Get-Content -Raw 'src\GalTool.Desktop\obj\project.assets.json' | ConvertFrom-Json
    $folders = $assets.packageFolders.PSObject.Properties.Name
    $web = $assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'Microsoft.Web.WebView2/*' }
    $runtime = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
        Where-Object { $_.name -eq 'Microsoft.NETCore.App.Runtime.win-x64' } | Select-Object -First 1
    $core = $runtime.name + '/' + $runtime.version.TrimStart('[').Split(',')[0]
    foreach ($pkg in $web, $core) {
        $dir = $folders | ForEach-Object { Join-Path $_ $pkg } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$dir) { throw "Missing NuGet notices for $pkg" }
        Get-ChildItem -LiteralPath $dir -File | Where-Object Name -Match '^(LICENSE|NOTICE|THIRD-PARTY-NOTICES)\.txt$' |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination "$notices\$($pkg.Split('/')[0])-$($_.Name)" }
    }
}

function Export-RustSources {
    # Distribute the corresponding source alongside the portable ZIP. Only use
    # the locked crate archives, never arbitrary files from the developer cache.
    $engine = Join-Path $root 'src\GalTool.Xp3Engine'
    $json = cargo metadata --manifest-path "$engine\Cargo.toml" --format-version 1 --offline --locked --filter-platform x86_64-pc-windows-msvc
    if ($LASTEXITCODE) { throw 'Cannot resolve the locked Rust dependencies.' }
    $packages = ($json | ConvertFrom-Json).packages
    $lock = Get-Content -LiteralPath "$engine\Cargo.lock" -Raw
    $sourceZip = "$release\$name-rust-source.zip"
    if (Test-Path -LiteralPath "$sourceZip.tmp") { Remove-Item -LiteralPath "$sourceZip.tmp" -Force }
    $bundle = [IO.Compression.ZipFile]::Open("$sourceZip.tmp", 'Create')
    try {
        foreach ($file in 'Cargo.toml','Cargo.lock','src/lib.rs') {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($bundle, "$engine\$file", "GalTool.Xp3Engine/$file")
        }
        foreach ($file in 'README.md','LICENSE','THIRD-PARTY-LICENSES.md','scripts/pack-release.ps1') {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($bundle, "$root\$file", $file)
        }
        foreach ($pkg in $packages) {
            if (!$pkg.source) { continue }
            $dir = (Get-Item -LiteralPath $pkg.manifest_path).Directory
            $registry = $dir.Parent
            $crate = "$($pkg.name)-$($pkg.version).crate"
            $path = Join-Path $registry.Parent.Parent.FullName "cache\$($registry.Name)\$crate"
            $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
            if (!$lock.Contains('checksum = "' + $digest + '"')) { throw "Unverified source: $crate" }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($bundle, $path, "crates/$crate", 'NoCompression')
            if ($pkg.name -eq 'unicorn-engine-sys') {
                foreach ($notice in 'COPYING','COPYING.LGPL2','COPYING_GLIB','AUTHORS.TXT') {
                    Copy-Item -LiteralPath "$dir\$notice" -Destination "$out\licenses\Unicorn-$notice"
                }
            }
        }
    } finally { $bundle.Dispose() }
    Move-Item -LiteralPath "$sourceZip.tmp" -Destination $sourceZip -Force
    Write-Host "Rust source: $sourceZip"
}

function Test-Portable {
    $client = New-Object Net.WebClient
    $client.Proxy = $null
    $app = Start-Process -FilePath "$out\GalTool.Desktop.exe" -WorkingDirectory $out -WindowStyle Hidden -PassThru
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(60)
        do {
            if ($app.HasExited) { throw "Desktop exited with code $($app.ExitCode)" }
            $listener = Get-NetTCPConnection -State Listen -LocalAddress 127.0.0.1 -OwningProcess $app.Id -ErrorAction SilentlyContinue |
                Select-Object -First 1
            if ($listener) { break }
            Start-Sleep -Milliseconds 300
        } while ([DateTime]::UtcNow -lt $deadline)
        if (!$listener) { throw 'Timed out waiting for the portable loopback server.' }
        $url = "http://127.0.0.1:$($listener.LocalPort)/api"
        $health = $client.DownloadString("$url/health") | ConvertFrom-Json
        if ($health.ok -isnot [bool] -or !$health.ok -or $health.version -ne '0.2.0' -or $health.mode -ne 'normal') {
            throw 'Unexpected health response.'
        }
        Write-Host "$url/health OK version=$($health.version)"
        if ($client.DownloadString("$url/games") -notmatch '^\s*\[\s*\]\s*$') { throw 'Library is not empty.' }
        Write-Host "$url/games []"
        $status = $client.DownloadString("$url/unpack/status") | ConvertFrom-Json
        foreach ($flag in 'ready','garbroReady','freeMoteReady') {
            if ($status.$flag -isnot [bool] -or !$status.$flag) { throw "Unpacker check failed: $flag" }
        }
        if ([int]$status.arcFormatCount -le 600) { throw 'Too few archive formats.' }
        if ($status.formatsDatPath -ne "$out\tools\garbro\GameData\Formats.dat") { throw 'Unexpected format database.' }
        Write-Host "$url/unpack/status ready=true garbroReady=true freeMoteReady=true arcFormatCount=$($status.arcFormatCount)"
    } finally {
        $client.Dispose()
        try { Stop-GalTool } finally {
            if (!$app.HasExited) { $app.Kill(); $app.WaitForExit(); Stop-GalTool }
            $app.Dispose()
            Remove-ReleaseTree $data
        }
    }
}

Push-Location $root
try {
    Stop-GalTool
    if ($env:GALTOOL_DEV_URL) { throw 'Unset GALTOOL_DEV_URL before packaging.' }
    [void][IO.Directory]::CreateDirectory($release)
    if ((Get-Item -LiteralPath $release).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked release directory.' }
    if (Test-Path -LiteralPath $data) { throw "Back up and move the existing portable library first: $data" }
    Remove-ReleaseTree $out

    Write-Host '[1/6] Rust'
    Push-Location 'src\GalTool.Xp3Engine'
    $oldFlags = $env:CARGO_ENCODED_RUSTFLAGS
    try {
        # Keep absolute compiler paths and developer profile names out of the DLL.
        $flags = @("--remap-path-prefix=$HOME=/home", "--remap-path-prefix=$root=/src", '-Cstrip=symbols')
        if ($oldFlags) { $flags = @($oldFlags) + $flags }
        $env:CARGO_ENCODED_RUSTFLAGS = $flags -join [char]31
        cargo build --release
        if ($LASTEXITCODE) { throw 'Cargo build failed.' }
    } finally { $env:CARGO_ENCODED_RUSTFLAGS = $oldFlags; Pop-Location }

    Write-Host '[2/6] Frontend'
    Push-Location 'src\frontend'
    try {
        npm.cmd run build
        if ($LASTEXITCODE) { throw 'Frontend build failed.' }
    } finally { Pop-Location }

    Write-Host '[3/6] Worker'
    dotnet build src\GalTool.UnpackWorker\GalTool.UnpackWorker.csproj -c Release
    if ($LASTEXITCODE) { throw 'Worker build failed.' }
    Write-Host '[4/6] Self-contained desktop'
    dotnet publish src\GalTool.Desktop\GalTool.Desktop.csproj -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $out
    if ($LASTEXITCODE) { throw 'Desktop publish failed.' }

    Remove-ReleaseTree $data
    # GARbro can accumulate locally imported name lists during normal use.
    Get-ChildItem -LiteralPath $out -File -Force -Recurse | Where-Object {
        $_.Extension -eq '.pdb' -or ($_.Extension -eq '.xml' -and (Test-Path -LiteralPath ($_.FullName -replace '\.xml$', '.dll'))) -or
        ($_.DirectoryName -eq "$out\tools\garbro\GameData" -and $_.Name -like 'HxNames*.lst')
    } | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
    foreach ($doc in 'README.md','LICENSE','THIRD-PARTY-LICENSES.md') {
        Copy-Item -LiteralPath $doc -Destination $out
    }
    Copy-Notices
    Export-RustSources
    $launcher = '@echo off','cd /d "%~dp0"','start "" "%~dp0GalTool.Desktop.exe"'
    [IO.File]::WriteAllLines("$out\Start-GalTool.bat", $launcher, [Text.Encoding]::ASCII)
    $required = @(
        'GalTool.Desktop.exe','wwwroot\index.html','galtool_xp3.dll','coreclr.dll','WebView2Loader.dll',
        'tools\garbro\GalTool.UnpackWorker.exe','tools\garbro\GalTool.UnpackWorker.exe.config',
        'tools\garbro\GameRes.dll','tools\garbro\GameData\Formats.dat','tools\freemote\PsbDecompile.exe',
        'tools\freemote\FreeMote.LICENSE.txt','tools\unity\classdata.tpk','Start-GalTool.bat'
    )
    foreach ($file in $required) {
        if (!(Test-Path -LiteralPath "$out\$file" -PathType Leaf) -or !(Get-Item -LiteralPath "$out\$file").Length) {
            throw "Missing or empty release file: $file"
        }
    }
    Write-Host '[5/6] Testing portable build'
    Test-Portable
    if (Get-Process -Name GalTool.Desktop,GalTool.UnpackWorker -ErrorAction SilentlyContinue) { throw 'GalTool is still running.' }
    $items = Get-ChildItem -LiteralPath $out -Force -Recurse
    foreach ($item in $items) {
        if ($item.Name -match '^(data|\.env)$|\.(pdb|log|db(-wal|-shm)?|sqlite|zip|7z|user)$') {
            throw "Unexpected release content: $($item.Name)"
        }
    }
    $files = @($items | Where-Object { !$_.PSIsContainer })
    Write-Host '[6/6] Creating ZIP'
    $tempZip = "$zip.tmp"
    if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($out, $tempZip, [IO.Compression.CompressionLevel]::Optimal, $true, [Text.Encoding]::UTF8)
    $archive = [IO.Compression.ZipFile]::OpenRead($tempZip)
    try {
        $entries = @($archive.Entries | Where-Object { $_.Name })
        if ($entries.Count -ne $files.Count) { throw 'ZIP file count mismatch.' }
        foreach ($entry in $entries) {
            if (!$entry.FullName.Replace('\','/').StartsWith("$name/")) { throw 'Unexpected ZIP root.' }
        }
    } finally { $archive.Dispose() }
    Move-Item -LiteralPath $tempZip -Destination $zip -Force
    Write-Host ('Folder: {0:N2} MB, {1} files' -f (($files | Measure-Object Length -Sum).Sum / 1MB), $files.Count)
    Write-Host ('ZIP: {0:N2} MB - {1}' -f ((Get-Item -LiteralPath $zip).Length / 1MB), $zip)
} finally { Pop-Location }
