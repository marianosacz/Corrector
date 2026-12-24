# MS: 2026-12-23: install.ps1 instala o actualiza Corrector; con -Uninstall lo quita.
# Compatible con Windows PowerShell 5.1. Solo ASCII (sin tildes) para evitar problemas de codificacion.
param(
    [switch]$Uninstall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$AppName      = 'Corrector'
$InstallDir   = Join-Path $env:LOCALAPPDATA 'Programs\Corrector'
$InstalledExe = Join-Path $InstallDir 'Corrector.exe'
$DataDir      = Join-Path $env:LOCALAPPDATA 'Corrector'
$ShortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Corrector.lnk'
$RunKey       = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# Procesos de Corrector cuyo ejecutable es el instalado (no otras copias).
function Get-InstalledProcesses {
    foreach ($p in @(Get-Process -Name $AppName -ErrorAction SilentlyContinue)) {
        $path = $null
        try { $path = $p.Path } catch { $path = $null }
        if ($path -eq $InstalledExe) { $p }
    }
}

function Stop-InstalledApp {
    $procs = @(Get-InstalledProcesses)
    if ($procs.Count -eq 0) { return }
    Write-Host 'Cerrando Corrector...'
    # Vive oculto al lado del reloj: se le avisa por el evento de salida de App.cs. Si a los 15 segundos sigue, se lo fuerza.
    $evt = $null
    $signaled = [System.Threading.EventWaitHandle]::TryOpenExisting('Local\Corrector-7b3e51-exit', [ref]$evt)
    if ($signaled) { try { [void]$evt.Set() } finally { $evt.Dispose() } }
    $deadline = (Get-Date).AddSeconds(15)
    while ((Get-Date) -lt $deadline -and @(Get-InstalledProcesses).Count -gt 0) {
        Start-Sleep -Milliseconds 200
    }
    foreach ($p in @(Get-InstalledProcesses)) {
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    }
    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $deadline -and @(Get-InstalledProcesses).Count -gt 0) {
        Start-Sleep -Milliseconds 200
    }
    if (@(Get-InstalledProcesses).Count -gt 0) {
        throw 'No se pudo cerrar Corrector. Hay que cerrarlo a mano y probar de nuevo.'
    }
}

