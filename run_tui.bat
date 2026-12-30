@echo off
setlocal enabledelayedexpansion

REM --- Run the TUI interface ---
dotnet run --project LibreSolvE.CLI\LibreSolvE.CLI.csproj -- --tui %*
exit /b %errorlevel%
