# 已知缺陷

2026-12-25 補測試時找到、**尚未修正**的缺陷。每一筆都由另一位審查者對照原始碼重新確認；
有重現測試的，都在未修改的程式碼上實際看過它失敗。

## 怎麼用

- **重現測試**平常是略過的：C# 用 `Skip = "Known defect: …"`，Python 用 `xfail(strict=True)`。
  測試斷言的是文件記載的正確行為。
- **修正時**：拿掉 `Skip` / `xfail`，確認測試轉綠，刪掉這裡的那一列，並在
  [dev-log.md](dev-log.md) 寫一筆。`xfail` 是 strict，修好卻沒拿掉標記會讓測試失敗；C# 的 `Skip` 不會提醒。
- 列出所有重現測試：`grep -rn "Known defect" src/CrimsonAtomtic.Tests tools/tests`。
- **可達性**：「一般操作」= 使用者照常使用就會遇到；「少見」= 需要特定時機或狀況；
  「潛伏」= 目前沒有已知的操作會觸發。

A 節（可能改錯存檔）、B 節（顯示錯誤的資訊）與 D 節（Python 工具）已全部修正；其餘各節沿用原本的編號。

## C. 輕微或潛伏

| ID | 缺陷 | 位置 | 可達性 | 重現測試 | 建議修法 |
|---|---|---|---|---|---|
| KD-13 | Unlock All Abyss Gates 從不加入 1001031（`Knowledge_LevelGimmickIcon_AbyssRuins`）：前綴 `Knowledge_LevelGimmickIcon_HyperSpace` 對不到任何知識。**遊戲內影響不明**：有存檔靠遊玩學到 23 個傳送門，卻沒有這兩個 icon header，所以註解說的「必要」可能也不對。 | `MainWindowViewModel.Knowledge.cs`：`AbyssGateKnowledgePrefixes` | **一般操作** | `AbyssGateUnlockTests.Unlock_AddsTheIconHeadersOfTheGatesAndTheRuins` | 先在遊戲內確認是否需要。需要就改成正確名稱（同檔的另一個測試要跟著改），不需要就刪前綴、改註解並移除這個測試。 |

## E. 文件與程式不一致（程式行為正確，改文字即可）

| ID | 位置 | 問題 |
|---|---|---|
| KD-31 | crimson-rs `src/c_abi/all_items.rs`：欄位表的 `inventory_key` | 說非 inventory 一律為 0；保留格帶 `_inventoryType`，傭兵背包帶 `_inventoryKey`。這裡的 C# 註解已改正；crimson-rs 要在它自己的 repo 改。 |

## F. 需要決定的設計選擇

不是確定的錯誤，沒有寫測試；決定後再補。

| ID | 問題 | 位置 |
|---|---|---|
| KD-37 | Edit Contributions 把 `1,5` 讀成 15（移除所有逗號）。逗號作為千分位是刻意的；是否只接受三位一組？ | `ContributionEditorViewModel.TryParseAmount` |
| KD-38 | 版本戳記的格式未知時（未來改版可能發生），不顯示版本不符的警告。是否要區分「讀不懂」與「沒有安裝」並對前者警告？ | `GameVersionMismatchDialog`、`NativePaverReader` |
| KD-39 | iteminfo 解析出 0 列時，仍寫出空的 catalog 並 exit 0；`dump_challenges` 遇到同樣情況會拒絕。 | `dump_catalogs.py`：`dump_iteminfo` |
