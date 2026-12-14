[CmdletBinding(SupportsShouldProcess=$true, ConfirmImpact='High')]
param(
    [Parameter(Mandatory=$true)][string]$ComputerName,
    [Parameter(Mandatory=$true)][string]$PackageDirectory,
    [Parameter(Mandatory=$true)][string]$ControllerUrl,
    [Parameter(Mandatory=$true)][string]$ExpectedSha256,
    [switch]$UseSsl
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $PackageDirectory -PathType Container)) { throw "PackageDirectory not found: $PackageDirectory" }
$exe = Join-Path $PackageDirectory 'ParisCommune.DesktopAgent.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Package must contain ParisCommune.DesktopAgent.exe (publish the agent first).' }
$actual = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
if ($actual -ne $ExpectedSha256.ToUpperInvariant()) { throw 'SHA256 mismatch. Deployment stopped.' }
if ($ControllerUrl -notmatch '^https://') { throw 'ControllerUrl must use HTTPS.' }

$credential = Get-Credential -Message "Укажите административную учётную запись для $ComputerName"
$sessionOption = New-PSSessionOption -OpenTimeout 15000 -OperationTimeout 120000
$sessionArgs = @{ ComputerName=$ComputerName; Credential=$credential; SessionOption=$sessionOption; ErrorAction='Stop' }
if ($UseSsl) { $sessionArgs.UseSSL = $true }
$session = New-PSSession @sessionArgs
try {
    $remoteRoot = 'C:\Program Files\ParisCommune\DesktopAgent'
    $stage = 'C:\ProgramData\ParisCommune\Deploy'
    Invoke-Command -Session $session -ScriptBlock {
        param($stagePath)
        New-Item -ItemType Directory -Force -Path $stagePath | Out-Null
    } -ArgumentList $stage
    Copy-Item -Path (Join-Path $PackageDirectory '*') -Destination $stage -ToSession $session -Recurse -Force
    $install = {
        param($stagePath, $targetPath, $controller)
        $ErrorActionPreference='Stop'
        New-Item -ItemType Directory -Force -Path $targetPath | Out-Null
        Copy-Item -Path (Join-Path $stagePath '*') -Destination $targetPath -Recurse -Force
        $exePath = Join-Path $targetPath 'ParisCommune.DesktopAgent.exe'
        if (-not (Test-Path -LiteralPath $exePath)) { throw 'Agent executable missing after copy.' }
        # Store controller URL as deployment metadata only; agent enrollment integration is a subsequent implementation step.
        $configDir = Join-Path $env:ProgramData 'ParisCommune'
        New-Item -ItemType Directory -Force -Path $configDir | Out-Null
        @{ ControllerUrl=$controller; EnrollmentState='PendingApproval'; InstalledAtUtc=[DateTime]::UtcNow.ToString('o') } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $configDir 'deployment.json') -Encoding UTF8
        # Visible per-user launch at sign-in; no hidden service and no automatic unattended-control grant.
        $taskName = 'ParisCommune Desktop Agent (visible)'
        $action = New-ScheduledTaskAction -Execute $exePath
        $trigger = New-ScheduledTaskTrigger -AtLogOn
        $principal = New-ScheduledTaskPrincipal -GroupId 'BUILTIN\Users' -LogonType Interactive -RunLevel Limited
        Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Description 'Visible ParisCommune agent. Remote control remains disabled until controller approval.' -Force | Out-Null
        try { & msg.exe * /time:30 "ParisCommune: установлен агент администрирования. Запрос управления должен быть принят администратором." | Out-Null } catch {}
        [pscustomobject]@{ Computer=$env:COMPUTERNAME; Installed=$true; AgentPath=$exePath; EnrollmentState='PendingApproval'; Task=$taskName }
    }
    if ($PSCmdlet.ShouldProcess($ComputerName, 'Install visible ParisCommune Desktop Agent and submit for approval')) {
        $result = Invoke-Command -Session $session -ScriptBlock $install -ArgumentList $stage,$remoteRoot,$ControllerUrl
        $result | Format-List
        Write-Host 'Установка скопирована. Устройство НЕ получило удалённое управление: требуется регистрация агента и принятие заявки на управляющем ПК.' -ForegroundColor Yellow
    }
}
finally {
    if ($session) { Remove-PSSession $session }
}
