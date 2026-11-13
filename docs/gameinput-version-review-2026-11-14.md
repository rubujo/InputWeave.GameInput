# 2026-11-14 版本核對與 .NET 11 評估

## Git 與 GameInput

- 核對開始時工作樹乾淨；執行 `git fetch --prune` 後，`main` 與 `origin/main` 同為 `1b2a163`。
- NuGet 最新穩定版仍為 Microsoft.GameInput `4.0.306`，維持 API 4、既有標頭、基準雜湊與產生式繫結。
- GitHub 最新 Release 仍為 `v3.3.195.0`；已逐項核對既有摘要，沒有需要補入的異動。GitHub tag 與 NuGet 版本不可直接比較。
- 已核對版本報告、可轉散發套件文件與 API 覆蓋率文件；GameInput 基準未變，因此內容不需重產。

## NuGet 相依套件

| 套件 | 原版本 | 本次版本 |
| --- | --- | --- |
| BenchmarkDotNet | 0.15.8 | 0.15.8 |
| Microsoft.Extensions.DependencyInjection | 10.0.14 | 10.0.15 |
| Microsoft.Extensions.DependencyInjection.Abstractions | 10.0.14 | 10.0.15 |
| Microsoft.GameInput | 4.0.306 | 4.0.306 |
| Microsoft.NETFramework.ReferenceAssemblies.net48 | 1.0.3 | 1.0.3 |
| Microsoft.SourceLink.GitHub | 10.0.403 | 10.0.404 |
| MSTest | 4.5.2 | 4.5.3 |

NuGet 已有 DI `11.0.0` 與 SourceLink `11.0.100`，但實際建置顯示 DI Abstractions 11 與 SourceLink 間接相依的 System.IO.Hashing 11 不支援 `net8.0`。因此選用 10.x 最新穩定版，保留既有目標框架支援；不壓制套件支援警告。

## .NET 11 決策

[Microsoft 已於 2026-11-10 發佈 .NET 11](https://devblogs.microsoft.com/dotnet/announcing-dotnet-11/)，屬 STS；.NET 10 仍為受支援的 LTS。

目前建議保留 `net48;net8.0;net10.0`，暫不新增獨立 `net11.0` 組件。現有程式碼沒有需要 .NET 11 專屬 API 的路徑；.NET 11 應用程式可引用既有 `net10.0` 組件。新增相同實作的 TFM 會增加套件、CI、文件與 NativeAOT 驗證矩陣，現階段沒有相應功能收益。

相容性驗證使用本機 SDK `11.0.100`，將既有測試來源編譯為暫存 `net11.0` 測試專案，透過 ProjectReference 選取函式庫的 `net10.0` 組件；不改變發佈 TFM 或 SDK 基準。這項檢查不代表 .NET 11 NativeAOT 或實體硬體已驗收。未來需要 .NET 11 專屬 API、條件最佳化或正式擴充驗證矩陣時，再加入獨立 TFM。

## 本次驗證

- Release 建置成功：0 警告、0 錯誤；SDK 依 global.json 選用本機 10.0.404。
- net48：179 通過、2 略過、0 失敗；net8.0 與 net10.0：各 185 通過、2 略過、0 失敗。
- .NET 11 相容性：185 通過、2 略過、0 失敗；使用最終相依套件組合，TRX 留存於 `.tmp/net11-compat/TestResults/`。
- 略過項目為兩項需明確啟用的硬體測試；本次沒有執行實體硬體或 NativeAOT 驗證。
- 繫結、ABI、基準雜湊、覆蓋率、格式、文字編碼與 Agent 文件檢查均通過。
- 文件 C# 範例編譯檢查通過：共 16 個範例。
