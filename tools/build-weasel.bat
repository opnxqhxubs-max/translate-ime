@echo off
rem Builds the weasel fork with Visual Studio 2026 + MSVC v143 (14.4x).
rem Usage: tools\build-weasel.bat [boost] [weasel] [installer] [rebuild] [debug]
rem   boost      build the Boost static libs (once; slow)
rem   weasel     build x64 + Win32 (default when nothing else is given)
rem   installer  also pack output\archives\translate-ime-*-installer.exe with the portable NSIS 3.11 in weasel\deps (3.08 lacks AtLeastWin11)
setlocal
rem build.bat (and Boost's bootstrap/b2) run tools from the current directory by bare name.
set "NoDefaultCurrentDirectoryInExePath="
set "TOOLS=%~dp0"
pushd "%TOOLS%..\weasel" || exit /b 1
set "WEASEL=%CD%"

call "%TOOLS%vcvars143.bat" x64 || goto :fail
rem vcvarsall may change the current directory; build.bat needs to run from the weasel root
cd /d "%WEASEL%"
for /f "delims=" %%i in ('where cl') do (set "CL_EXE=%%i" & goto :got_cl)
:got_cl

rem Boost 1.84's b2 does not know VS 2026, so describe msvc-14.3 by hand: one setup script per architecture.
if not defined BOOST_ROOT set "BOOST_ROOT=%WEASEL%\deps\boost_1_84_0"
set "BOOST_BUILD_USER_CONFIG=%WEASEL%\deps\boost-user-config.jam"
set "J_CL=%CL_EXE:\=/%"
set "J_TOOLS=%TOOLS:\=/%"
> "%BOOST_BUILD_USER_CONFIG%" (
  echo using msvc : 14.3 : "%J_CL%" :
  echo     ^<setup-amd64^>"%J_TOOLS%vcvars143-x64.bat"
  echo     ^<setup-i386^>"%J_TOOLS%vcvars143-x86.bat" ;
)

rem Boost's bootstrap can't detect VS 2026 either; "msvc" = use the compiler already set up in this shell.
if exist "%BOOST_ROOT%\bootstrap.bat" if not exist "%BOOST_ROOT%\b2.exe" (
  pushd "%BOOST_ROOT%"
  call bootstrap.bat msvc
  popd
  cd /d "%WEASEL%"
)

set want_installer=0
set "args="
:parse
if "%~1"=="" goto :parsed
if /i "%~1"=="installer" (set want_installer=1) else (set "args=%args% %~1")
shift
goto :parse
:parsed

rem build.bat's own "installer" step expects NSIS under Program Files; we pack it ourselves below.
call build.bat %args%
if errorlevel 1 goto :fail
if %want_installer%==1 call :installer || goto :fail
popd
exit /b 0

:installer
rem Same version numbers build.bat uses for a non-release build.
set WEASEL_VERSION=0.17.4
set WEASEL_BUILD=0
for /f %%i in ('git tag -l %WEASEL_VERSION%') do for /f %%n in ('git rev-list %WEASEL_VERSION%..HEAD --count') do set WEASEL_BUILD=%%n
for /f %%i in ('git rev-parse --short HEAD') do set PRODUCT_VERSION=%WEASEL_VERSION%.%WEASEL_BUILD%.%%i
"%WEASEL%\deps\nsis-3.11\makensis.exe" /V2 /DWEASEL_VERSION=%WEASEL_VERSION% /DWEASEL_BUILD=%WEASEL_BUILD% /DPRODUCT_VERSION=%PRODUCT_VERSION% output\install.nsi
exit /b %errorlevel%

:fail
echo build-weasel failed.
popd
exit /b 1
