# Third-party notices

Glow's own code is [MIT licensed](LICENSE) and uses no third-party packages.

The released `Glow.exe` is *self-contained*: it bundles the .NET runtime, Windows Forms and the .NET
projection of the Windows SDK (used to call Windows' own OCR) so it runs without installing anything.
Those are:

- **.NET runtime and Windows Forms**: Copyright (c) .NET Foundation and Contributors, MIT License.
  Source and full notices: <https://github.com/dotnet/runtime> and <https://github.com/dotnet/winforms>
  (see their `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT`).
- **WinRT.Runtime (C#/WinRT)**: Copyright (c) Microsoft Corporation, MIT License.
  <https://github.com/microsoft/CsWinRT>
- **Microsoft.Windows.SDK.NET** (the Windows SDK projection): Copyright (c) Microsoft Corporation,
  distributed under the Microsoft Windows SDK license terms: <https://aka.ms/WinSDKLicenseURL>.

The text recognition itself is done by Windows (Windows.Media.Ocr), on your PC; Glow doesn't include it.
