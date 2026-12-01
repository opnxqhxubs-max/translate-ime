@echo off
rem Sets up the MSVC v143 (14.4x) toolset from Visual Studio 2026 for the given architecture.
rem Usage: call vcvars143.bat x64 | x86
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -prerelease -products * -requires Microsoft.VisualStudio.Component.VC.14.44.17.14.x86.x64 -property installationPath`) do set "VS_ROOT=%%i"
if not defined VS_ROOT (
  echo Visual Studio with the MSVC v143 14.44 toolset was not found.
  exit /b 1
)
rem vcvarsall's helper scripts call vswhere by name
set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
set "VC_ARCH=%~1"
if /i "%VC_ARCH%"=="x86" set "VC_ARCH=x64_x86"
call "%VS_ROOT%\VC\Auxiliary\Build\vcvarsall.bat" %VC_ARCH% -vcvars_ver=14.4 >nul
if errorlevel 1 exit /b 1
