param([Parameter(Mandatory)] [string] $Msi)

$ErrorActionPreference = 'Stop'
$serviceName = 'FastTunnelMesh'
$registryPath = 'HKLM:\SOFTWARE\FastTunnel\MeshService'
if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) {
    throw 'Use a clean test VM for the install/uninstall smoke test.'
}
$msiPath = (Resolve-Path -LiteralPath $Msi).Path
$logPath = Join-Path ([IO.Path]::GetTempPath()) "FastTunnel-msi-$([guid]::NewGuid().ToString('N'))"
$installer = Join-Path ([Environment]::SystemDirectory) 'msiexec.exe'

function Invoke-Msi([string] $Operation) {
    $log = "$logPath-$Operation.log"
    $run = Start-Process -FilePath $installer -ArgumentList @("/$Operation", "`"$msiPath`"", '/qn',
        '/norestart', '/l*v', "`"$log`"") -Wait -PassThru -WindowStyle Hidden
    if ($run.ExitCode -notin 0,3010) {
        if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 35 }
        throw "msiexec /$Operation returned $($run.ExitCode)."
    }
}

function Read-L3Status {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', 'FastTunnel.Mesh.v1', [IO.Pipes.PipeAccessRights]::ReadWrite,
        [IO.Pipes.PipeOptions]::Asynchronous, [Security.Principal.TokenImpersonationLevel]::Identification,
        [IO.HandleInheritability]::None)
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds(15))
    try {
        $pipe.Connect(15000)
        $payload = [Text.Encoding]::UTF8.GetBytes('{"Operation":"status"}')
        $buffer = [BitConverter]::GetBytes([int]$payload.Length)
        $pipe.Write($buffer, 0, 4)
        $pipe.Write($payload, 0, $payload.Length)
        $null = $pipe.ReadExactlyAsync($buffer, 0, 4, $timeout.Token).AsTask().GetAwaiter().GetResult()
        $length = [BitConverter]::ToInt32($buffer)
        if ($length -le 0 -or $length -gt 32768) { throw 'Invalid service response.' }
        $response = [byte[]]::new($length)
        $null = $pipe.ReadExactlyAsync($response, 0, $length, $timeout.Token).AsTask().GetAwaiter().GetResult()
        [Text.Encoding]::UTF8.GetString($response) | ConvertFrom-Json
    }
    finally {
        $timeout.Dispose()
        $pipe.Dispose()
    }
}

try {
    Invoke-Msi i
    $service = Get-Service -Name $serviceName
    try {
        if ($service.Status -ne 'Running' -or $service.StartType -ne 'Automatic') {
            throw 'Installed L3 service is not running as an automatic service.'
        }
    }
    finally { $service.Dispose() }
    $registration = Get-ItemProperty -LiteralPath $registryPath
    if (!(Test-Path -LiteralPath $registration.DesktopPath)) { throw 'Missing installed desktop application.' }
    $servicePath = (Get-CimInstance Win32_Service -Filter "Name='$serviceName'").PathName.Trim('"')
    $desktopVersion = (Get-Item -LiteralPath $registration.DesktopPath).VersionInfo.FileVersionRaw
    $serviceVersion = (Get-Item -LiteralPath $servicePath).VersionInfo.FileVersionRaw
    if ($serviceVersion -ne $desktopVersion) {
        throw "Desktop version $desktopVersion does not match L3 service version $serviceVersion."
    }
    $shortcutPath = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'FastTunnel.lnk'
    if (!(Test-Path -LiteralPath $shortcutPath -PathType Leaf)) { throw 'Missing FastTunnel Start menu shortcut.' }
    $shortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcutPath)
    $iconPath = $shortcut.IconLocation -replace ',\s*-?\d+$', ''
    if (!$iconPath -or !(Test-Path -LiteralPath $iconPath -PathType Leaf)) {
        throw 'Missing icon for the FastTunnel Start menu shortcut.'
    }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        if ($identity.User.Value -ne 'S-1-5-18') {
            if ($registration.OwnerSid -ne $identity.User.Value) { throw 'MSI assigned an unexpected owner SID.' }
            $status = Read-L3Status
            if (!$status.Ok -or $status.Unattended) { throw 'L3 status was not readable or enabled by default.' }
        }
    }
    finally { $identity.Dispose() }
}
finally {
    if (Get-Service -Name $serviceName -ErrorAction SilentlyContinue) { Invoke-Msi x }
}
if ((Get-Service -Name $serviceName -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $registryPath)) {
    throw 'Uninstall left the service or its registry settings behind.'
}
