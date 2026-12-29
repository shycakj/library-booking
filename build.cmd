@echo off
setlocal
cd /d "%~dp0"
set "compiler=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%compiler%" set "compiler=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%compiler%" (
    echo Microsoft .NET Framework 4.8 is required.
    exit /b 1
)
if not exist bin mkdir bin
set "flags=/nologo /codepage:65001 /optimize+ /debug- /warnaserror+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll"
set "sources=src\Reservations.cs src\Portal.cs src\Desktop.cs"
"%compiler%" %flags% /target:winexe /out:bin\library-booking.exe %sources%
if errorlevel 1 exit /b 1
if /i not "%~1"=="test" exit /b 0
"%compiler%" %flags% /target:exe /main:LibraryBooking.Tests /out:bin\tests.exe %sources% tests\Tests.cs
if errorlevel 1 exit /b 1
bin\tests.exe
exit /b %errorlevel%
