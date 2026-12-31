# Проверка установщика и портативной версии: ставит, открывает, обновляет, удаляет. Сначала build.ps1 -Release.
# Если Swipe уже установлен, ничего не делает. Прежний ярлык на рабочем столе возвращает на место.
param([string]$Out)
$ErrorActionPreference = 'Stop'
$dist = Join-Path (Split-Path $PSScriptRoot) 'dist'; $setup = Join-Path $dist 'Swipe-Setup.exe'
$dir = "$env:LOCALAPPDATA\Programs\Swipe"; $exe = "$dir\Swipe.exe"; $data = "$env:LOCALAPPDATA\Swipe"
$desk = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Swipe.lnk'; $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Swipe.lnk'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Swipe'
$script:bad = 0; $lines = New-Object Collections.ArrayList
function Say([string]$t) { [void]$lines.Add($t); Write-Host $t }
function Is($v, [string]$what) { if (-not $v) { $script:bad++ }; Say $(if ($v) { "  да   $what" } else { "  НЕТ  $what" }) }
function Target([string]$l) { if (Test-Path $l) { (New-Object -ComObject WScript.Shell).CreateShortcut($l).TargetPath } }
function Wait-For([scriptblock]$c, [int]$sec) { for ($i = 0; $i -lt $sec * 5; $i++) { if (& $c) { return $true }; Start-Sleep -Milliseconds 200 }; return $false }
function Run([string]$f, [string[]]$a) { $p = Start-Process $f $a -PassThru; if (-not $p.WaitForExit(40000)) { $p.Kill(); return 'завис' }; $p.ExitCode }
# Открывает программу и ждёт окно. Возвращает процесс.
function Open-App([string]$f) { $p = Start-Process $f -PassThru; $ok = Wait-For { $p.Refresh(); $p.HasExited -or $p.MainWindowHandle -ne 0 } 20; Is ($ok -and -not $p.HasExited -and $p.MainWindowTitle -eq 'Swipe') "окно открылось: $($p.MainWindowTitle)"; $p }
function Close-App($p) { Start-Sleep -Seconds 2; [void]$p.CloseMainWindow(); Is ($p.WaitForExit(8000)) 'закрылось без зависания' }

# Нажатия через специальные возможности Windows: мышь не занимают.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$ae = [Windows.Automation.AutomationElement]
function Get-Window($p) { [void](Wait-For { $p.Refresh(); $p.MainWindowHandle -ne 0 } 20); Start-Sleep -Milliseconds 700; $ae::FromHandle($p.MainWindowHandle) }
function Get-Element($w, [string]$id) { $w.FindFirst('Descendants', (New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty, $id))) }
function Read-Text($w, [string]$id) { try { (Get-Element $w $id).Current.Name } catch { '' } }
function Push-Button($w) { (Get-Element $w 'Yes').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }

