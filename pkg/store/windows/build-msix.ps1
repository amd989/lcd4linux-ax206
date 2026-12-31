<#
.SYNOPSIS
Builds the Microsoft Store package of the theme editor: AX206ThemeEditor-<version>.msixbundle
(x64 + arm64) in ThemeEditor/bin/msix. The Store signs it, so it stays unsigned. Upload it in
Partner Center > AX206 Theme Editor > the submission > Packages, or let the release workflow do it.

.DESCRIPTION
The package identity in pkg/store/windows/AppxManifest.xml must match Partner Center > the app >
Product identity (see pkg/store/README.md).

The version comes from the latest v* Git tag (v0.21.0 gives 0.21.0.0). The Store needs the last
part to be 0 and each upload to have a higher version than the last, so tag a new release (or pass
-Version) before uploading again.

Same approach as Symlinker: a self-contained dotnet publish per architecture, the manifest and
tiles copied in, makeappx pack, then makeappx bundle. No WAP project, so no Visual Studio needed,
only the Windows SDK.

.PARAMETER Version
Version to build, like 0.21.0. Defaults to the latest v* Git tag. A pre-release suffix is dropped.

.PARAMETER Architectures
Architectures to build. Defaults to x64 and arm64.

.PARAMETER Install
Also install this PC's build for a test run (registers the unpacked package; needs Developer
Mode). Replaces an earlier test copy.

.PARAMETER Wack
Also install this PC's build and run the Windows App Certification Kit on it (needs an
administrator shell; the report goes to ThemeEditor/bin/msix). The kit needs a properly installed
package, so this signs a copy with a test certificate for the package's publisher, trusts that
certificate on this PC, and installs the copy. The bundle to upload stays unsigned.

.EXAMPLE
./pkg/store/windows/build-msix.ps1 -Install
#>

[CmdletBinding(PositionalBinding=$false)]
param (
    [string]$Version = "",
    [string[]]$Architectures = @("x64", "arm64"),
    [switch]$Install,
    [switch]$Wack
)

Set-StrictMode -version 2.0
$ErrorActionPreference = "Stop"

$root = (Resolve-Path (Join-Path $PSScriptRoot "../../..")).Path
$project = Join-Path $root "ThemeEditor/ThemeEditor.csproj"
$templateDir = $PSScriptRoot
$outDir = Join-Path $root "ThemeEditor/bin/msix"
$bundleInput = Join-Path $outDir "packages"
$baseName = "AX206ThemeEditor"

# Version. MSIX needs four parts and the Store needs the last one to be 0.
if ([string]::IsNullOrEmpty($Version)) {
    $tag = $(git -C $root describe --tags --abbrev=0 --match 'v*' 2>$null)
    if ($LASTEXITCODE -ne 0 -or -not $tag) {
        Write-Error "No v* Git tag found. Pass -Version or create a tag."
    }
    $Version = $tag.TrimStart('v')
}
$Version = $Version.Split('-')[0]
$parts = @($Version.Split('.'))
while ($parts.Count -lt 3) { $parts += "0" }
$msixVersion = "$($parts[0]).$($parts[1]).$($parts[2]).0"
Write-Output "Version: $Version (package $msixVersion)"

[xml]$template = Get-Content (Join-Path $templateDir "AppxManifest.xml")
$identity = $template.Package.Identity
if ($identity.Name -like '*RESERVE-IN-PARTNER-CENTER*' -or $identity.Publisher -like '*RESERVE-IN-PARTNER-CENTER*') {
    Write-Warning ("AppxManifest.xml still has the placeholder identity. The package builds and installs " +
        "locally, but Partner Center will refuse it: copy Product identity from Partner Center first.")
}

# The machine's own architecture, not this PowerShell's (x64 PowerShell can run emulated on Arm64).
$nativeArch = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').PROCESSOR_ARCHITECTURE
$hostArch = if ($nativeArch -eq 'ARM64') { 'arm64' } else { 'x64' }
if (($Install -or $Wack) -and $Architectures -notcontains $hostArch) {
    Write-Error "-Install and -Wack need the $hostArch build. Add it to -Architectures."
}

