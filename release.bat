@echo off
rem Builds publish\NSF2NES-<version>-win-x64.zip and -win-x86.zip for GitHub Releases.
rem
rem   release.bat 1.0.0
rem
rem Double-click to be asked for the version.
rem Needs the .NET 10 SDK, git, 64-bit cc65 in .\cc65 and 32-bit cc65 in .\cc65-x86.
rem The exes are self-contained.

setlocal
pushd "%~dp0"

set "VERSION=%~1"
set "INTERACTIVE="
if not defined VERSION (
    set "INTERACTIVE=1"
    set /p "VERSION=Version (e.g. 1.0.0): "
)
echo %VERSION%| findstr /r "^[0-9][0-9]*\.[0-9][0-9]*\.[0-9][0-9]*[-0-9A-Za-z.]*$" >nul
if errorlevel 1 (
    echo Bad version "%VERSION%", expected something like 1.0.0
    goto :fail
)

set "BUILD=publish\build"

for %%D in (cc65 cc65-x86) do for %%T in (ca65 ld65) do if not exist "%%D\bin\%%T.exe" (
    echo %%D\bin\%%T.exe not found, see README.md "Building"
    goto :fail
)

dotnet test nsf_converter\NSF2NES.Core.Tests -c Release || goto :fail

set "ARCH=x64"
set "CC65=cc65"
call :package || goto :fail

set "ARCH=x86"
set "CC65=cc65-x86"
call :package || goto :fail

echo.
echo Built in %CD%\publish:
echo   NSF2NES-%VERSION%-win-x64.zip
echo   NSF2NES-%VERSION%-win-x86.zip
popd
if defined INTERACTIVE pause
exit /b 0

:fail
echo.
echo Release build failed.
popd
if defined INTERACTIVE pause
exit /b 1

rem Builds publish\NSF2NES-%VERSION%-win-%ARCH%.zip with the tools from %CC65%.
rem The app finds nes_player\ and cc65\ next to the exe (RepoLayout.cs).
:package
set "NAME=NSF2NES-%VERSION%-win-%ARCH%"
set "STAGE=publish\%NAME%"
set "ZIP=publish\%NAME%.zip"
if exist "%STAGE%" rmdir /s /q "%STAGE%"
if exist "%BUILD%" rmdir /s /q "%BUILD%"
if exist "%ZIP%" del "%ZIP%"
mkdir "%STAGE%\cc65\bin" "%BUILD%" || exit /b 1

dotnet publish nsf_converter\NSF2NES.Gui -c Release -r win-%ARCH% --self-contained ^
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=true -p:DebugType=none ^
    -p:Version=%VERSION% -o "%BUILD%" || exit /b 1
copy /y "%BUILD%\NSF2NES.Gui.exe" "%STAGE%\nsf2nes.exe" >nul || exit /b 1

rem Tracked files only: nes_player\ also holds generated files with song data.
git ls-files nes_player/core nes_player/mappers nes_player/res > "%BUILD%\files.txt" || exit /b 1
for /f "usebackq delims=" %%F in ("%BUILD%\files.txt") do call :add "%%F" || exit /b 1
for %%F in (README.md LICENSE) do call :add "%%F" || exit /b 1
for %%T in (ca65 ld65) do copy /y "%CC65%\bin\%%T.exe" "%STAGE%\cc65\bin" >nul || exit /b 1

> "%STAGE%\cc65\README.txt" echo ca65 and ld65 are part of cc65 (https://cc65.github.io), distributed
>> "%STAGE%\cc65\README.txt" echo unmodified under the zlib license (https://github.com/cc65/cc65/blob/master/LICENSE).

rem Windows' own tar writes zip; a GNU tar from PATH would not.
"%SystemRoot%\System32\tar.exe" -a -c -f "%ZIP%" -C publish "%NAME%" || exit /b 1
rmdir /s /q "%BUILD%"
exit /b 0

rem Copies a repo-relative file into the staging folder, keeping its path.
:add
set "REL=%~1"
set "REL=%REL:/=\%"
for %%D in ("%STAGE%\%REL%") do if not exist "%%~dpD" mkdir "%%~dpD"
copy /y "%REL%" "%STAGE%\%REL%" >nul
exit /b %errorlevel%
