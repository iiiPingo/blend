@echo off
rem Builds Blend in Release mode. Output: build\Blend.exe, log: build-log.txt
rem Tries, in order: dotnet build (needs .NET SDK), MSBuild, then csc.exe from Visual Studio Build Tools.
setlocal EnableDelayedExpansion
cd /d "%~dp0"
set "ROOT=%~dp0"
set "OUT=%ROOT%build"
set "LOG=%ROOT%build-log.txt"
set "PF86=%ProgramFiles(x86)%"
if not exist "%OUT%" mkdir "%OUT%"
if exist "%OUT%\Blend.exe" del /q "%OUT%\Blend.exe"
echo Blend build started %date% %time% > "%LOG%"
echo Building Blend, please wait...

rem ---------------------------------------------------------------- 1. dotnet build
set "HASSDK="
where dotnet >nul 2>&1
if not errorlevel 1 for /f "delims=" %%s in ('dotnet --list-sdks 2^>nul') do set "HASSDK=1"
if defined HASSDK (
  echo [1] dotnet build >> "%LOG%"
  dotnet build src -c Release -o "%OUT%" >> "%LOG%" 2>&1
  if not errorlevel 1 if exist "%OUT%\Blend.exe" goto ok
  echo dotnet build failed, trying the next method >> "%LOG%"
) else (
  echo [1] skipped: no .NET SDK installed >> "%LOG%"
)

rem ---------------------------------------------------------------- find Visual Studio / Build Tools
set "VSWHERE=!PF86!\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "!VSWHERE!" (
  echo vswhere.exe not found, so no Visual Studio Build Tools >> "%LOG%"
  goto fail
)
set "VSDIR="
pushd "!PF86!\Microsoft Visual Studio\Installer"
for /f "usebackq delims=" %%i in (`vswhere.exe -latest -products * -property installationPath`) do set "VSDIR=%%i"
popd
if not defined VSDIR (
  echo No Visual Studio or Build Tools installation found >> "%LOG%"
  goto fail
)
echo Visual Studio folder: !VSDIR! >> "%LOG%"

rem ---------------------------------------------------------------- 2. MSBuild
set "MSB=!VSDIR!\MSBuild\Current\Bin\MSBuild.exe"
if exist "!MSB!" (
  echo [2] MSBuild >> "%LOG%"
  "!MSB!" "src\Blend.csproj" /restore /nologo /v:minimal /p:Configuration=Release "/p:OutDir=%OUT%\\" >> "%LOG%" 2>&1
  if not errorlevel 1 if exist "%OUT%\Blend.exe" goto ok
  echo MSBuild failed, trying csc.exe >> "%LOG%"
)

rem ---------------------------------------------------------------- 3. csc.exe (Roslyn) directly
set "CSC=!VSDIR!\MSBuild\Current\Bin\Roslyn\csc.exe"
if not exist "!CSC!" (
  echo csc.exe not found at !CSC! >> "%LOG%"
  goto fail
)
echo [3] csc.exe >> "%LOG%"

set "REF="
for %%v in (v4.8.1 v4.8 v4.7.2) do (
  if not defined REF if exist "!PF86!\Reference Assemblies\Microsoft\Framework\.NETFramework\%%v\System.Windows.Forms.dll" set "REF=!PF86!\Reference Assemblies\Microsoft\Framework\.NETFramework\%%v"
)
if not defined REF set "REF=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
echo Framework references: !REF! >> "%LOG%"

set "VER=1.2.0-beta"
for /f "tokens=3 delims=<>" %%v in ('findstr /c:"<Version>" "src\Blend.csproj"') do set "VER=%%v"
set "AVER="
for /f "tokens=3 delims=<>" %%v in ('findstr /c:"<AssemblyVersion>" "src\Blend.csproj"') do set "AVER=%%v"
set "FVER="
for /f "tokens=3 delims=<>" %%v in ('findstr /c:"<FileVersion>" "src\Blend.csproj"') do set "FVER=%%v"
set "IVER="
for /f "tokens=3 delims=<>" %%v in ('findstr /c:"<InformationalVersion>" "src\Blend.csproj"') do set "IVER=%%v"
for /f "tokens=1 delims=-" %%n in ("!VER!") do set "NUMVER=%%n"
if not defined AVER set "AVER=!NUMVER!.0"
if not defined FVER set "FVER=!NUMVER!.0"
if not defined IVER set "IVER=!VER!"
echo Version: !IVER! ^(assembly !AVER!, file !FVER!^) >> "%LOG%"

