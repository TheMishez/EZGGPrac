@echo off
rem Builds "EZGG Prac.exe" next to this file. Needs Rust (rustup.rs) with the MSVC toolchain.
cd /d "%~dp0src-tauri"
where cargo >nul 2>nul || (echo Rust is not installed. Get it from https://rustup.rs and run this again. & pause & exit /b 1)
cargo build --release --features custom-protocol || (pause & exit /b 1)
copy /y "target\release\ezgg-prac.exe" "%~dp0EZGG Prac.exe" >nul || (pause & exit /b 1)
echo Done. Opening EZGG Prac.
start "" "%~dp0EZGG Prac.exe"
