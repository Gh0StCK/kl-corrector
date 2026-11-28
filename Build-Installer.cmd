@echo off
setlocal EnableExtensions

cd /d "%~dp0"
if errorlevel 1 goto location_error

if /i "%~1"=="--help" goto help
if /i "%~1"=="--check" goto check

set "LS_PAUSE=1"
if /i "%~1"=="--no-pause" set "LS_PAUSE="

call :check_requirements
if errorlevel 1 goto failed

echo.
echo [1/2] Running the product quality gate...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\tools\Test-ProductQuality.ps1"
set "LS_EXIT_CODE=%ERRORLEVEL%"
if not "%LS_EXIT_CODE%"=="0" goto failed

echo.
echo [2/2] Building the self-contained installer...
powershell.exe -NoProfile -ExecutionPolicy Bypass -File ".\tools\Build-TestInstaller.ps1"
set "LS_EXIT_CODE=%ERRORLEVEL%"
if not "%LS_EXIT_CODE%"=="0" goto failed

echo.
echo Installer build completed successfully.
echo Output directory:
echo %CD%\artifacts\installer
goto finish

:check
call :check_requirements
if errorlevel 1 exit /b 1
echo Installer build requirements are available.
exit /b 0

:check_requirements
if not exist ".\tools\Test-ProductQuality.ps1" (
    echo ERROR: tools\Test-ProductQuality.ps1 was not found.
    exit /b 1
)
if not exist ".\tools\Build-TestInstaller.ps1" (
    echo ERROR: tools\Build-TestInstaller.ps1 was not found.
    exit /b 1
)
where powershell.exe >nul 2>nul
if errorlevel 1 (
    echo ERROR: Windows PowerShell was not found.
    exit /b 1
)
where dotnet.exe >nul 2>nul
if errorlevel 1 (
    echo ERROR: .NET SDK was not found.
    exit /b 1
)
if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" exit /b 0
if exist "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" exit /b 0
if exist "C:\Program Files\Inno Setup 6\ISCC.exe" exit /b 0
echo ERROR: Inno Setup 6 compiler was not found.
exit /b 1

:location_error
set "LS_EXIT_CODE=1"
echo ERROR: The project directory could not be opened.
goto failed

:failed
if not defined LS_EXIT_CODE set "LS_EXIT_CODE=1"
echo.
echo Installer build failed. Review the error above.

:finish
if defined LS_PAUSE pause
exit /b %LS_EXIT_CODE%

:help
echo Build-Installer.cmd
echo.
echo Double-click the file to verify the project and build the installer.
echo Output: artifacts\installer
echo.
echo Options:
echo   --check      Check required local tools without building.
echo   --no-pause   Build without waiting for a key at the end.
exit /b 0
