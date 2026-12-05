@echo off
setlocal
if not defined QQFO_VS_INSTALL for /f "usebackq delims=" %%I in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "QQFO_VS_INSTALL=%%I"
if not defined QQFO_VS_INSTALL exit /b 3
call "%QQFO_VS_INSTALL%\VC\Auxiliary\Build\vcvarsall.bat" x86 >nul
if errorlevel 1 exit /b 1
cd /d "%~dp0.."
if not exist artifacts\p832-native mkdir artifacts\p832-native
cl /nologo /W4 /WX /std:c++17 /EHsc /utf-8 /Zi /MT QQFO\MoveToFixture\MoveToFixture.cpp QQFO\MoveToFixture\AbiExperiment.cpp QQFO\MoveToFixture\LocalCodeExperiment.cpp /Foartifacts\p832-native\ /Fdartifacts\p832-native\compiler.pdb /Feartifacts\p832-native\MoveToFixture.exe /link /DEBUG /PDB:artifacts\p832-native\MoveToFixture.pdb User32.lib Gdi32.lib
if errorlevel 1 exit /b 1
artifacts\p832-native\MoveToFixture.exe --self-test
if errorlevel 1 exit /b 1

artifacts\p832-native\MoveToFixture.exe --abi-test
if errorlevel 1 exit /b 1

artifacts\p832-native\MoveToFixture.exe --local-code-test
exit /b %errorlevel%