# Packages a tested Linux portable archive as a Debian package.  Keeping this separate from
# build-portable.ps1 means the .deb contains precisely the same published application payload.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('linux-x64', 'linux-arm64')]
    [string]$Runtime,
    [AllowEmptyString()]
    [string]$Version,
    [string]$OutputDir = (Join-Path $PSScriptRoot '../Releases')
)

$ErrorActionPreference = 'Stop'
if (-not $IsLinux) { throw 'Debian packages must be built on Linux.' }

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed with exit code $LASTEXITCODE" }
}

if (-not $Version) {
    $root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
    $Version = ([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version |
        Where-Object { $_ } | Select-Object -First 1
}
$Version = $Version.TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z][0-9A-Za-z.-]*)?$') {
    throw 'Version must be a three-part version with an optional prerelease suffix.'
}
$architecture = if ($Runtime -eq 'linux-x64') { 'amd64' } else { 'arm64' }
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path
$archive = Join-Path $OutputDir "FileFlow-$Version-$Runtime.tar.gz"
if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) { throw "Portable archive is missing: $archive" }

$stage = Join-Path $PSScriptRoot ('.cache/deb/' + [Guid]::NewGuid().ToString('N'))
$source = Join-Path $stage "FileFlow-$Version-$Runtime"
$package = Join-Path $stage 'package'
$application = Join-Path $package 'opt/fileflow'
$deb = Join-Path $OutputDir "fileflow_${Version}_$architecture.deb"
if (Test-Path -LiteralPath $deb) { throw "Package already exists: $deb" }

try {
    New-Item -ItemType Directory -Force -Path $stage, $application, (Join-Path $package 'DEBIAN'),
        (Join-Path $package 'usr/bin'), (Join-Path $package 'usr/share/applications'), (Join-Path $package 'usr/share/pixmaps') | Out-Null
    Invoke-Checked 'Extract portable archive' { tar -xzf $archive -C $stage }
    if (-not (Test-Path -LiteralPath (Join-Path $source 'FileFlow') -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $source 'filee-cli') -PathType Leaf)) {
        throw "Portable archive has an invalid application payload: $archive"
    }

    # cp -a preserves executable bits and symlinks from the archive.  A .deb is an installed application, so it
    # must not retain the portable marker or its user-install scripts.
    Invoke-Checked 'Copy application payload' { bash -c 'cp -a -- "$1/." "$2/"' -- $source $application }
    Remove-Item -LiteralPath (Join-Path $application 'filee.portable'), (Join-Path $application 'data'),
        (Join-Path $application 'install.sh'), (Join-Path $application 'uninstall.sh') -Recurse -Force -ErrorAction SilentlyContinue

    @"
Package: fileflow
Version: $Version
Section: utils
Priority: optional
Architecture: $architecture
Maintainer: FileFlow contributors
Depends: libc6 (>= 2.35), libgcc-s1, libgssapi-krb5-2, libstdc++6, zlib1g, libfontconfig1, libfreetype6, libx11-6, libice6, libsm6, libxrandr2, libxkbcommon0, libxi6, libxtst6, libxt6, libssl3 | libssl3t64, libicu70 | libicu71 | libicu72 | libicu74 | libicu76
Description: Local-first file conversion and management suite
 FileFlow converts, compresses, organizes and manages files locally.
"@ | Set-Content -LiteralPath (Join-Path $package 'DEBIAN/control') -Encoding ascii -NoNewline

    @"
[Desktop Entry]
Type=Application
Name=FileFlow
Comment=Convert files with FileFlow
Exec=/opt/fileflow/FileFlow --convert %F
Icon=fileflow
Terminal=false
Categories=Utility;
StartupWMClass=FileFlow
"@ | Set-Content -LiteralPath (Join-Path $package 'usr/share/applications/com.fileflow.app.desktop') -Encoding utf8 -NoNewline
    New-Item -ItemType SymbolicLink -Path (Join-Path $package 'usr/bin/fileflow') -Target '/opt/fileflow/FileFlow' | Out-Null
    New-Item -ItemType SymbolicLink -Path (Join-Path $package 'usr/bin/filee') -Target '/opt/fileflow/filee-cli' | Out-Null
    Copy-Item -LiteralPath (Join-Path $application 'filee.png') -Destination (Join-Path $package 'usr/share/pixmaps/fileflow.png')

    Invoke-Checked 'Build Debian package' { dpkg-deb --root-owner-group --build $package $deb }
    Invoke-Checked 'Validate Debian package' { dpkg-deb --info $deb }
    Invoke-Checked 'List Debian package contents' { dpkg-deb --contents $deb }
    Write-Host "Debian package: $deb"
}
finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
