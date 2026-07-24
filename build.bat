@echo off
REM Build script: publica exe standalone versionado.
REM Uso: build.bat
setlocal enabledelayedexpansion

set VERSION=0.3.0
set RID=win-x64
set OUT=dist\win-x64
set VERSIONED=dist\smin_event_viewer-v%VERSION%-%RID%.exe

echo === Build smin_event_viewer v%VERSION% (%RID%) ===

REM Limpa saida anterior
if exist "%OUT%" rmdir /s /q "%OUT%"
if exist "%VERSIONED%" del "%VERSIONED%"

REM Publica single-file self-contained
dotnet publish src\EvtxViewer\EvtxViewer.csproj -c Release -r %RID% --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:IncludeNativeLibrariesForSelfExtract=true ^
    -p:EnableCompressionInSingleFile=true ^
    -p:Version=%VERSION% ^
    -o "%OUT%"
if errorlevel 1 (
    echo BUILD FALHOU.
    exit /b 1
)

REM Cria copia versionada
copy "%OUT%\smin_event_viewer.exe" "%VERSIONED%" >nul

echo.
echo === BUILD OK ===
echo Executavel versionado: %VERSIONED%
dir "%VERSIONED%" | findstr "smin_event_viewer"
endlocal
