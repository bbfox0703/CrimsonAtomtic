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

只剩 E 節（文件與程式不一致）；A 到 D 節與 F 節已全部處理，E 節沿用原本的編號。

## E. 文件與程式不一致（程式行為正確，改文字即可）

| ID | 位置 | 問題 |
|---|---|---|
| KD-31 | crimson-rs `src/c_abi/all_items.rs`：欄位表的 `inventory_key` | 說非 inventory 一律為 0；保留格帶 `_inventoryType`，傭兵背包帶 `_inventoryKey`。這裡的 C# 註解已改正；crimson-rs 要在它自己的 repo 改。 |
