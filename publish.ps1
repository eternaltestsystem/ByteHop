# Builds a release of ByteHop into the folder "releases":
# - Windows (x64, x86, ARM64) and Linux (x64, ARM64) as Velopack packages, one folder per target: the
#   installer (Setup.exe) or the AppImage, plus the packages the installed copies update themselves from.
#   On Windows the Setup.exe is a wizard (installer\windows\ByteHop.iss) around Velopack's own one: language,
#   folder, then "Launch ByteHop" and "Shortcut on the desktop". Its Inno Setup compiler comes from NuGet.
# - For Linux also ByteHop-<target>.tar.gz in releases\files: the AppImage with install.sh and uninstall.sh.
# - Linux on 32-bit ARM as one file without updates, because Velopack does not support it.
# - Android as one APK for all four processor types. Its name ByteHop.apk must stay: the app looks for a
#   file of that name in the newest release on GitHub when it updates itself.
# - For testing, every Windows and Linux target also as one file without installer, as Debug and as
#   Release, in releases\test\Debug and releases\test\Release. They start from anywhere and do not update.
# Needs the Velopack tool once:
#   dotnet tool install -g vpk --version 1.2.161
# Run it from the solution folder, with the version of the release:
#   powershell -ExecutionPolicy Bypass -File .\publish.ps1 1.2.0
# Only some targets, for example:
#   powershell -ExecutionPolicy Bypass -File .\publish.ps1 1.2.0 win-x64 android
# Also upload the Velopack packages to the GitHub release v1.2.0 (a token with "contents: write" in GITHUB_TOKEN):
#   powershell -ExecutionPolicy Bypass -File .\publish.ps1 1.2.0 -Upload
# Not possible with .NET 10: Windows on 32-bit ARM and Linux on 32-bit x86.

param(
    [Parameter(Mandatory = $true, Position = 0)] [string] $Version,
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)] [string[]] $Targets,
    [switch] $Upload)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

$repository = 'https://github.com/eternaltestsystem/ByteHop'
# Velopack installs into a folder named after this ID. Not "ByteHop": that folder in the local app data
# already holds the trash of ByteHop.
$packId = 'ByteHop.Desktop'
$updatable = @('win-x64', 'win-x86', 'win-arm64', 'linux-x64', 'linux-arm64')
$singleFile = @('linux-arm')
if (-not $Targets) {
    $Targets = $updatable + $singleFile + @('android')
}

if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
    throw "The version must look like 1.2.0, not '$Version'."
}
# Android only installs an update with a version code at least as high as the installed one.
$androidCode = [int]$Matches[1] * 10000 + [int]$Matches[2] * 100 + [int]$Matches[3]

if (($Targets | Where-Object { $updatable -contains $_ }) -and -not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    throw 'The Velopack tool is missing: dotnet tool install -g vpk --version 1.2.161'
}

if ($Upload -and -not $env:GITHUB_TOKEN) {
    throw 'For -Upload put a GitHub token with "contents: write" into GITHUB_TOKEN first.'
}

$out = Join-Path $PSScriptRoot 'releases'
$files = Join-Path $out 'files'
New-Item -ItemType Directory -Force -Path $files | Out-Null

# A ByteHop started from a build folder locks its files, and the build cannot replace them.
$running = Get-Process -Name 'ByteHop*' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and ($_.Path.StartsWith($out, 'OrdinalIgnoreCase') -or
        $_.Path.StartsWith((Join-Path $PSScriptRoot 'ByteHop.Desktop\bin'), 'OrdinalIgnoreCase')) }
if ($running) {
    Write-Host 'Close ByteHop first, it is running from a build folder:'
    $running | ForEach-Object { Write-Host "  $($_.Path)" }
    return
}

# Windows PowerShell 5 knows no $IsWindows and runs on Windows only.
$onWindows = -not (Test-Path variable:IsWindows) -or $IsWindows

function Show-Result([string] $path) {
    $size = [math]::Round((Get-Item -LiteralPath $path).Length / 1MB, 1)
    Write-Host "  -> $path ($size MB)"
}

function Invoke-Checked([string] $what, [scriptblock] $command) {
    & $command
    if ($LASTEXITCODE -ne 0) {
        throw "$what failed."
    }
}

# The Inno Setup compiler from the NuGet package Tools.InnoSetup: restored like every other package, so it
# needs no installation. Fetched once per run, at the first Windows target.
$script:innoCompiler = $null
function Get-InnoCompiler {
    if ($script:innoCompiler) {
        return $script:innoCompiler
    }

    $project = Join-Path $PSScriptRoot 'installer\windows\InnoSetup.csproj'
    Invoke-Checked 'Restoring the Inno Setup compiler' { dotnet restore $project | Out-Host }
    $path = (dotnet msbuild $project -nologo -getProperty:InnoSetupCompiler | Out-String).Trim().Trim('"')
    if (-not $path -or -not (Test-Path -LiteralPath $path)) {
        throw "The Inno Setup compiler was not found after restoring $project (got '$path')."
    }

    $script:innoCompiler = $path
    return $path
}

