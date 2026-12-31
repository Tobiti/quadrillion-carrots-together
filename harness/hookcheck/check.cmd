@echo off
rem Checks the hooks of build\version.dll (src\proxy\build.cmd) without starting the game, above all what happens when a
rem hooked method of the game fails. Usage: check.cmd <dotnet.exe> [game dir]
setlocal
set "ROOT=%~dp0..\.."
set "OUT=%ROOT%\build\hookcheck"
if not exist "%ROOT%\build\version.dll" (echo build\version.dll is missing & exit /b 1)
set "PATH=%PATH%;%ProgramFiles(x86)%\Microsoft Visual Studio\Installer"
for /f "usebackq delims=" %%i in (`vswhere.exe -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VS=%%i"
call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
if not exist "%OUT%" mkdir "%OUT%"
rem /EHs: like IL2CPP's code, functions with C names throw too.
cl /nologo /O2 /Ob0 /EHs /MT /W3 /std:c++17 /Fo"%OUT%\\" "%~dp0game.cpp" /link /OPT:NOICF /OUT:"%OUT%\game.exe" /IMPLIB:"%OUT%\game.lib" || exit /b 1
set Platform=
"%~1" publish "%~dp0hookcheck.csproj" -c Release -o "%OUT%\bin" --nologo -v m || exit /b 1
"%OUT%\game.exe" "%ROOT%\build\version.dll" "%OUT%\bin\hooks.dll" %2
