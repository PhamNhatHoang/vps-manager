@echo off
setlocal

:: Native AOT can vswhere.exe de tim trinh lien ket C++ cua Visual Studio
set "PATH=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer;%PATH%"

echo ===================================================
echo   VPS Manager + Download Tools - Native AOT Publish
echo ===================================================

set "ROOT_DIR=%~dp0"
set "OUTPUT_DIR=%ROOT_DIR%output"
if not exist "%OUTPUT_DIR%" mkdir "%OUTPUT_DIR%"

:: Hai ung dung dung chung cac file .dll nen dat cung mot thu muc
call :publish VPSManager || goto :failed
call :publish DownloadTools || goto :failed

echo [*] Dang loai bo cac file .pdb khong can thiet...
del /q "%OUTPUT_DIR%\*.pdb" 2>nul

echo.
echo ===================================================
echo   [THANH CONG] Cac file chay duoc luu tai:
echo   %OUTPUT_DIR%\VPSManager.exe
echo   %OUTPUT_DIR%\DownloadTools.exe
echo ===================================================
pause
exit /b 0

:publish
echo.
echo [*] Dang bien dich %1 (Release, win-x64)...
dotnet publish "%ROOT_DIR%src\%1\%1.csproj" -c Release -r win-x64
if errorlevel 1 exit /b 1
xcopy "%ROOT_DIR%src\%1\bin\Release\net10.0\win-x64\publish\*.*" "%OUTPUT_DIR%\" /y /e /i /q
if errorlevel 1 exit /b 1
exit /b 0

:failed
echo.
echo [!] Loi: Bien dich hoac sao chep that bai!
echo     Neu bao Sharing violation: hay dong VPS Manager va Download Tools roi chay lai.
pause
exit /b 1