set "TMPD=%ROOT%build\tmp"
if not exist "!TMPD!" mkdir "!TMPD!"
set "AI=!TMPD!\AssemblyInfo.g.cs"
> "!AI!" echo [assembly: System.Reflection.AssemblyTitle("Blend")]
>>"!AI!" echo [assembly: System.Reflection.AssemblyCopyright("Copyright (c) 2026 Anas (iiiPingo)")]
>>"!AI!" echo [assembly: System.Reflection.AssemblyProduct("Blend")]
>>"!AI!" echo [assembly: System.Reflection.AssemblyDescription("Blend - video player")]
>>"!AI!" echo [assembly: System.Reflection.AssemblyVersion("!AVER!")]
>>"!AI!" echo [assembly: System.Reflection.AssemblyFileVersion("!FVER!")]
>>"!AI!" echo [assembly: System.Reflection.AssemblyInformationalVersion("!IVER!")]

set "RSP=!TMPD!\blend.rsp"
> "!RSP!" echo /noconfig /nostdlib+ /nologo /target:winexe /langversion:latest /optimize+ /debug- /platform:anycpu /utf8output
>>"!RSP!" echo /define:TRACE;RELEASE;NETFRAMEWORK;NET48;NET48_OR_GREATER;NET47_OR_GREATER;NET46_OR_GREATER;NET45_OR_GREATER;NET40_OR_GREATER
>>"!RSP!" echo /out:"%OUT%\Blend.exe"
>>"!RSP!" echo /win32icon:"%ROOT%src\blend.ico"
>>"!RSP!" echo /win32manifest:"%ROOT%src\app.manifest"
>>"!RSP!" echo /resource:"%ROOT%src\fonts\Lexend-Medium.ttf",fonts.Lexend-Medium.ttf
>>"!RSP!" echo /resource:"%ROOT%src\fonts\Lexend-Bold.ttf",fonts.Lexend-Bold.ttf
>>"!RSP!" echo /resource:"%ROOT%src\fonts\NotoSansArabic-Medium.ttf",fonts.NotoSansArabic-Medium.ttf
>>"!RSP!" echo /resource:"%ROOT%src\fonts\NotoSansArabic-Bold.ttf",fonts.NotoSansArabic-Bold.ttf
for %%a in (mscorlib System System.Core System.Data System.Drawing System.IO.Compression System.IO.Compression.FileSystem System.Numerics System.Runtime.Serialization System.Xml System.Xml.Linq System.Windows.Forms System.Security System.Net.Http Microsoft.CSharp) do (
  if exist "!REF!\%%a.dll" >>"!RSP!" echo /reference:"!REF!\%%a.dll"
)
>>"!RSP!" echo "!AI!"
for /r "%ROOT%src" %%f in (*.cs) do (
  set "P=%%f"
  if "!P:\obj\=!"=="!P!" if "!P:\bin\=!"=="!P!" >>"!RSP!" echo "%%f"
)

"!CSC!" @"!RSP!" >> "%LOG%" 2>&1
if errorlevel 1 goto fail
if not exist "%OUT%\Blend.exe" goto fail
rmdir /s /q "!TMPD!" >nul 2>&1

:ok
echo. >> "%LOG%"
echo BUILD OK: %OUT%\Blend.exe >> "%LOG%"
echo.
echo BUILD OK: %OUT%\Blend.exe
echo Log: %LOG%
echo.
pause
exit /b 0

:fail
echo. >> "%LOG%"
echo BUILD FAILED >> "%LOG%"
echo.
echo BUILD FAILED. Details are in: %LOG%
echo.
pause
exit /b 1
