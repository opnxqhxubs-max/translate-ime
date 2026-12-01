@echo off
rem Builds ime-selftest.exe against the x64 WeaselIPC.lib from tools\build-weasel.bat.
setlocal
set NoDefaultCurrentDirectoryInExePath=
set HERE=%~dp0
set WEASEL=%HERE%..\..\weasel
call "%HERE%..\vcvars143-x64.bat" >nul || exit /b 1
cd /d "%HERE%"
cl /nologo /EHsc /MT /O2 /std:c++17 /utf-8 /DUNICODE /D_UNICODE /W3 ^
  /I"%WEASEL%\include" /I"%WEASEL%\deps\boost_1_84_0" ^
  ime-selftest.cpp /Fe:ime-selftest.exe /Fo:%TEMP%\ ^
  /link /LIBPATH:"%WEASEL%\msbuild\Release\x64" /LIBPATH:"%WEASEL%\deps\boost_1_84_0\stage\lib" ^
  WeaselIPC.lib user32.lib advapi32.lib shell32.lib
