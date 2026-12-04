@echo off
rem Compila o LiveStore.exe com o compilador C# que ja vem no Windows (.NET Framework 4.x)
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /out:"%~dp0LiveStore.exe" ^
  /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll ^
  "%~dp0LiveStore.cs"
if errorlevel 1 (echo FALHOU & pause & exit /b 1)
echo OK: LiveStore.exe
