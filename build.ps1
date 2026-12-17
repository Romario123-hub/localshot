# Сборка LocalShot штатным компилятором .NET Framework 4.x (есть в любой Windows 10/11, C# 5).
# Результат: dist\LocalShot.exe, dist\Uninstall.exe, dist\LocalShot-Setup.exe
#   powershell -ExecutionPolicy Bypass -File build.ps1            # только собрать
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Install   # собрать и поставить поверх (нужны права администратора)
param([switch]$Install)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
Push-Location $root
try {
    $common = @('/nologo', '/optimize+', '/codepage:65001', '/target:winexe', '/platform:anycpu',
        '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll')

    $icons = Get-ChildItem icons\*.png | Where-Object { $_.Name -ne 'toolbar-stitch.png' } |
        ForEach-Object { "/resource:icons\$($_.Name),LocalShot.icons.$($_.Name)" }
    & $csc @common /out:dist\LocalShot.exe /win32manifest:app.manifest @icons `
        Program.cs KeyboardHook.cs CaptureOverlay.cs Snapshot.cs Tools.cs ClipboardImage.cs Admin.cs MachineSettings.cs
    if ($LASTEXITCODE) { throw 'LocalShot.exe: ошибка сборки' }

    & $csc @common /out:dist\Uninstall.exe /win32manifest:installer\admin.manifest `
        installer\Uninstall.cs MachineSettings.cs
    if ($LASTEXITCODE) { throw 'Uninstall.exe: ошибка сборки' }

    & $csc @common /out:dist\LocalShot-Setup.exe /win32manifest:installer\admin.manifest `
        /resource:dist\LocalShot.exe,Payload.LocalShot.exe /resource:dist\Uninstall.exe,Payload.Uninstall.exe `
        installer\Setup.cs Admin.cs MachineSettings.cs
    if ($LASTEXITCODE) { throw 'LocalShot-Setup.exe: ошибка сборки' }
    Get-ChildItem dist | Format-Table Name, Length, LastWriteTime -AutoSize

    if ($Install) {
        # Тихая установка поверх: останавливаем, копируем, запускаем через задачу планировщика
        # (так программа поднимается в сессии пользователя и с правами администратора).
        $target = Join-Path $env:ProgramFiles 'LocalShot'
        Get-Process LocalShot -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Milliseconds 700
        New-Item -ItemType Directory -Force $target | Out-Null
        Copy-Item dist\LocalShot.exe, dist\Uninstall.exe $target -Force
        Remove-Item (Join-Path $target 'icons') -Recurse -Force -ErrorAction SilentlyContinue
        schtasks /Run /TN LocalShot | Out-Null
        Start-Sleep -Seconds 2
        Get-Process LocalShot -ErrorAction SilentlyContinue | Format-Table Id, StartTime, PriorityClass -AutoSize
    }
}
finally { Pop-Location }
