@echo off
rem Builds, signs and installs LanTalk's pen module (entry_test, src\ohosTest), which lets notepen.py draw in Huawei Notes.
rem Needs what build.cmd and sign.cmd need, and the tablet connected with hdc (wireless debugging).
cd /d "%~dp0"
if "%DEVECO%"=="" set "DEVECO=D:\DevEco Studio"
if "%LANTALK_SIGN%"=="" set "LANTALK_SIGN=D:\LanTalkSign"
set "M=%~dp0.tools\node_modules\@ohos"
if not exist "%M%\hvigor" (
  mkdir "%M%"
  mklink /J "%M%\hvigor" "%DEVECO%\tools\hvigor\hvigor" >nul
  mklink /J "%M%\hvigor-ohos-plugin" "%DEVECO%\tools\hvigor\hvigor-ohos-plugin" >nul
)
if not exist entry\oh_modules\@ohos\hypium (
  pushd entry & call "%DEVECO%\tools\ohpm\bin\ohpm.bat" install --all || exit /b 1
  popd
)
set "NODE_PATH=%~dp0.tools\node_modules"
set "DEVECO_SDK_HOME=%DEVECO%\sdk"
set HTTP_PROXY=
set HTTPS_PROXY=
"%DEVECO%\tools\node\node.exe" "%DEVECO%\tools\hvigor\hvigor\bin\hvigor.js" --mode module -p module=entry@ohosTest -p product=default -p buildMode=debug assembleHap --no-daemon || exit /b 1
set /p PW=<"%LANTALK_SIGN%\password.txt"
"%DEVECO%\jbr\bin\java.exe" -jar "%DEVECO%\sdk\default\openharmony\toolchains\lib\hap-sign-tool.jar" sign-app -keyAlias lantalk -signAlg SHA256withECDSA -mode localSign -appCertFile "%LANTALK_SIGN%\LanTalk-debug.cer" -profileFile "%LANTALK_SIGN%\LanTalk-debug.p7b" -inFile entry\build\default\outputs\ohosTest\entry-ohosTest-unsigned.hap -keystoreFile "%LANTALK_SIGN%\lantalk.p12" -outFile entry\build\lantalk-pen-signed.hap -keyPwd "%PW%" -keystorePwd "%PW%" -signCode 1 || exit /b 1
"%DEVECO%\sdk\default\openharmony\toolchains\hdc.exe" install -r entry\build\lantalk-pen-signed.hap
