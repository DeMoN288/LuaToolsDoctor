@echo off
chcp 65001 >nul
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%CSC%" -nologo -optimize+ -codepage:65001 -target:exe -out:LuaToolsDoctor.exe -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll src\Program.cs
