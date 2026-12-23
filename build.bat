@echo off
setlocal
cd /d "%~dp0"
set "GO_BIN=go"
if exist "%USERPROFILE%\sdk\go1.20.14\bin\go.exe" set "GO_BIN=%USERPROFILE%\sdk\go1.20.14\bin\go.exe"
set "CARGO_TC="
rustup toolchain list 2>nul | findstr /i "1.77.2" >nul && set "CARGO_TC=+1.77.2"

echo [1/3] Build Rust IOCP Swarm (game\nro-swarm.exe - pure msvcrt.dll Win 2012 R2+)...
if exist "C:\Tools\mingw64\bin" set "PATH=C:\Tools\mingw64\bin;%PATH%"
pushd swarm-rs
set RUSTFLAGS=-C link-self-contained=yes --remap-path-prefix=%USERPROFILE%=/src --remap-path-prefix=%USERPROFILE%\.cargo=/cargo
cargo %CARGO_TC% test || exit /b 1
cargo %CARGO_TC% build --release || exit /b 1
copy /y target\release\nro-swarm.exe ..\game\nro-swarm.exe >nul
popd
where objdump >nul 2>&1 && (
  objdump -p game\nro-swarm.exe | findstr /I "api-ms-win- ProcessPrng bcryptprimitives WaitOnAddress" >nul && (
    echo ERROR: game\nro-swarm.exe contains non-Win2012R2 import!
    exit /b 1
  )
)

echo [2/3] Build C# .NET 10 Client (game\NroClient250.exe)...
pushd client
dotnet publish src\NroClientBase.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=false -p:PublishSingleFile=true -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist -v minimal || exit /b 1
copy /y dist\NroClient250.exe ..\game\NroClient250.exe >nul
rmdir /s /q dist
popd
game\NroClient250.exe --selftest || exit /b 1

echo [3/3] Build Go QLTK (ModX_HTeam_AutoDHVT.exe)...
"%GO_BIN%" test -count=1 ./... || exit /b 1
set CGO_ENABLED=0
"%GO_BIN%" build -trimpath -ldflags "-s -w -H=windowsgui" -o ModX_HTeam_AutoDHVT.exe . || exit /b 1
echo DONE: All 3 EXEs built cleanly.
