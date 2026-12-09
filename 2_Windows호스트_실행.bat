@echo off
chcp 65001 >nul
set /p VER=<"%~dp0VERSION.txt"
set "EXE=%~dp0releases\v%VER%\WinPadLinkHost_v%VER%.exe"
if exist "%EXE%" (
    start "" "%EXE%"
) else (
    echo [안내] v%VER% 빌드가 없어 새로 컴파일합니다...
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0windows\build.ps1" -Version "%VER%"
    start "" "%EXE%"
)