# Replaces Velopack's one-click Setup.exe in the channel folder with the wizard, under the same name, so the
# upload to GitHub takes the wizard. Velopack's Setup.exe is inside it and does the actual installation.
function Build-WindowsInstaller([string] $rid, [string] $channelDir) {
    $setup = Get-ChildItem -LiteralPath $channelDir -Filter '*-Setup.exe' | Select-Object -First 1
    if (-not $setup) {
        throw "Velopack built no Setup.exe in $channelDir."
    }

    $inner = Join-Path $PSScriptRoot "ByteHop.Desktop\bin\publish\$rid-velopack-setup"
    New-Item -ItemType Directory -Force -Path $inner | Out-Null
    $innerSetup = Join-Path $inner $setup.Name
    Copy-Item -LiteralPath $setup.FullName -Destination $innerSetup -Force

    # Only processors the target runs on; x64 also runs on ARM64 Windows. Empty means all (x86).
    $architectures = switch ($rid) { 'win-x64' { 'x64compatible' } 'win-arm64' { 'arm64' } default { '' } }
    $isccArguments = @('/Q', "/DAppVersion=$Version", "/DVelopackSetup=$innerSetup", "/O$channelDir",
        "/F$($setup.BaseName)", (Join-Path $PSScriptRoot 'installer\windows\ByteHop.iss'))
    if ($architectures) {
        $isccArguments = @("/DArchitectures=$architectures") + $isccArguments
    }
    $iscc = Get-InnoCompiler
    Invoke-Checked "Building the installer for $rid" { & $iscc $isccArguments | Out-Host }
    Show-Result $setup.FullName
}

# ByteHop-<rid>.tar.gz: the AppImage with install.sh, uninstall.sh and the icon, in a folder "ByteHop".
function Build-LinuxPackage([string] $rid, [string] $channelDir) {
    $appImage = Get-ChildItem -LiteralPath $channelDir -Filter '*.AppImage' | Select-Object -First 1
    if (-not $appImage) {
        throw "Velopack built no AppImage in $channelDir."
    }

    $root = Join-Path $PSScriptRoot "ByteHop.Desktop\bin\publish\$rid-tar"
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
    $folder = Join-Path $root 'ByteHop'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    Copy-Item -LiteralPath $appImage.FullName -Destination (Join-Path $folder 'ByteHop.AppImage')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ByteHop.Android\Resources\mipmap-xxxhdpi\ic_launcher.png') `
        -Destination (Join-Path $folder 'bytehop.png')
    foreach ($name in 'install.sh', 'uninstall.sh') {
        # Linux line endings, whatever Git did with the file on Windows.
        $text = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot "installer\linux\$name")) -replace "`r`n", "`n"
        [System.IO.File]::WriteAllText((Join-Path $folder $name), $text, (New-Object System.Text.UTF8Encoding $false))
    }

    $target = Join-Path $files "ByteHop-$rid.tar.gz"
    Invoke-Checked "Packing ByteHop-$rid.tar.gz" { tar -czf $target -C $root 'ByteHop' }
    Show-Result $target
}

# One self-contained file without installer: the .NET runtime and the native libraries (Skia, HarfBuzz)
# are inside and are unpacked to a temporary folder at the first start. Debug keeps its symbols inside,
# so an error names file and line.
function Publish-SingleFile([string] $rid, [string] $configuration, [string] $destination) {
    $isWindowsTarget = $rid.StartsWith('win')
    $exe = if ($isWindowsTarget) { 'ByteHop.Desktop.exe' } else { 'ByteHop.Desktop' }
    $staging = Join-Path $PSScriptRoot "ByteHop.Desktop\bin\publish\$rid-$configuration-single"
    $symbols = if ($configuration -eq 'Debug') { '-p:DebugType=embedded' } else { '-p:DebugType=none' }
    Invoke-Checked "Publishing $rid ($configuration)" {
        dotnet publish 'ByteHop.Desktop\ByteHop.Desktop.csproj' -c $configuration -r $rid --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true $symbols "-p:Version=$Version" -o $staging | Out-Host
    }

    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    $suffix = if ($isWindowsTarget) { '.exe' } else { '' }
    $target = Join-Path $destination "ByteHop-$rid$suffix"
    Copy-Item -LiteralPath (Join-Path $staging $exe) -Destination $target -Force
    Show-Result $target
    return $target
}

