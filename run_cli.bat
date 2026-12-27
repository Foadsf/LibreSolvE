@echo off
setlocal enabledelayedexpansion

if "%~1"=="" goto :usage
dotnet run -c Release --project LibreSolvE.CLI\LibreSolvE.CLI.csproj -- %*
exit /b %errorlevel%

:usage
echo Usage: run_cli.bat ^<input_file.lse^> [options]
echo   --solver HybridNewton^|LevenbergMarquardt^|NelderMead
echo   --blocks   --formatted   --parametric "Var=a..b:N"   --json
exit /b 1
