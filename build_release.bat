@echo off
:: Builds FHUCDownloader into dist\ (needs the .NET 10 SDK):
::   dist\small\FHUCDownloader.exe       ~17 MB, needs the .NET 10 Desktop Runtime
::   dist\standalone\FHUCDownloader.exe  ~59 MB, runs on any Windows 10/11 x64
:: and copies the patch (FHUnchained_Steam70737.7z + .sha256) next to each exe: share the whole folder.
::
:: Usage: build_release.bat              both
::        build_release.bat small        only the small one
::        build_release.bat standalone   only the standalone one
::        build_release.bat both ci      without questions and windows (the workflow on GitHub, release.py)
setlocal
set "WHAT=%~1"
if "%WHAT%"=="" set "WHAT=both"
set "ASK=pause"
if /i "%~2"=="ci" set "ASK=rem"
if /i not "%WHAT%"=="both" if /i not "%WHAT%"=="small" if /i not "%WHAT%"=="standalone" (
    echo Usage: %~nx0 [both ^| small ^| standalone]
    %ASK%
    exit /b 1
)

:: .NET 10 SDK installed?
set "SDK="
for /f "tokens=1" %%v in ('dotnet --list-sdks 2^>nul ^| findstr /b "10."') do set "SDK=%%v"
if not defined SDK (
    echo The .NET 10 SDK is not installed.
    echo Get it from https://dotnet.microsoft.com/download/dotnet/10.0 ^(SDK, x64^), then run this again.
    %ASK%
    exit /b 1
)
echo Using .NET SDK %SDK%

:: a running copy locks the exe
tasklist /fi "imagename eq FHUCDownloader.exe" 2>nul | find /i "FHUCDownloader.exe" >nul
if not errorlevel 1 (
    echo FHUCDownloader is running. Close it first, then run this again.
    %ASK%
    exit /b 1
)

cd /d "%~dp0FHUCDownloader"

if /i not "%WHAT%"=="standalone" (
    if exist "..\dist\small" rmdir /s /q "..\dist\small"
    echo.
    echo === small ^(needs the .NET 10 Desktop Runtime^) ===
    dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o ..\dist\small -nologo
    if errorlevel 1 goto :fail
)
if /i not "%WHAT%"=="small" (
    if exist "..\dist\standalone" rmdir /s /q "..\dist\standalone"
    echo.
    echo === standalone ===
    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o ..\dist\standalone -nologo
    if errorlevel 1 goto :fail
)

:: the patch ships next to the exe (made by tools\pack_release.py of the FHUnchained repo, two folders above this one)
set "PKG=%~dp0..\..\FHUnchained_Steam70737.7z"
echo.
if exist "%PKG%" (
    for %%D in (small standalone) do if exist "..\dist\%%D\FHUCDownloader.exe" (
        copy /y "%PKG%" "..\dist\%%D\" >nul
        if exist "%PKG%.sha256" copy /y "%PKG%.sha256" "..\dist\%%D\" >nul
    )
    echo Copied FHUnchained_Steam70737.7z next to the exe.
) else (
    echo WARNING: FHUnchained_Steam70737.7z not found two folders above this one.
    echo          Build it with: python tools\pack_release.py, in the FHUnchained repo
)

echo.
echo Done:
if exist "..\dist\small\FHUCDownloader.exe" for %%F in ("..\dist\small\FHUCDownloader.exe") do echo   dist\small\FHUCDownloader.exe       %%~zF bytes
if exist "..\dist\standalone\FHUCDownloader.exe" for %%F in ("..\dist\standalone\FHUCDownloader.exe") do echo   dist\standalone\FHUCDownloader.exe  %%~zF bytes
if /i not "%~2"=="ci" start "" explorer "%~dp0dist"
%ASK%
exit /b 0

:fail
echo.
echo BUILD FAILED (see the messages above)
%ASK%
exit /b 1
