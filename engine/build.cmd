@echo off
setlocal
cd /d "%~dp0"
if not exist out mkdir out
set VS=
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VS=%%i
if not defined VS echo Visual Studio Build Tools with C++ not found & exit /b 1
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul 2>nul || exit /b 1
set LIBS=mmdevapi.lib d3d11.lib dxgi.lib mfplat.lib mf.lib mfreadwrite.lib mfuuid.lib ole32.lib oleaut32.lib windowscodecs.lib avrt.lib winmm.lib runtimeobject.lib propsys.lib user32.lib gdi32.lib
cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /utf-8 /DUNICODE /D_UNICODE /LD engine.cpp /Fo:out\ /Fe:out\sakura_clip_engine.dll /link %LIBS% || exit /b 1
if exist ..\test\probe.cpp cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /utf-8 /DUNICODE /D_UNICODE ..\test\probe.cpp /Fo:out\ /Fe:out\probe.exe /link %LIBS% || exit /b 1
if exist ..\test\fullscreen.cpp cl /nologo /std:c++20 /EHsc /O2 /MT /W3 /utf-8 /DUNICODE /D_UNICODE ..\test\fullscreen.cpp /Fo:out\ /Fe:out\fullscreen.exe /link %LIBS% shell32.lib || exit /b 1
echo BUILD OK
