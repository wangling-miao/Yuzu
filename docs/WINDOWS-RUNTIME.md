# Windows 运行组件

Yuzu 的 Windows 包含有微软提供的原版运行组件。以下条款针对这些组件，Yuzu 自己的程序按 [AGPL-3.0](../LICENSE) 提供。使用或再分发 Windows 版时请遵守各自的许可。

| 文件或来源 | 用途和条款 |
|---|---|
| .NET 10 和 Windows Desktop 运行库 | 提供应用运行环境和 WPF 界面。随包 `docs/microsoft.*-LICENSE*.txt` 和第三方声明保留上游许可 |
| Microsoft.Windows.SDK.NET.dll、WinRT.Runtime.dll | Windows SDK 的 .NET 投影，用于调用系统摄像头。见 [Windows SDK 许可](https://aka.ms/WinSDKLicenseURL)、[明确列出这两项的 REDIST 清单](https://learn.microsoft.com/en-us/legal/windows-sdk/redist#microsoftwindowssdknetref)和 [C#/WinRT MIT 声明](CsWinRT-MIT.txt) |
| Visual C++ Release CRT | 仅使用 Visual Studio 的 `VC/Redist/MSVC/<版本>/x64/Microsoft.VC14*.CRT`。见 [Visual Studio 2026 清单](https://learn.microsoft.com/en-us/visualstudio/releases/2026/redistribution#visual-c-runtime-files)、[2022 清单](https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution)和[软件许可](https://visualstudio.microsoft.com/license-terms/) |

Microsoft Corporation 保留其 Windows 组件的权利。使用和分发这些组件须同意适用的 Microsoft 条款。请原样保留微软的版权、商标、专利标识和许可。Windows SDK 组件随 Windows 版提供，用于在 Windows 上调用 WinRT。请勿将专有组件改作独立软件分发、改变其许可或用微软的名称暗示背书。分发者应在再分发时继续要求接收者遵守相应组件条款。若不能接受这些条款，请勿使用或分发相应的预编译 Windows 组件。源代码不附带这些二进制，开发者可用合法取得的工具链重新构建。

包里不含 SDK 安装程序、驱动、调试版 CRT 或系统更新程序。具体版本见包中的 `Yuzu.deps.json`、`SOURCE.txt` 和各运行库文件属性。