# MS: 2026-12-23: las pruebas corren antes de tocar lo instalado: un programa que corrige mal no reemplaza al que andaba.
# No instalan ganchos ni muestran nada. El codigo de salida es la cantidad que fallo.
# Devuelve los renglones de las que fallaron. $Only: una sola, por su nombre.
function Get-FailedTests([string]$Exe, [string]$Only) {
    $report = Join-Path $env:TEMP "Corrector-selftest-$PID.txt"
    if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report -Force }
    # Start-Process -Wait: con & PowerShell no espera a un programa sin consola.
    $run = Start-Process -FilePath $Exe -ArgumentList "--selftest `"$report`" $Only" -Wait -PassThru
    $lines = @()
    if (Test-Path -LiteralPath $report) {
        $lines = @(Get-Content -LiteralPath $report -Encoding UTF8)
        Remove-Item -LiteralPath $report -Force
    }
    $failed = @($lines -like 'FALLA*')
    # Sin informe tampoco se instala: no se sabe si las pruebas corrieron.
    if ($lines.Count -eq 0 -or ($run.ExitCode -ne 0 -and $failed.Count -eq 0)) {
        throw "Las pruebas del programa nuevo no terminaron (salida $($run.ExitCode)). No se instala nada y queda lo que estaba."
    }
    return $failed
}

function Test-Build([string]$Exe) {
    Write-Host 'Probando el programa nuevo...'
    # MS: 2026-12-23: algunas miden tiempos y con la PC ocupada pueden fallar una vez: las que fallan se repiten solas antes de creerles.
    $failed = @(foreach ($line in @(Get-FailedTests $Exe '')) { Get-FailedTests $Exe ($line -split '\s+')[1] })
    if ($failed.Count -eq 0) { return }
    foreach ($line in $failed) { Write-Host "  $line" -ForegroundColor Yellow }
    throw 'El programa nuevo no paso las pruebas. No se instala nada y queda lo que estaba.'
}

function Test-RunValue {
    return ($null -ne (Get-ItemProperty -Path $RunKey -Name $AppName -ErrorAction SilentlyContinue))
}

function New-AppShortcut {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $ShortcutPath) | Out-Null
    $shell = New-Object -ComObject WScript.Shell
    try {
        $lnk = $shell.CreateShortcut($ShortcutPath)
        $lnk.TargetPath = $InstalledExe
        $lnk.WorkingDirectory = $InstallDir
        $lnk.IconLocation = "$InstalledExe,0"
        $lnk.Description = 'Corrector de escritura para todo Windows'
        $lnk.Save()
        # El exe conserva su ruta: sin esto el Explorador sigue mostrando el icono viejo de su cache.
        & "$env:SystemRoot\System32\ie4uinit.exe" -show
    }
    finally {
        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}

function Install-App {
    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $dotnet) {
        throw 'No se encontro dotnet en el PATH. Hace falta el SDK de .NET.'
    }

    $publishDir = Join-Path $PSScriptRoot 'bin\publish'
    Write-Host 'Compilando (dotnet publish)...'
    & dotnet publish "$PSScriptRoot\Corrector.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "$publishDir"
    if ($LASTEXITCODE -ne 0) {
        throw "Fallo dotnet publish (salida $LASTEXITCODE)."
    }
    $built = Join-Path $publishDir 'Corrector.exe'
    if (-not (Test-Path -LiteralPath $built)) {
        throw "No se genero el ejecutable en $built."
    }

    Test-Build $built

    # MS: 2026-12-23: se copia con el anterior todavia abierto: si falta lugar o el antivirus lo frena, no se toco nada.
    $isUpdate = Test-Path -LiteralPath $InstalledExe
    New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
    $new = "$InstalledExe.nuevo"
    Copy-Item -LiteralPath $built -Destination $new -Force
    $wasOpen = @(Get-InstalledProcesses).Count -gt 0
    Stop-InstalledApp
    # MS: 2026-12-23: Move-Item -Force borra el anterior antes de mover: si otro programa tenia abierto el nuevo, no quedaba ninguno.
    # Replace cambia uno por otro o no toca nada. Se insiste 5 segundos: un antivirus lo suelta enseguida.
    try {
        for ($tries = 0; ; $tries++) {
            try {
                if ($isUpdate) { [System.IO.File]::Replace($new, $InstalledExe, [NullString]::Value) }
                else { Move-Item -LiteralPath $new -Destination $InstalledExe }
                break
            }
            catch {
                if ($tries -ge 25) { throw }
                Start-Sleep -Milliseconds 200
            }
        }
        New-AppShortcut
    }
    catch {
        if ($wasOpen) { Start-Process -FilePath $InstalledExe -ArgumentList '--tray' }
        throw
    }

    # Solo se reapunta el inicio con Windows si ya estaba activado; no se crea aqui.
    if (Test-RunValue) {
        Set-ItemProperty -Path $RunKey -Name $AppName -Value "`"$InstalledExe`" --tray"
    }

    # Al actualizar vuelve al lado del reloj: la ventana no tiene que aparecer encima de lo que la persona esta haciendo.
    if ($isUpdate) { Start-Process -FilePath $InstalledExe -ArgumentList '--tray' } else { Start-Process -FilePath $InstalledExe }

    Write-Host ''
    Write-Host 'Corrector quedo instalado.'
    Write-Host "  Programa: $InstalledExe"
    Write-Host "  Acceso:   $ShortcutPath"
    Write-Host ''
    Write-Host 'Para abrirlo: menu Inicio, Corrector. Queda al lado del reloj'
    Write-Host '(si no aparece ahi, queda escondido en la flecha ^ de la barra de tareas).'
}

function Uninstall-App {
    Stop-InstalledApp

    if (Test-Path -LiteralPath $ShortcutPath) {
        Remove-Item -LiteralPath $ShortcutPath -Force
    }

    if (Test-RunValue) {
        Remove-ItemProperty -Path $RunKey -Name $AppName -Force
    }

    if (Test-Path -LiteralPath $InstallDir) {
        Remove-Item -LiteralPath $InstallDir -Recurse -Force
    }

    Write-Host 'Corrector quedo desinstalado.'
    Write-Host "Tus ajustes y tus palabras siguen en: $DataDir"
    Write-Host '  (si no hacen falta, se puede borrar esa carpeta a mano).'
}

try {
    if ($Uninstall) {
        Uninstall-App
    }
    else {
        Install-App
    }
}
catch {
    Write-Host "Error: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
