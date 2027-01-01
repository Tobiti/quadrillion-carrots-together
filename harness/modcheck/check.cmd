@echo off
rem Checks the mod loader without the game. Usage: check.cmd <dotnet.exe>
rem Its scratch folder is in TEMP because plain Windows calls in a mod stop at 260 characters. Each run has its own.
setlocal
set "ROOT=%~dp0..\.."
set "OUT=%ROOT%\build\modcheck"
call "%ROOT%\examples\build.cmd" hello HelloCarrots || exit /b 1
set "PATH=%PATH%;%ProgramFiles(x86)%\Microsoft Visual Studio\Installer"
for /f "usebackq delims=" %%i in (`vswhere.exe -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%OUT%" mkdir "%OUT%"
cl /nologo /O2 /MT /W3 /LD /Fo"%OUT%\\" "%~dp0testmod.c" /link /OUT:"%OUT%\testmod.dll" /IMPLIB:"%OUT%\testmod.lib" || exit /b 1
set Platform=
"%~1" publish "%~dp0modcheck.csproj" -c Release -o "%OUT%\bin" --nologo -v m || exit /b 1
set "SCRATCH=%TEMP%\qcmp-modcheck-%RANDOM%"
"%OUT%\bin\modcheck.exe" "%OUT%\testmod.dll" "%ROOT%\build\examples\HelloCarrots.zip" "%SCRATCH%"
set RC=%ERRORLEVEL%
if exist "%SCRATCH%" rd /s /q "%SCRATCH%"
exit /b %RC%
