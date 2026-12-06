# Contributing to mzry

Thanks for looking at mzry. It's a small codebase, so it's a good one to read and change.

## Build and run

You need the .NET 8 SDK on Windows 10 or later.

```powershell
dotnet build src\mzry\mzry.csproj -c Debug
```

Then run `src\mzry\bin\Debug\net8.0-windows\win-x64\mzry.exe`. The app needs the Microsoft Edge WebView2 Runtime, which the installer adds if it's missing.

To build the installer, run `tools\build-installer.ps1`. It writes `dist\mzry-setup.exe`.

## Before you open a pull request

- Build with no errors.
- Test the change by hand in the app. Check that it works in both light and dark glass panels, and in both languages (Português and English).
- Keep changes small and focused. One pull request should do one thing.
- Keep the project's rules: no updater, no background update checks, and no bundled proprietary emoji assets.

## Good first areas

- **Strings:** translations live in `src\mzry\Core\Loc.cs`. Missing or awkward wording is an easy first fix.
- **Animations:** `src\mzry\Core\Motion.cs` and `src\mzry\Core\Physics.cs` hold the spring and transition helpers.
- **Start page:** `src\mzry\UI\StartPage.cs`, for the clock and the background options.

## Licence

By contributing you agree that your change is released under the MIT licence, the same as the rest of the project.
