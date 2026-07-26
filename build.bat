@echo off
REM Build script: publica exe standalone versionado.
REM Uso: build.bat [win-x64^|win-arm64]
setlocal

set "RID=%~1"
if not defined RID set "RID=win-x64"
if /I not "%RID%"=="win-x64" if /I not "%RID%"=="win-arm64" (
    echo RID invalido: %RID%. Use win-x64 ou win-arm64.
    endlocal
    exit /b 2
)

pushd "%~dp0"
set "CAPTURE=%TEMP%\smin-event-viewer-%RANDOM%-%RANDOM%.tmp"
set "VERSION="
dotnet msbuild src\EvtxViewer\EvtxViewer.csproj -nologo -getProperty:Version > "%CAPTURE%"
if errorlevel 1 goto :fail
for /f "usebackq delims=" %%V in ("%CAPTURE%") do set "VERSION=%%V"
del "%CAPTURE%"
if not defined VERSION (
    echo Nao foi possivel ler Version do EvtxViewer.csproj.
    goto :fail
)

set "BUILD_LABEL=%VERSION%"
for /f "delims=" %%S in ('git status --porcelain --untracked-files^=normal') do set "BUILD_LABEL=%VERSION%-local"
set "OUT=dist\%RID%"
set "VERSIONED=dist\smin_event_viewer-v%BUILD_LABEL%-%RID%.exe"

echo === Build smin_event_viewer v%BUILD_LABEL% (%RID%) ===

REM Limpa saida anterior
if exist "%OUT%" rmdir /s /q "%OUT%"
for %%F in (
    "dist\smin_event_viewer-v%VERSION%-%RID%.exe"
    "dist\smin_event_viewer-v%VERSION%-local-%RID%.exe"
) do if exist "%%~F" del "%%~F"

REM Publica single-file self-contained
dotnet publish src\EvtxViewer\EvtxViewer.csproj -c Release -r "%RID%" --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:EnableCompressionInSingleFile=true ^
    -p:TreatWarningsAsErrors=true ^
    -p:InformationalVersion=%BUILD_LABEL% ^
    -o "%OUT%"
if errorlevel 1 (
    goto :fail
)

REM Cria copia versionada
copy "%OUT%\smin_event_viewer.exe" "%VERSIONED%" >nul
if errorlevel 1 goto :fail
if not exist "%VERSIONED%" goto :fail
for %%F in ("%VERSIONED%") do if %%~zF LEQ 0 goto :fail

set "PRODUCT_VERSION="
powershell -NoProfile -Command "(Get-Item '%VERSIONED%').VersionInfo.ProductVersion" > "%CAPTURE%"
if errorlevel 1 goto :fail
for /f "usebackq delims=" %%V in ("%CAPTURE%") do set "PRODUCT_VERSION=%%V"
del "%CAPTURE%"
if not defined PRODUCT_VERSION goto :fail
echo %PRODUCT_VERSION% | findstr /B /C:"%BUILD_LABEL%" >nul
if errorlevel 1 goto :fail

echo.
echo === BUILD OK ===
echo Executavel versionado: %VERSIONED%
dir "%VERSIONED%" | findstr "smin_event_viewer"
set "EXIT_CODE=0"
goto :finish

:fail
if defined CAPTURE if exist "%CAPTURE%" del "%CAPTURE%"
if defined VERSIONED if exist "%VERSIONED%" del "%VERSIONED%"
if defined OUT if exist "%OUT%" rmdir /s /q "%OUT%"
echo BUILD FALHOU.
set "EXIT_CODE=1"

:finish
popd
endlocal & exit /b %EXIT_CODE%
