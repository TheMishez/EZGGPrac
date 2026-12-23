@echo off
rem Builds "EZGG Prac.exe" next to this file. Needs Rust (rustup.rs) and the .NET 10 SDK.
cd /d "%~dp0"
where cargo >nul 2>nul || (echo Rust is missing. Get it from https://rustup.rs and run this again. & pause & exit /b 1)
where dotnet >nul 2>nul || (echo The .NET 10 SDK is missing. Get it from https://dotnet.microsoft.com/download and run this again. & pause & exit /b 1)
powershell -NoProfile -ExecutionPolicy Bypass -File mods\build.ps1 || (pause & exit /b 1)
cd src-tauri
cargo build --release --features custom-protocol || (pause & exit /b 1)
copy /y "target\release\ezgg-prac.exe" "%~dp0EZGG Prac.exe" >nul || (pause & exit /b 1)
echo Done. Opening EZGG Prac.
start "" "%~dp0EZGG Prac.exe"
