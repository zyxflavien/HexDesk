@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "VSCMD_SKIP_SENDTELEMETRY=1"
set "VSROOT=%VSINSTALLDIR%"
if not defined VSROOT (
    for /f "usebackq delims=" %%V in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 Microsoft.Component.MSBuild -property installationPath`) do set "VSROOT=%%V"
)
if not defined VSROOT goto novs
if not exist "%VSROOT%\Common7\Tools\VsDevCmd.bat" goto novs
if /i "%VSCMD_ARG_TGT_ARCH%"=="x64" if defined VCToolsInstallDir if defined VSINSTALLDIR goto compile
rem VsDevCmd initializes VSINSTALLDIR with the trailing separator it expects.
set "VSINSTALLDIR="
call "%VSROOT%\Common7\Tools\VsDevCmd.bat" -no_logo -arch=x64 -host_arch=x64
if errorlevel 1 goto failed
:compile
python -I -B App\build.py
if errorlevel 1 goto failed
popd
exit /b 0
:novs
echo Visual Studio with C++ x64 and MSBuild was not found. Set VSINSTALLDIR to the installation root. 1>&2
:failed
popd
exit /b 1
