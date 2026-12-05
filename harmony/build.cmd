@echo off
rem Builds the HarmonyOS app with the tools that come with DevEco Studio; no download. Set DEVECO if it is not in D:\DevEco Studio.
rem Output: entry\build\default\outputs\default\entry-default-signed.hap (unsigned.hap until signing is set up in DevEco).
cd /d "%~dp0"
if "%DEVECO%"=="" set "DEVECO=D:\DevEco Studio"
set "M=%~dp0.tools\node_modules\@ohos"
if not exist "%M%\hvigor" (
  mkdir "%M%"
  mklink /J "%M%\hvigor" "%DEVECO%\tools\hvigor\hvigor" >nul
  mklink /J "%M%\hvigor-ohos-plugin" "%DEVECO%\tools\hvigor\hvigor-ohos-plugin" >nul
)
set "NODE_PATH=%~dp0.tools\node_modules"
set "DEVECO_SDK_HOME=%DEVECO%\sdk"
set HTTP_PROXY=
set HTTPS_PROXY=
"%DEVECO%\tools\node\node.exe" "%DEVECO%\tools\hvigor\hvigor\bin\hvigor.js" --mode module -p module=entry@default -p product=default -p buildMode=debug assembleHap --no-daemon