if ($Wack) {
    $appcert = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/App Certification Kit/appcert.exe'
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).
        IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not (Test-Path $appcert)) {
        Write-Error "No Windows App Certification Kit; it comes with the Windows SDK."
    }
    if (-not $isAdmin) { Write-Error "The certification kit needs an administrator shell." }
}

function Find-SdkTool([string]$name) {
    $tool = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter $name -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq "x64" -and $_.Directory.Parent.Name -match '^\d+(\.\d+){3}$' } |
        Sort-Object { [version]$_.Directory.Parent.Name } -Descending |
        Select-Object -First 1
    if (-not $tool) { Write-Error "$name not found. Install the Windows 10/11 SDK." }
    return $tool.FullName
}
$makeAppx = Find-SdkTool "makeappx.exe"

# A test copy registered from the output folder would break when its files are deleted below,
# and Windows won't register the same version again once its files change. Remove it first.
$installed = Get-AppxPackage -Name $identity.Name
if ($installed -and $installed.SignatureKind -ne 'Store') {
    Write-Output "Removing the earlier test copy..."
    Remove-AppxPackage $installed.PackageFullName
}

if (Test-Path $outDir) {
    try { Remove-Item -Path $outDir -Recurse -Force }
    catch { Write-Error "Couldn't clear $outDir. Close any theme editor started from it and try again." }
}
New-Item -ItemType Directory -Force $bundleInput | Out-Null
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

foreach ($arch in $Architectures) {
    Write-Output ""
    Write-Output "=== $arch ==="
    $layout = Join-Path $outDir "$arch/layout"

    # The Store has no .NET runtime package to depend on, so ship self-contained. Not single
    # file: MSIX installs plain files, and Samples/ has to be beside the executable anyway.
    dotnet publish $project `
        --configuration Release `
        --runtime "win-$arch" `
        --self-contained true `
        --output $layout `
        -p:PublishSingleFile=false `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { Write-Error "Publish failed for $arch" }

    if (-not (Test-Path (Join-Path $layout "Samples/themes"))) {
        Write-Error "The $arch build has no Samples/themes; New from sample would have nothing to offer."
    }

    New-Item -ItemType Directory -Force (Join-Path $layout "Assets") | Out-Null
    Copy-Item -Path (Join-Path $templateDir "Assets/*.png") -Destination (Join-Path $layout "Assets")
    (Get-Content (Join-Path $templateDir "AppxManifest.xml") -Raw) `
        -replace '\$VERSION\$', $msixVersion `
        -replace '\$ARCH\$', $arch |
        Set-Content -Path (Join-Path $layout "AppxManifest.xml") -Encoding utf8

    $msix = Join-Path $bundleInput "$baseName-$msixVersion-$arch.msix"
    & $makeAppx pack /d $layout /p $msix /o | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Error "makeappx pack failed for $arch" }

    # Check what the Store will see.
    $zip = [System.IO.Compression.ZipFile]::OpenRead($msix)
    try {
        $reader = New-Object System.IO.StreamReader($zip.GetEntry('AppxManifest.xml').Open())
        [xml]$built = $reader.ReadToEnd()
        $reader.Dispose()
        if (-not ($zip.Entries | Where-Object FullName -eq 'ThemeEditor.exe')) {
            Write-Error "The $arch package has no ThemeEditor.exe."
        }
    } finally { $zip.Dispose() }
    $builtIdentity = $built.Package.Identity
    if ($builtIdentity.Version -ne $msixVersion) {
        Write-Error "Package version is $($builtIdentity.Version), expected $msixVersion."
    }
    if ($builtIdentity.ProcessorArchitecture -ne $arch) {
        Write-Error "Package is for $($builtIdentity.ProcessorArchitecture), expected $arch."
    }
    $capabilities = @($built.Package.Capabilities.ChildNodes |
        Where-Object { $_.NodeType -eq 'Element' } | ForEach-Object { $_.GetAttribute('Name') })
    if (($capabilities -join ',') -ne 'runFullTrust') {
        Write-Error "The package declares '$($capabilities -join ', ')'; it should declare runFullTrust and nothing else."
    }
    Write-Output "Packed $msix"
}

