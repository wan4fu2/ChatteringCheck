@echo off
setlocal
pushd "%~dp0"
set "fx=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set flags=/nologo /optimize+ /codepage:65001 /warnaserror+ /lib:"%fx%\WPF" /reference:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll /resource:Main.xaml,Main.xaml Measurement.cs RawMouse.cs App.cs
"%fx%\csc.exe" /target:winexe /out:ChatteringCheck.exe %flags%
if errorlevel 1 goto fail
if /i not "%~1"=="test" goto done
if not exist test-output mkdir test-output
"%fx%\csc.exe" /main:ChatteringCheck.Tests /out:test-output\Tests.exe %flags% Tests.cs
if errorlevel 1 goto fail
test-output\Tests.exe
if errorlevel 1 goto fail
:done
popd
exit /b 0
:fail
popd
exit /b 1
