@echo off
setlocal
set "vswhere=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq tokens=*" %%v in (`"%vswhere%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%v"
if not defined vs exit /b 1
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
if not exist "%~1" mkdir "%~1"
pushd "%~1"
cl /nologo /std:c++17 /O2 /MT /EHsc /LD /utf-8 "%~dp0Movie.cpp" /link /OUT:LayerWatch.Video.dll /Brepro mfplat.lib mfreadwrite.lib mfuuid.lib ole32.lib
set "result=%errorlevel%"
popd
exit /b %result%
