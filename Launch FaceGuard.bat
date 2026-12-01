@echo off
setlocal
cd /d "%~dp0"

set "EXE=src\FaceGuard\bin\Release\net8.0-windows\FaceGuard.exe"

rem Build once if the app hasn't been built yet (or pass "rebuild" to force it)
if /i "%~1"=="rebuild" goto build
if exist "%EXE%" goto run

:build
where dotnet >nul 2>&1 || (
    echo [FaceGuard] The .NET 8 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/8.0
    pause
    exit /b 1
)
echo [FaceGuard] Building...
dotnet build "src\FaceGuard\FaceGuard.csproj" -c Release
if errorlevel 1 (
    echo [FaceGuard] Build failed.
    pause
    exit /b 1
)

:run
start "" "%EXE%"
endlocal
