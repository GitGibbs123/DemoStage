@echo off
rem Builds DemoStage.exe with the C# compiler that ships with Windows, then starts it.
cd /d "%~dp0"
taskkill /im DemoStage.exe /f >nul 2>&1
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /win32icon:app.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:DemoStage.exe DemoStage.cs
if errorlevel 1 (echo BUILD FAILED & pause & exit /b)
echo Built DemoStage.exe
start "" DemoStage.exe
