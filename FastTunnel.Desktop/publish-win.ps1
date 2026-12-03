param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../publish/desktop'),
    [version] $ClientVersion
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'FastTunnel.Desktop.csproj'
if (!$ClientVersion) {
    $defaultVersion = dotnet msbuild $project -nologo -getProperty:Version
    if ($LASTEXITCODE -ne 0) { throw 'Unable to resolve the desktop version.' }
    $ClientVersion = [version]$defaultVersion
}
$packageName = "FastTunnel-Desktop-v$ClientVersion-Portable-windows-x64"
$workspace = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N')))
$payload = Join-Path $workspace.FullName $packageName
$wintunArchive = Join-Path $workspace.FullName 'wintun.zip'

function Remove-PdbFiles([string] $Path) {
    $pdbs = @(Get-ChildItem -LiteralPath $Path -File -Recurse -Filter '*.pdb')
    $bytes = ($pdbs | Measure-Object -Property Length -Sum).Sum
    $pdbs | Remove-Item -Force
    Write-Host ("Removed {0} PDB files ({1:N1} MB uncompressed) from payload." -f $pdbs.Count, ($bytes / 1MB))
    @(Get-ChildItem -LiteralPath $Path -File -Recurse -Filter '*.pdb').Count | ForEach-Object {
        if ($_ -gt 0) { throw "$_ PDB file(s) survived payload cleanup." }
    }
}

try {
    dotnet publish $project -c Release -r win-x64 --self-contained -p:PublishAot=true -p:DebugType=none -p:DebugSymbols=false "-p:FastTunnelDesktopVersion=$ClientVersion" -o $payload
    if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }

    Invoke-WebRequest https://www.wintun.net/builds/wintun-0.14.1.zip -OutFile $wintunArchive
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $wintunArchive).Hash -ne '07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51') {
        throw 'Wintun archive checksum mismatch.'
    }
    Expand-Archive -LiteralPath $wintunArchive -DestinationPath $workspace.FullName
    Copy-Item -LiteralPath (Join-Path $workspace.FullName 'wintun/bin/amd64/wintun.dll') -Destination $payload
    Copy-Item -LiteralPath (Join-Path $workspace.FullName 'wintun/LICENSE.txt') -Destination (Join-Path $payload 'WINTUN-LICENSE.txt')
    Remove-PdbFiles $payload
    Get-ChildItem -LiteralPath $payload -File -Filter 'aspnetcorev2_inprocess.dll' | Remove-Item -Force
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $archive = Join-Path $OutputDirectory "$packageName.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $compression = if ([Enum]::IsDefined([IO.Compression.CompressionLevel], 'SmallestSize')) {
        [IO.Compression.CompressionLevel]::SmallestSize
    } else {
        [IO.Compression.CompressionLevel]::Optimal
    }
    $stagedArchive = Join-Path $workspace.FullName "$packageName.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $stagedArchive, $compression, $true)
    Copy-Item -LiteralPath $stagedArchive -Destination $archive -Force
    Get-Item -LiteralPath $archive
}
finally {
    $resolved = (Resolve-Path -LiteralPath $workspace.FullName).Path
    $tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path.TrimEnd('\') + '\'
    if ($resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $resolved) -eq $workspace.Name) {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