if ((Test-Path $dir) -or (Test-Path $data) -or (Test-Path $key)) { Say 'Swipe уже установлен, проверку не начинаю.'; if ($Out) { $lines | Set-Content $Out -Encoding utf8 }; exit 2 }
$keep = $null; if (Test-Path $desk) { $keep = Join-Path ([IO.Path]::GetTempPath()) "swipe-lnk-$PID.lnk"; Copy-Item $desk $keep }
$old = Target $desk; $tmp = Join-Path ([IO.Path]::GetTempPath()) "swipe-portable-$PID"
try {
  Say 'Установка'
  Is ((Run $setup '/S') -eq 0) 'установщик завершился с кодом 0'
  Is ((Test-Path $exe) -and (Test-Path "$dir\Uninstall.exe")) $dir
  Is ((Target $desk) -eq $exe) 'ярлык на рабочем столе'; Is ((Target $menu) -eq $exe) 'ярлык в меню «Пуск»'
  $k = Get-ItemProperty $key; Is ($k.DisplayVersion -eq (Get-Item $exe).VersionInfo.ProductVersion -and $k.UninstallString -eq "`"$dir\Uninstall.exe`"") "есть в списке программ, версия $($k.DisplayVersion)"
  if ($old) { $was = Join-Path (Split-Path $old) 'data\protected.txt'; if (Test-Path $was) { Is ((Get-FileHash $was).Hash -eq (Get-FileHash "$data\protected.txt").Hash) 'защищённые папки перенесены из прежней копии' } }

  Say 'Запуск и обновление'
  $p = Open-App $exe; Is (Test-Path "$data\protected.txt") "память в профиле: $data"; Is (-not (Test-Path "$dir\data")) 'рядом с программой ничего не пишет'
  Start-Sleep -Seconds 2; Is ((Run $setup @('/S', '/nodesktop')) -eq 0) 'обновление поверх открытой программы'; Is ($p.WaitForExit(1000)) 'открытую программу установщик закрыл сам'
  $p = Open-App $exe; Close-App $p

  Say 'Удаление'
  Is ((Run "$dir\Uninstall.exe" '/S') -eq 0) 'удаление завершилось с кодом 0'
  Is (Wait-For { -not (Test-Path $dir) } 12) 'папки программы нет'; Is (-not (Test-Path $data)) 'памяти в профиле нет'
  Is (-not (Test-Path $desk) -and -not (Test-Path $menu)) 'ярлыков нет'; Is (-not (Test-Path $key)) 'в списке программ нет'

  Say 'Портативная версия'
  Expand-Archive (Join-Path $dist 'Swipe-portable.zip') $tmp
  Remove-Item "$tmp\Swipe\data\protected.txt" # программа создаст его заново: видно, куда она пишет
  $p = Open-App "$tmp\Swipe\Swipe.exe"; Close-App $p
  Is (Test-Path "$tmp\Swipe\data\protected.txt") 'память рядом с программой'
  Is (-not (Test-Path $data)) 'в профиле ничего не появилось'

  # На занятом компьютере чужой щелчок может свернуть окно и сорвать эту часть.
  Say 'Кнопками, как человек'
  $p = Start-Process $setup -PassThru; $w = Get-Window $p; Is ((Read-Text $w 'Title') -like 'Установить Swipe *') 'окно установки'
  Push-Button $w; Is (Wait-For { (Read-Text $w 'Title') -eq 'Готово' } 15) 'после «Установить» написано «Готово»'
  Push-Button $w; Is ($p.WaitForExit(5000)) '«Открыть Swipe» закрывает установщик'
  Is (Wait-For { Get-Process Swipe -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe -and $_.MainWindowHandle -ne 0 } } 15) 'и открывает программу'
  $p = Start-Process "$dir\Uninstall.exe" -PassThru; $w = Get-Window $p; Is ((Read-Text $w 'Title') -eq 'Удалить Swipe?') 'окно удаления'
  Push-Button $w; Is (Wait-For { (Read-Text $w 'Title') -eq 'Swipe удалён' } 15) 'после «Удалить» написано «Swipe удалён»'
  Start-Sleep -Seconds 4; Is (-not $p.HasExited -and (Read-Text $w 'Title') -eq 'Swipe удалён') 'окно само не закрывается'
  Push-Button $w; Is ($p.WaitForExit(5000)) '«Закрыть» закрывает'
  Is (Wait-For { -not (Test-Path $dir) } 12) 'папки программы нет'; Is (-not (Test-Path $data) -and -not (Test-Path $desk) -and -not (Test-Path $menu) -and -not (Test-Path $key)) 'памяти, ярлыков и записи в списке программ нет'
} catch { $script:bad++; Say "СБОЙ: $_" }
finally {
  if ($keep) { Copy-Item $keep $desk -Force; Remove-Item $keep; Is ((Target $desk) -eq $old) 'прежний ярлык на месте' }
  if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
  Say $(if ($script:bad) { "Итог: не прошло $script:bad" } else { 'Итог: всё прошло' })
  if ($Out) { $lines | Set-Content $Out -Encoding utf8 }
}
exit $(if ($script:bad) { 1 } else { 0 })
