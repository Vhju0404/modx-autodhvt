@echo off
setlocal
cd /d "%~dp0"
if not exist release mkdir release
powershell -NoProfile -Command "$s=Join-Path $env:TEMP ('modx_dhvt_'+[guid]::NewGuid().ToString('N')); New-Item -ItemType Directory -Path \"$s\game\" -Force|Out-Null; Copy-Item ModX_HTeam_AutoDHVT.exe,README.md,HDSD.md $s -Force; Copy-Item game\NroClient250.exe,game\nro-swarm.exe \"$s\game\" -Force; Copy-Item game\assets \"$s\game\assets\" -Recurse -Force; $z='release\ModX_HTeam_AutoDHVT_v100_Beta.zip'; if(Test-Path $z){Remove-Item $z -Force}; Compress-Archive -Path \"$s\*\" -DestinationPath $z -CompressionLevel Optimal; Remove-Item $s -Recurse -Force; Write-Host ('PACKED: '+$z)"
