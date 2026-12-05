@echo off
rem Signs the built HAP with the files in %%LANTALK_SIGN%% (default D:\LanTalkSign): lantalk.p12, password.txt, LanTalk-debug.cer, LanTalk-debug.p7b.
rem The certificate and profile come from AppGallery Connect; see the user guide. Output: entry\build\lantalk-signed.hap
cd /d "%~dp0"
if "%DEVECO%"=="" set "DEVECO=D:\DevEco Studio"
if "%LANTALK_SIGN%"=="" set "LANTALK_SIGN=D:\LanTalkSign"
set /p PW=<"%LANTALK_SIGN%\password.txt"
"%DEVECO%\jbr\bin\java.exe" -jar "%DEVECO%\sdk\default\openharmony\toolchains\lib\hap-sign-tool.jar" sign-app -keyAlias lantalk -signAlg SHA256withECDSA -mode localSign -appCertFile "%LANTALK_SIGN%\LanTalk-debug.cer" -profileFile "%LANTALK_SIGN%\LanTalk-debug.p7b" -inFile entry\build\default\outputs\default\entry-default-unsigned.hap -keystoreFile "%LANTALK_SIGN%\lantalk.p12" -outFile entry\build\lantalk-signed.hap -keyPwd "%PW%" -keystorePwd "%PW%" -signCode 1 || exit /b 1