$bundle = Join-Path $outDir "$baseName-$msixVersion.msixbundle"
Write-Output ""
Write-Output "Bundling..."
& $makeAppx bundle /d $bundleInput /p $bundle /bv $msixVersion /o | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Error "makeappx bundle failed" }
Write-Output ("Created MSIX bundle: {0:N2} MB" -f ((Get-Item $bundle).Length / 1MB))

$package = Join-Path $bundleInput "$baseName-$msixVersion-$hostArch.msix"

if ($Wack) {
    # The kit can't find a package registered from a folder, so install the real .msix. Windows
    # only installs a signed one: sign a copy with a test certificate for the package's publisher.
    $cert = Get-ChildItem Cert:\CurrentUser\My |
        Where-Object { $_.Subject -eq $identity.Publisher -and $_.FriendlyName -eq 'Theme editor test signing' -and $_.NotAfter -gt (Get-Date).AddDays(1) } |
        Select-Object -First 1
    if (-not $cert) {
        Write-Output "Making a test signing certificate..."
        $cert = New-SelfSignedCertificate -Type Custom -Subject $identity.Publisher -KeyUsage DigitalSignature `
            -FriendlyName 'Theme editor test signing' -CertStoreLocation Cert:\CurrentUser\My `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    }
    if (-not (Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Thumbprint -eq $cert.Thumbprint)) {
        $cer = Join-Path ([IO.Path]::GetTempPath()) 'theme-editor-test-signing.cer'
        Export-Certificate -Cert $cert -FilePath $cer | Out-Null
        Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
        Remove-Item $cer
    }

    $signTool = Find-SdkTool "signtool.exe"
    $signed = Join-Path $outDir "test-signed/$baseName-$msixVersion-$hostArch.msix"
    New-Item -ItemType Directory -Force (Split-Path $signed) | Out-Null
    Copy-Item $package $signed -Force
    & $signTool sign /q /fd SHA256 /sha1 $cert.Thumbprint $signed
    if ($LASTEXITCODE -ne 0) { Write-Error "signtool failed." }
    Add-AppxPackage -Path $signed -ForceApplicationShutdown
}
elseif ($Install) {
    # Register the unpacked .msix, so the test copy is exactly what gets uploaded.
    $installLayout = Join-Path $outDir "install-$hostArch"
    [System.IO.Compression.ZipFile]::ExtractToDirectory($package, $installLayout)
    Add-AppxPackage -Register (Join-Path $installLayout 'AppxManifest.xml') -ForceApplicationShutdown
}

if ($Install -or $Wack) {
    Write-Output "AX206 Theme Editor is in the Start menu. Remove it with: Get-AppxPackage '$($identity.Name)' | Remove-AppxPackage"
}

if ($Wack) {
    $fullName = (Get-AppxPackage -Name $identity.Name).PackageFullName
    $report = Join-Path $outDir "wack-$hostArch.xml"
    Write-Output "Running the certification kit on $fullName (takes a few minutes)..."
    Remove-Item $report -ErrorAction SilentlyContinue
    & $appcert reset | Out-Null
    & $appcert test -packagefullname $fullName -reportoutputpath $report
    if (-not (Test-Path $report)) { Write-Error "The certification kit didn't write a report (exit code $LASTEXITCODE)." }
    [xml]$result = Get-Content $report
    $overall = $result.REPORT.OVERALL_RESULT
    Write-Output "Certification kit: $overall ($report)"
    if ($overall -eq 'FAIL') { Write-Error "The certification kit reported failures; see $report." }
}

Write-Output ""
Write-Output "Upload this in Partner Center > AX206 Theme Editor > the submission > Packages:"
Write-Output "  $bundle"
