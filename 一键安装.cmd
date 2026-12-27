@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "ERRORLEVEL="
set "OLDCP="
for /f "tokens=2 delims=:" %%C in ('chcp') do set "OLDCP=%%C"
chcp 65001 >nul
set "RESULT=1"
set "NoDefaultCurrentDirectoryInExePath=1"
set "VSCMD_SKIP_SENDTELEMETRY=1"
pushd "%~dp0" || goto badfolder
echo 海斗助手  ^|  请保持此窗口打开，完成后会提示你。
echo.
echo [1/3] 正在检查电脑上的工具…
for %%F in ("Desktop\build.cmd" "Desktop\App\build.py" "Desktop\README.md" "tools\prepare_gear.py" "tools\refresh.py") do if not exist "%%~F" goto incomplete
for %%P in (python.exe) do set "PY=%%~$PATH:P"
if not defined PY goto nopython
for %%P in ("%PY%") do if "%%~zP"=="0" goto nopython
"%PY%" -I -B -c "import sys; sys.exit(0 if sys.version_info >= (3,10) else 1)" >nul 2>&1
if not "%ERRORLEVEL%"=="0" goto nopython
if exist "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
if defined VSINSTALLDIR goto checkvs
if not exist "%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" goto novs
for /f "usebackq delims=" %%V in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -utf8 -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 Microsoft.Component.MSBuild -property installationPath`) do set "VSINSTALLDIR=%%V"
:checkvs
if not defined VSINSTALLDIR goto novs
"%PY%" -I -B -c "import os,sys,pathlib; p=pathlib.Path(os.environ['VSINSTALLDIR']); sys.exit(0 if p.is_absolute() and (p/'Common7/Tools/VsDevCmd.bat').is_file() and (p/'MSBuild/Current/Bin/Roslyn/csc.exe').is_file() and any(q.is_file() for q in p.glob('VC/Tools/MSVC/*/bin/Hostx64/x64/cl.exe')) else 1)" >nul 2>&1
if not "%ERRORLEVEL%"=="0" goto novs

if exist "cache\snapshot.json" goto cached
echo [2/3] 正在联网下载并校验固定版本的资料，首次准备可能需要几分钟…
"%PY%" -I -B tools\refresh.py --baseline >nul 2>&1
if not "%ERRORLEVEL%"=="0" goto downloadfailed
if not exist "cache\snapshot.json" goto downloadfailed
echo 正在准备可选的英雄技能图标…
if not exist "tools\prepare_skills.py" goto noskills
"%PY%" -I -B tools\prepare_skills.py --fetch >nul 2>&1
if not "%ERRORLEVEL%"=="0" goto noskills
goto make
:noskills
echo 技能图标未能准备好，继续安装。头像识别和手选英雄仍可使用。
goto make
:cached
echo [2/3] 已找到本地资料，本次不下载。
:make
echo [3/3] 正在生成并检查海斗助手，请稍候…
call Desktop\build.cmd >nul 2>&1
if not "%ERRORLEVEL%"=="0" goto buildfailed
if not exist "Desktop\out\海斗助手.exe" goto buildfailed
echo.
echo 安装成功！打开 Desktop\out 文件夹，双击「海斗助手.exe」即可使用。
echo 下次直接打开程序就行。请保留整个 out 文件夹。
if exist "Desktop\out\assets\skills.bin" goto installed
echo 当前使用头像识别和手选英雄。要加上技能识别，请联网后在本目录运行以下命令。
echo python -I -B tools\prepare_skills.py --fetch
echo 完成后再双击「一键安装.cmd」。
:installed
set "RESULT=0"
goto finish

:incomplete
echo 文件不完整。请把下载的压缩包全部解压，再双击「一键安装.cmd」。
goto finish
:nopython
echo 需要 Python 3.10 或更高版本。请先安装并勾选 Add Python to PATH，再双击此文件。
goto finish
:novs
echo 缺少 Visual Studio 的 C++ 编译工具。请在 Visual Studio Installer 中安装或修改 Build Tools。
echo 勾选「使用 C++ 的桌面开发」，保留 MSVC x64 工具和 Windows SDK。完成后再次双击此文件。
goto finish
:downloadfailed
echo 资料下载或校验失败，安装已停止。请检查网络和文件夹写入权限后重试。
goto finish
:buildfailed
echo 安装未完成。请先关闭旧版助手，确认资料完整、文件夹可写，并检查是否已安装 Windows SDK。
echo 请将压缩包重新解压到新的文件夹，再双击「一键安装.cmd」。不要运行未完成的程序。
:finish
popd
goto done
:badfolder
echo 无法进入安装目录。请先将所有文件解压到可写的本地文件夹。
:done
echo.
echo 按任意键关闭窗口。
pause >nul
if defined OLDCP chcp %OLDCP% >nul
exit /b %RESULT%
