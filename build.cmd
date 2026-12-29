@echo off
rem Exit the clock first (right-click it, Exit), then run this.
cd /d "%~dp0"
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /optimize+ /win32manifest:DeskClock.manifest /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:DeskClock.exe DeskClock.cs
