@echo off
rem Iron Engine command line: `iron <command> [args]`. Every command prints one JSON envelope on stdout;
rem run `iron help` (or `iron help --json` for the machine-readable schema).
rem
rem Finds the engine in this order: %IRON_ENGINE%, an iron-engine console binary next to this script,
rem then the newest editor build in a source tree (misc\iron\cli -> ..\..\..\bin\). The engine always runs silently.
setlocal EnableExtensions
set "IRON_EXE=%IRON_ENGINE%"
rem ZEN_ENGINE is the variable of the earlier Zen builds; it is still honoured (compatibility).
if not defined IRON_EXE set "IRON_EXE=%ZEN_ENGINE%"
if not defined IRON_EXE if exist "%~dp0iron-engine.console.exe" set "IRON_EXE=%~dp0iron-engine.console.exe"
if not defined IRON_EXE if exist "%~dp0iron-engine.exe" set "IRON_EXE=%~dp0iron-engine.exe"
if not defined IRON_EXE for /f "delims=" %%F in ('dir /b /o-d "%~dp0..\..\..\bin\iron.windows.editor.*.console.exe" 2^>nul') do if not defined IRON_EXE set "IRON_EXE=%~dp0..\..\..\bin\%%F"
if not defined IRON_EXE (
  echo {"ok":false,"command":"","result":null,"error":{"code":"unavailable","message":"Iron Engine not found: set IRON_ENGINE to the iron-engine console binary","exit_code":5}}
  exit /b 5
)
"%IRON_EXE%" --headless --audio-driver Dummy --cli %*
exit /b %ERRORLEVEL%
