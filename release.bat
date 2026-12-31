@echo off
setlocal
:: Tao ban cap nhat da ky. Cach dung: release.bat 2.1.0

set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"
cd /d "%~dp0"
set "RELEASE_DIR=output\release"

set "NEW_VERSION=%~1"
if "%NEW_VERSION%"=="" set /p "NEW_VERSION=Phien ban moi (vi du 2.1.0): "

dotnet run tools\ReleaseTool.cs set-version "%NEW_VERSION%" || goto :failed
call :publish VPSManager || goto :failed
call :publish DownloadTools || goto :failed
dotnet run --no-build tools\ReleaseTool.cs pack "%RELEASE_DIR%" || goto :failed

echo.
echo ===================================================
echo   [THANH CONG] Con 2 buoc, lam DUNG THU TU:
echo   1. Tai file CloudSun-%NEW_VERSION%.zip len release "app" tren GitHub.
echo   2. Chep output\release\update.json ra thu muc goc cua nhanh main.
echo   Xong buoc 2 thi khach bat dau thay thong bao cap nhat.
echo ===================================================
pause
exit /b 0

:publish
echo [*] Dang bien dich %1...
if exist "src\%1\bin\Release\net10.0\win-x64\publish" rmdir /s /q "src\%1\bin\Release\net10.0\win-x64\publish"
dotnet publish "src\%1\%1.csproj" -c Release -r win-x64
exit /b %errorlevel%

:failed
echo.
echo [!] Loi: chua tao duoc ban cap nhat.
pause
exit /b 1
