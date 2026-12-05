# GameInput 版本報告

目前基準版本：`Microsoft.GameInput` `4.1.315`

目前包裝程式庫版本：`InputWeave.GameInput v0.0.1`，NuGet / MSBuild 版本為 `0.0.1`。

- 包裝 API 版本：`4`（套件主標頭 API 版本：`4`）
- NuGet 套件 SHA256：`7573FEFD17C17969DB561064CDFA6CDFDBC580067DF91858423E70EF349E3214`
- `native/include/GameInput.h` SHA256：`09B43DB68763D29CACBFEDCD4674ED7EF443ED2380A0BF20B2C8B452545D49A0`
- `redist/GameInputRedist.msi` SHA256：`56DEF8990942132E8C966D47241FD81CA5E20A7A5FAEC46993595F0ED85B39DD`

低階互通層來源：`src/InputWeave.GameInput/Interop/Generated/` 下的列舉、常數、HRESULT、IID、回呼委派、結構配置、COM 介面與 `gameinput-abi-manifest.json` 均由目前基準的 `native/include/GameInput.h` 產生。套件追版預設維持目前包裝 API 範圍；明確遷移時使用 `-ApiVersion` 指定版本，並完成產生器、受控包裝與逐方法覆蓋率驗證。

## Microsoft 官方 4.1 版本異動摘要

Microsoft 的套件 README 以 `4.1` 系列彙整版本說明，未提供 `4.1.315` 的逐 build Changelog。以下為本專案依官方內容整理的正體中文摘要：

- 新增 IGameInputAutomation，供自動化測試注入合成的遊戲手把、鍵盤與滑鼠輸入。
- 新增選擇性文字記錄（opt-in text logging），可輸出至檔案或偵錯工具。
- 為 PlayStation 5 DualSense 與 DualSense Edge 控制器新增觸控板按鈕標籤。
- 新增 Steam Controller 透過 USB、藍牙與無線接收器的支援。
- 新增 WINE 11 及以上版本的 HID 裝置支援。
- 為 Xbox 大型電玩搖桿（arcade stick）新增 LSB／RSB 按鈕支援。
- 修正有線 Nintendo Switch Pro 控制器沒有輸入的問題，以及部分系統安裝「USB Vibration」力回饋驅動（EZFRD64.dll）時發生當機的問題。
- 修正藍牙控制器有時將動作感測器與燈光回報為獨立裝置、廠商自訂 HID 集合被回報為獨立裝置，以及大量裝置同時連線時遺漏裝置的問題。
- 修正反轉或 32 位元邏輯範圍的 HID 裝置軸值錯誤、revisionNumber 誤以十進位而非十六進位解析，以及可轉散發套件安裝程式遺留 C:\WRPxxxx.tmp 暫存檔的問題。
- 包含其他穩定性與效能改善，並已交叉核對 GitHub Release v4.1.313.0（4.1 異動內容與 NuGet 4.1.315 README 一致）。

來源：[Microsoft.GameInput 4.1.315](https://www.nuget.org/packages/Microsoft.GameInput/4.1.315)

## 追版流程

1. 執行 `pwsh ./eng/Check-GameInputVersion.ps1 -FailOnOutdated` 確認 NuGet 是否有新版。
2. 執行 `pwsh ./eng/Show-GameInputGitHubReleases.ps1` 交叉核對 [microsoftconnect/GameInput](https://github.com/microsoftconnect/GameInput) 的 GitHub Releases——GitHub tag 版號與 NuGet 版號編號機制不同，NuGet 套件說明可能未列出 Release Notes 上的細節，需人工核對後視需要更新 `eng/gameinput-version-notes.json`，再執行 `-MarkReviewed` 標記。
3. 若有新版，執行 `pwsh ./eng/Update-GameInputVersion.ps1`。
4. 檢查 `Directory.Packages.props`、`eng/gameinput-baseline.json`、`eng/gameinput-version-notes.json`、`src/InputWeave.GameInput/Interop/Generated/` 下的 `.g.cs`、`gameinput-abi-manifest.json` 與本報告。
5. 執行 `dotnet build`、`dotnet test`、`pwsh ./eng/Verify-GameInputBindings.ps1`、`pwsh ./eng/Verify-GameInputCoverage.ps1`。
6. 若 GameInput.h 公開 API 有新增或異動，先更新產生器映射，再更新覆蓋率與版本文件。
