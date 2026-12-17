@echo off
setlocal
cd /d "%~dp0"

echo === CPU Boost Switch 3.0: WPF build ===
echo.

set "DOTNET_EXE=%LOCALAPPDATA%\CPUBoostSwitchSdk\dotnet.exe"
if not exist "%DOTNET_EXE%" set "DOTNET_EXE=dotnet"

"%DOTNET_EXE%" --list-sdks >nul 2>nul
if errorlevel 1 (
    echo .NET 10 SDK is required. Install it from https://dotnet.microsoft.com/download/dotnet/10.0
    pause
    exit /b 1
)

if not exist "wpf\CPUBoostSwitch.Wpf.csproj" (
    echo WPF project not found: wpf\CPUBoostSwitch.Wpf.csproj
    pause
    exit /b 1
)

echo Publishing the WPF application...
"%DOTNET_EXE%" publish "wpf\CPUBoostSwitch.Wpf.csproj" -c Release -r win-x64 --self-contained true -o "dist" -p:PublishSingleFile=true -p:Version=3.0.0
if errorlevel 1 (
    echo Build failed. Scroll up to see the error.
    pause
    exit /b 1
)

echo.
echo Done! Your file: %~dp0dist\CPUBoostSwitch.exe
echo Build the installer with Inno Setup Compiler: ISCC.exe CPUBoostSwitch.iss
pause
