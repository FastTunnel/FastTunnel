param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../publish/desktop'),
    [version] $ClientVersion
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'FastTunnel.Desktop.csproj'
$packageName = 'FastTunnel-Desktop-win-x64'
$workspace = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N')))
$payload = Join-Path $workspace.FullName $packageName
$wintunArchive = Join-Path $workspace.FullName 'wintun.zip'

try {
    $versionArgs = @()
    if ($ClientVersion) { $versionArgs += "-p:FastTunnelDesktopVersion=$ClientVersion" }
    dotnet publish $project -c Release -r win-x64 --self-contained -o $payload @versionArgs
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }

    Invoke-WebRequest https://www.wintun.net/builds/wintun-0.14.1.zip -OutFile $wintunArchive
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $wintunArchive).Hash -ne '07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51') {
        throw 'Wintun archive checksum mismatch.'
    }
    Expand-Archive -LiteralPath $wintunArchive -DestinationPath $workspace.FullName
    Copy-Item -LiteralPath (Join-Path $workspace.FullName 'wintun/bin/amd64/wintun.dll') -Destination $payload
    Copy-Item -LiteralPath (Join-Path $workspace.FullName 'wintun/LICENSE.txt') -Destination (Join-Path $payload 'WINTUN-LICENSE.txt')
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $archive = Join-Path $OutputDirectory "$packageName.zip"
    Compress-Archive -LiteralPath $payload -DestinationPath $archive -Force
    Get-Item -LiteralPath $archive
}
finally {
    $resolved = (Resolve-Path -LiteralPath $workspace.FullName).Path
    $tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\') + '\'
    if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $resolved) -eq $workspace.Name) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
