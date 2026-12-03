param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../publish/desktop'),
    [string] $SignTool,
    [string] $CertificateThumbprint,
    [string] $TimestampUrl = 'http://timestamp.digicert.com',
    [string] $MsiVersion
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
$installerProject = Join-Path $PSScriptRoot 'FastTunnel.WindowsInstaller.wixproj'
if (!$MsiVersion) {
    [xml] $props = Get-Content -LiteralPath $installerProject -Raw
    $MsiVersion = @($props.Project.PropertyGroup.MsiVersion)[0]
}
$version = $null
if ($MsiVersion -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z' -or
    ![version]::TryParse($MsiVersion, [ref]$version) -or
    $version.Major -gt 255 -or $version.Minor -gt 255 -or $version.Build -gt 65535) {
    throw "MSI version must be in the range 0.0.0 to 255.255.65535: $MsiVersion"
}
if ([bool]$SignTool -ne [bool]$CertificateThumbprint) {
    throw 'Provide both -SignTool and -CertificateThumbprint to create a signed installer.'
}

$workspace = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N')))
$desktop = Join-Path $workspace.FullName Desktop
$service = Join-Path $workspace.FullName Service

function Invoke-Tool {
    param([string] $Command, [string[]] $Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Command failed with exit code $LASTEXITCODE" }
}

function Remove-PdbFiles([string] $Path) {
    $pdbs = @(Get-ChildItem -LiteralPath $Path -File -Recurse -Filter '*.pdb')
    $bytes = ($pdbs | Measure-Object -Property Length -Sum).Sum
    $pdbs | Remove-Item -Force
    Write-Host ("Removed {0} PDB files ({1:N1} MB uncompressed) from payload." -f $pdbs.Count, ($bytes / 1MB))
    @(Get-ChildItem -LiteralPath $Path -File -Recurse -Filter '*.pdb').Count | ForEach-Object {
        if ($_ -gt 0) { throw "$_ PDB file(s) survived payload cleanup." }
    }
}

function Sign-File([string] $Path) {
    Invoke-Tool $SignTool @('sign', '/sha1', $CertificateThumbprint, '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256', $Path)
    Invoke-Tool $SignTool @('verify', '/pa', $Path)
}

try {
    Invoke-Tool dotnet @('publish', (Join-Path $repository 'FastTunnel.Desktop/FastTunnel.Desktop.csproj'),
        '-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:PublishAot=true', '-p:DebugType=none', '-p:DebugSymbols=false', "-p:FastTunnelDesktopVersion=$version", '-o', $desktop)
    Invoke-Tool dotnet @('publish', (Join-Path $repository 'FastTunnel.WindowsService/FastTunnel.WindowsService.csproj'),
        '-c', 'Release', '-r', 'win-x64', '--self-contained', '-p:PublishAot=true', '-p:DebugType=none', '-p:DebugSymbols=false',
        "-p:FastTunnelWindowsServiceVersion=$version", '-o', $service)

    $wintun = Join-Path $workspace.FullName 'wintun.zip'
    Invoke-WebRequest 'https://www.wintun.net/builds/wintun-0.14.1.zip' -OutFile $wintun
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $wintun).Hash -ne '07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51') {
        throw 'Wintun archive checksum mismatch.'
    }
    Expand-Archive -LiteralPath $wintun -DestinationPath $workspace.FullName
    Copy-Item -LiteralPath (Join-Path $workspace.FullName 'wintun/bin/amd64/wintun.dll') -Destination $service
    Copy-Item -LiteralPath (Join-Path $workspace.FullName 'wintun/LICENSE.txt') -Destination (Join-Path $service 'WINTUN-LICENSE.txt')

    Remove-PdbFiles $desktop
    Remove-PdbFiles $service
    Get-ChildItem -LiteralPath $desktop,$service -File -Filter 'aspnetcorev2_inprocess.dll' | Remove-Item -Force

    if ($SignTool) {
        foreach ($file in Get-ChildItem -LiteralPath $desktop,$service -File -Recurse) {
            if ($file.Extension -in '.exe','.dll' -and (Get-AuthenticodeSignature -LiteralPath $file.FullName).Status -ne 'Valid') {
                if ($file.Name -ieq 'wintun.dll') { throw 'The original Wintun signature could not be verified.' }
                Sign-File $file.FullName
            }
        }
    }

    $licenseRtf = Join-Path $workspace.FullName 'License.rtf'
    $licenseLines = Get-Content -LiteralPath (Join-Path $repository 'LICENSE') | ForEach-Object {
        $_.Replace('\', '\\').Replace('{', '\{').Replace('}', '\}')
    }
    Set-Content -LiteralPath $licenseRtf -Encoding ascii -Value ('{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs20 ' + ($licenseLines -join '\par ') + '}')

    # Advertised shortcuts need a PE icon file. A small managed PE keeps the desktop binary out of the Icon table.
    $iconProject = Join-Path $workspace.FullName 'ShortcutIcon.csproj'
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <UseAppHost>false</UseAppHost>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath $iconProject -Encoding ascii
    Set-Content -LiteralPath (Join-Path $workspace.FullName 'Program.cs') -Encoding ascii -Value 'return;'
    $iconOutput = Join-Path $workspace.FullName 'ShortcutIcon'
    $desktopIcon = Join-Path $repository 'FastTunnel.Desktop/Assets/FastTunnel.ico'
    Invoke-Tool dotnet @('build', $iconProject, '-c', 'Release', '-o', $iconOutput, '-p:GeneratePackageOnBuild=false',
        "-p:DirectoryBuildPropsPath=$(Join-Path $repository 'Directory.Build.props')", "-p:ApplicationIcon=$desktopIcon")
    $shortcutIcon = Join-Path $iconOutput 'ShortcutIcon.dll'

    $build = Join-Path $workspace.FullName Msi
    Invoke-Tool dotnet @('build', $installerProject, '-c', 'Release',
        "-p:DesktopPayload=$desktop", "-p:ServicePayload=$service", "-p:LicenseRtf=$licenseRtf",
        "-p:ShortcutIcon=$shortcutIcon", "-p:MsiVersion=$version", "-p:OutputPath=$build")
    $msi = Get-ChildItem -LiteralPath $build -Recurse -Filter 'FastTunnel-Setup-win-x64.msi' | Select-Object -First 1
    if (!$msi) { throw 'WiX did not produce an MSI.' }
    if ($SignTool) { Sign-File $msi.FullName }

    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    $suffix = if ($SignTool) { '' } else { '-unsigned' }
    $output = Join-Path $OutputDirectory "FastTunnel-Desktop-v$version-Setup-windows-x64$suffix.msi"
    Copy-Item -LiteralPath $msi.FullName -Destination $output -Force
    Get-Item -LiteralPath $output
}
finally {
    $resolved = (Resolve-Path -LiteralPath $workspace.FullName).Path
    $tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\') + '\'
    if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $resolved) -eq $workspace.Name) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
