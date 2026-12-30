# Starts the program as a double click, a terminal and a script do, and looks which face it shows.
param([Parameter(Mandatory)][string]$Program, [Parameter(Mandatory)][string]$Model)
$ErrorActionPreference = 'Stop'
$Program = (Resolve-Path $Program).Path; $Model = (Resolve-Path $Model).Path
$name = [IO.Path]::GetFileNameWithoutExtension($Program)
foreach ($v in 'TERM', 'MSYSTEM', 'WT_SESSION', 'SSH_CONNECTION') { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }

function Look([string]$what, [string]$expected) {
    $seen = 'nothing'
    foreach ($i in 1..40) {
        Start-Sleep -Milliseconds 500
        $p = Get-Process $name -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $p) { continue }
        $window = @($p.Modules | Where-Object ModuleName -like 'libSkiaSharp*').Count -gt 0
        if ($window -and $p.MainWindowTitle -like '*LibreSolvE*') { $seen = 'window app'; break }
        if (-not $window -and $i -ge 14) { $seen = 'terminal app'; break }
    }
    Get-Process $name -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Write-Host "$what -> $seen"
    if ($seen -ne $expected) { throw "$what should open the $expected, not the $seen." }
}

# ShellExecute is what Explorer calls for a double click.
Start-Process $Program;                                   Look 'double click' 'window app'
Start-Process $Program -ArgumentList "`"$Model`"";        Look 'model dropped on the program' 'window app'
Start-Process explorer.exe -ArgumentList "`"$Program`"";  Look 'opened by Explorer' 'window app'
Start-Process cmd.exe -ArgumentList '/k', "`"$Program`""; Look 'typed in a terminal' 'terminal app'
Start-Process cmd.exe -ArgumentList '/k', "`"`"$Program`" --gui`""; Look 'typed in a terminal with --gui' 'window app'
Start-Process $Program -ArgumentList '--tui';             Look 'shortcut with --tui' 'terminal app'
Get-Process cmd -ErrorAction SilentlyContinue | Where-Object { $_.StartTime -gt (Get-Date).AddMinutes(-5) -and $_.Id -ne $PID -and $_.MainWindowHandle -ne 0 } | Stop-Process -Force -ErrorAction SilentlyContinue

$text = & $Program $Model | Out-String
if ($LASTEXITCODE -ne 0 -or $text -notmatch 'SOLVED') { throw "The model was not solved: $text" }
$text = & $Program | Out-String
if ($LASTEXITCODE -ne 0 -or $text -notmatch 'Usage:') { throw "A script without arguments should get the help: $text" }
Write-Host 'scripts solve and get help'
