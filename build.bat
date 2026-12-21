@echo off
setlocal
cd /d "%~dp0"
echo [1/3] Build Rust IOCP Swarm (game\nro-swarm.exe)...
pushd swarm-rs
set RUSTFLAGS=--remap-path-prefix=%USERPROFILE%=/src --remap-path-prefix=%USERPROFILE%\.cargo=/cargo
cargo test || exit /b 1
cargo build --release || exit /b 1
copy /y target\release\nro-swarm.exe ..\game\nro-swarm.exe >nul
popd

echo [2/3] Build C# .NET 10 Client (game\NroClient250.exe)...
pushd client
dotnet publish src\NroClientBase.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=false -p:PublishSingleFile=true -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist -v minimal || exit /b 1
copy /y dist\NroClient250.exe ..\game\NroClient250.exe >nul
rmdir /s /q dist
popd
game\NroClient250.exe --selftest || exit /b 1

echo [3/3] Build Go QLTK (ModX_HTeam_AutoDHVT.exe)...
go test -race -count=1 ./... || exit /b 1
go build -trimpath -ldflags "-s -w -H=windowsgui" -o ModX_HTeam_AutoDHVT.exe . || exit /b 1
echo DONE: All 3 EXEs built cleanly.