foreach ($rid in $Targets) {
    Write-Host "Publishing $rid ..."

    if ($rid -eq 'android') {
        # The processor types come from RuntimeIdentifiers in ByteHop.Android.csproj. Without a keystore of
        # its own the APK is signed with the debug key of this computer, like the builds from Rider.
        $staging = Join-Path $PSScriptRoot 'ByteHop.Android\bin\publish'
        # Without symbols, like the computers: otherwise every assembly in the APK names the path of its
        # .pdb file, and so the user folder of the computer that built it.
        Invoke-Checked 'Publishing android' {
            dotnet publish 'ByteHop.Android\ByteHop.Android.csproj' -c Release -o $staging `
                "-p:ApplicationDisplayVersion=$Version" "-p:ApplicationVersion=$androidCode" `
                -p:DebugType=none -p:DebugSymbols=false
        }
        $apk = Get-ChildItem -LiteralPath $staging -Filter '*-Signed.apk' | Select-Object -First 1
        if (-not $apk) {
            throw "No signed APK in $staging."
        }

        $target = Join-Path $files 'ByteHop.apk'
        Copy-Item -LiteralPath $apk.FullName -Destination $target -Force
        Show-Result $target
        continue
    }

    # The test files come first: they work even if packing for the installer fails later.
    Publish-SingleFile $rid 'Debug' (Join-Path $out 'test\Debug') | Out-Null
    $releaseFile = Publish-SingleFile $rid 'Release' (Join-Path $out 'test\Release')
    if ($singleFile -contains $rid) {
        # Without Velopack the Release file is what goes into the GitHub release.
        $target = Join-Path $files "ByteHop-$rid"
        Copy-Item -LiteralPath $releaseFile -Destination $target -Force
        Show-Result $target
        continue
    }

    $isWindowsTarget = $rid.StartsWith('win')
    $exe = if ($isWindowsTarget) { 'ByteHop.Desktop.exe' } else { 'ByteHop.Desktop' }
    $staging = Join-Path $PSScriptRoot "ByteHop.Desktop\bin\publish\$rid"
    # The staging folder must hold this build only: Velopack packs all of it.
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }

    # Velopack wants a normal folder with the self-contained program; it builds installer and packages.
    Invoke-Checked "Publishing $rid" {
        dotnet publish 'ByteHop.Desktop\ByteHop.Desktop.csproj' -c Release -r $rid --self-contained true `
            -p:DebugType=none -p:DebugSymbols=false "-p:Version=$Version" -o $staging
    }

    # Each target is a channel of its own, so an installed copy only ever gets updates for its processor.
    # Packing for the other operating system needs a directive such as [linux].
    $directive = if ($isWindowsTarget -ne $onWindows) { if ($isWindowsTarget) { '[win]' } else { '[linux]' } } else { $null }
    $channelDir = Join-Path $out $rid
    $vpk = { param([string[]] $arguments) if ($directive) { vpk $directive @arguments } else { vpk @arguments } }

    # The last release of the channel lets Velopack build a small delta package; the first time there is none.
    & $vpk @('download', 'github', '--repoUrl', $repository, '--channel', $rid, '--outputDir', $channelDir) | Out-Host
    $global:LASTEXITCODE = 0

    $icon = if ($isWindowsTarget) { 'ByteHop\Assets\ByteHop.ico' } else { 'ByteHop.Android\Resources\mipmap-xxxhdpi\ic_launcher.png' }
    $packArguments = @('pack', '--packId', $packId, '--packVersion', $Version, '--packDir', $staging,
        '--packTitle', 'ByteHop', '--packAuthors', 'eternaltestsystem', '--mainExe', $exe, '--icon', $icon,
        '--channel', $rid, '--runtime', $rid, '--outputDir', $channelDir)
    if ($isWindowsTarget) {
        # Only the start menu: the desktop shortcut is a choice in the wizard. Updates keep existing shortcuts.
        $packArguments += @('--shortcuts', 'StartMenuRoot')
    }
    Invoke-Checked "Packing $rid" { & $vpk $packArguments }
    Write-Host "  -> $channelDir"

    if ($isWindowsTarget) {
        if ($onWindows) {
            Build-WindowsInstaller $rid $channelDir
        } else {
            Write-Warning "The installer wizard for $rid needs Windows; $channelDir keeps Velopack's one-click Setup.exe."
        }
    } else {
        Build-LinuxPackage $rid $channelDir
    }

    if ($Upload) {
        Invoke-Checked "Uploading $rid" {
            & $vpk @('upload', 'github', '--repoUrl', $repository, '--channel', $rid, '--outputDir', $channelDir,
                '--token', $env:GITHUB_TOKEN, '--releaseName', "ByteHop $Version", '--tag', "v$Version",
                '--merge', '--publish')
        }
    }
}

Write-Host "Done. The files are in $out"
if ($Upload) {
    Write-Host "Attach these by hand to the release v$Version on GitHub: $files"
}
