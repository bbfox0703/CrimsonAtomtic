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

## A. 可能改錯存檔，或少了存檔前的警告

| ID | 缺陷 | 位置 | 可達性 | 重現測試 | 建議修法 |
|---|---|---|---|---|---|
| KD-06 | 「另存新檔」選回目前開啟的檔案時，若遊戲已改寫它，不會像「儲存」那樣提醒，還會把舊的修改時間寫回去。被取代的檔案有備份。 | `MainWindowViewModel.SaveFile.cs`：`SaveAsAsync` | 少見 | 無（讀程式碼確認） | 目的地就是目前檔案時，呼叫 `ConfirmOverwriteExternalChangeAsync`。 |
| KD-07 | deferred batch 內的多筆結構性呼叫中途失敗、而 body 吞掉錯誤並照樣 commit 時，`HasStructuralEdit` 仍是 false，存檔前的警告會被跳過。現有的 body 都會把錯誤往外拋，所以碰不到。 | `NativeSaveLoader.Batch.cs`：`SetScalarFieldsPresentBatch`、`ListRemoveElementsBatch` | 潛伏 | `StructuralFlagInBatchTests.SwallowedPresenceFailure_IsAStructuralEdit`、`.SwallowedRemoveFailure_IsAStructuralEdit` | 失敗且已有步驟執行過就標記。只看失敗索引 > 0 不夠：中途 panic 時索引停在初始值。 |
| KD-40 | 開啟另一份存檔需要幾秒，這段時間主視窗仍可操作。此時確認「提高好感度」或「解鎖全部深淵之門」，指令會排到載入完成後才執行，用**舊存檔**的區塊與索引寫進**新存檔**；Knowledge 視窗的 Learn 與龍的解鎖也會寫進不是當初要改的那一份。寫入的值可能落在別的角色上。 | `MainWindowViewModel.Friendliness.cs`：`RaiseFriendlinessAsync`；`.Knowledge.cs`：`UnlockAllAbyssGatesAsync`、`LearnKnowledgeAsync`；`.Mounts.cs`：`UnlockDragonAsync` | 少見 | 無（讀程式碼確認） | 指令開始時記下文件編號，取得 `WriteGate` 後用 `IsFromAnotherDocument` 比對，不同就拒絕。不能比整個版本：這些指令本來就會在其他修改後重新掃描。 |

## B. 顯示錯誤的資訊

| ID | 缺陷 | 位置 | 可達性 | 重現測試 | 建議修法 |
|---|---|---|---|---|---|
| KD-08 | 清單的 Key / Name 欄對 18 種其實解析得出來的鍵留白（最新存檔：陣營據點 654 列、商店 470 列等），也無法用鍵或名稱篩選。 | `ElementRowViewModel.IsNameKey` | **一般操作** | `ElementRowTests.AKeyFromAGameTable_FillsTheKeyColumn` | **不能**直接改用 `CanResolveTypeName`：有些列會改取另一個鍵而失去物品名稱與圖示，3 個商店列會失去 Fill stacks 按鈕。先找原本的 13 種，找不到才用新的。 |
| KD-09 | 自訂寶石組視窗的標題文字說空格會「略過」，實際上空格代表「這個插槽不動」，與同一視窗的狀態文字相反。 | 字串 `CustomGemSetsHeader`（三語系）；`CustomGemSetsEditorViewModel` 與 `AppSettings.CustomGemSets` 的 XML doc | **一般操作** | 無（文字） | 改寫三語系字串與兩處 doc。 |
| KD-10 | 修復已存在的龍時，若知識或 HP 寫入失敗，仍顯示「已完全解鎖」，錯誤被丟掉。知識表讀不到時也一樣。 | `MainWindowViewModel.Mounts.cs`：`UnlockDragonAsync` | 少見 | `MountUnlockFlowTests.Dragon_WhoseMissingKnowledgeCannotBeAdded_IsNotCalledFullyUnlocked`、`.Dragon_WhoseHpCannotBeFilled_IsNotCalledFullyUnlocked` | 只在沒有任何步驟失敗時才顯示該訊息。 |
| KD-11 | 只補了龍的 HP 時，訊息卻說補了缺少的知識。 | 同上，最後的訊息 | 少見 | 無 | 與 KD-10 一起改。 |

## C. 輕微或潛伏

| ID | 缺陷 | 位置 | 可達性 | 重現測試 | 建議修法 |
|---|---|---|---|---|---|
| KD-12 | 自訂寶石組的空格在 Apply Set 清單中顯示成 `0`，看起來像一顆寶石。 | `GemSetOption.From` | **一般操作** | 無 | 改顯示破折號或「不變」。 |
| KD-13 | Unlock All Abyss Gates 從不加入 1001031（`Knowledge_LevelGimmickIcon_AbyssRuins`）：前綴 `Knowledge_LevelGimmickIcon_HyperSpace` 對不到任何知識。**遊戲內影響不明**：有存檔靠遊玩學到 23 個傳送門，卻沒有這兩個 icon header，所以註解說的「必要」可能也不對。 | `MainWindowViewModel.Knowledge.cs`：`AbyssGateKnowledgePrefixes` | **一般操作** | `AbyssGateUnlockTests.Unlock_AddsTheIconHeadersOfTheGatesAndTheRuins` | 先在遊戲內確認是否需要。需要就改成正確名稱（同檔的另一個測試要跟著改），不需要就刪前綴、改註解並移除這個測試。 |
| KD-14 | World Map 沒有遊戲資料時，目前角色只顯示「Active character: 」，後面沒有鍵值。 | `WorldMapViewModel.BuildEntityList` | 少見 | `WorldMapViewModelTests.ActiveCharacter_WithoutGameData_IsLabelledByKey` | 名稱解析不到時改顯示鍵值。 |
| KD-15 | 頭像清單讀取失敗一次，之後就不再重試，直到重開程式或重設遊戲資料夾。 | `PortraitProvider.EnsurePortraitList` | 少見 | `PortraitProviderTests.AFailedPortraitList_IsReadAgainOnTheNextCall` | 讀取成功後才記為已嘗試。 |
| KD-16 | 啟動時 `settings.json` 若正被其他程式鎖住，會載入預設值；之後任何一次設定變更會用預設值蓋掉原本的檔案。 | `AppSettings.cs`：`AppSettingsStore` | 少見 | 無（曾以臨時測試重現） | 短暫重試，或 I/O 錯誤時不快取預設值。 |
| KD-17 | `window-state.txt` 的寬高若是 `NaN` 或 `Infinity`，會被當成有效值。`Infinity` 推測會讓程式每次啟動都失敗，直到刪掉該檔（未實際啟動驗證）。 | `WindowStateStore.Parse` | 潛伏 | `WindowStateCorruptSizeTests.Parse_ANonFiniteSize_ReturnsNull` | `Parse` 遇到非有限值回傳 null。 |
| KD-18 | `settings.json` 的 `custom_gem_sets` 含 null 時，插槽編輯器打不開（`NullReferenceException`）。文件說 null 代表未定義；程式自己不會寫出 null。 | `SocketEditorViewModel.AddCustomGemSets` | 潛伏 | `SocketGemSetTests.CustomSets_SkipANullEntry` | 用 `cs?.GemKeys` 判斷。 |
| KD-19 | 區塊讀取失敗時被說成「沒有東西」：Fill ALL 說全部已滿、Vendor Buyback 說沒有項目、染色清單說沒有可染物品、插槽編輯器說沒有已填插槽。存檔載入成功後，讀取幾乎不會再失敗。 | `MainWindowViewModel.StackFill.cs`、`VendorBuybackViewModel`、`DyeEditorViewModel`、`SocketEditorViewModel` | 潛伏 | `UnreadableBlockScanTests` 中 4 個略過的測試 | 顯示無法讀取的區塊數。Buyback 若改為往外拋，`OnVendorBuybackClick` 需要加 catch。 |
| KD-20 | iteminfo 的 header 是空的（0 bytes）時，所有物品都沒有名稱，也不報錯。 | `NativeItemInfoCatalog.LoadFromBytes(body, header)` | 潛伏 | 無（曾以臨時測試重現） | 成功的結果也檢查是否有名稱。 |

## D. Python 工具（只影響開發者）

| ID | 缺陷 | 位置 | 可達性 | 重現測試（`tools/tests/`） | 建議修法 |
|---|---|---|---|---|---|
| KD-21 | 向量值（`f32x3`、`u32x4` 等）以 Python list 的文字寫進 `value_hex`；最新的 `1-main` 存檔有 8,424 個。 | `dump_save_fields.py`：`_split_typed_value` | **一般操作** | `test_dump_save_fields.py::test_value_hex_never_holds_text_that_is_not_hex` | 加一個有文件的向量欄位；寫 null 會遺失座標與 uuid。 |
| KD-22 | 非有限浮點數寫成裸的 `Infinity`，不是合法 JSON。真實存檔有（`_totalCombatPower`）。兩支工具都會。 | `dump_save_fields.py`、`inspect_save_section.py --json` | **一般操作** | `test_dump_save_fields.py::test_non_finite_floats_still_give_valid_json_lines`、`test_inspect_save_section.py::test_json_of_a_non_finite_float_is_valid_json` | 寫成 null 或有文件的字串，並加 `allow_nan=False`。 |
| KD-23 | catalog 檔不存在（例如 `--paloc-lang` 打錯）時照樣 exit 0，把所有鍵列為無法解析。 | `extract_keycases.py`：`main` | 少見 | `test_extract_keycases.py::test_worklist_does_not_call_keys_unresolved_without_catalogs` | 缺檔時停下並指出檔名。 |
| KD-24 | 區塊有 `trailing_pad` 時，`--json` 與 `--pretty` 都會崩潰。現有存檔都沒有；格式變動時才會出現，而那正是最需要這支工具的時候。 | `inspect_save_section.py` | 潛伏 | `test_inspect_save_section.py::test_encode_block_converts_the_trailing_pad`、`::test_pretty_print_shows_the_trailing_pad` | 先轉成 hex。 |
| KD-25 | PALOC 鍵拆解接受 `1_000`、`+5`、全形數字等非純十進位文字。目前 eng 與 zho-tw 沒有這種鍵。 | `dump_catalogs.py`：`split_paloc_string_key` | 潛伏 | `test_dump_catalogs.py::test_split_paloc_string_key_refuses_loose_integers` | 先檢查 `isascii()` 與 `isdecimal()`。 |

## E. 文件與程式不一致（程式行為正確，改文字即可）

| ID | 位置 | 問題 |
|---|---|---|
| KD-26 | `SaveBackupService` 類別摘要、`MaxVersionsPerSlot` 註解 | 說 Restore 不會先備份目前狀態；實際上會。 |
| KD-27 | `MainWindowViewModel.ConfirmRequested` | 說沒有 callback 時一律中止；有三個流程會繼續。正式程式一定有 callback。 |
| KD-28 | `ChangeJournal.Changed` | 說明與 `Clear` 的行為不符。 |
| KD-29 | `ISaveLoader.AbortDeferredRedecode` | 說 mutation version 會回復；實際上批次有改動時會往前進，回復的是 edit version。 |
| KD-30 | `NativeSaveLoader.Deferred.cs` 的 `RunDeferred` | 建議吞掉失敗，與介面「拋出才回滾」的規則相反。照做就會觸發 KD-07。 |
| KD-31 | `ItemRecord.InventoryKey`（crimson-rs 的 `all_items.rs` 也是） | 說非 inventory 一律為 0；保留格會帶值。 |
| KD-32 | `GameDataLayout.Resolve` | 說讀不到 manifest 時回報 Modern；損毀時其實會拋例外。 |
| KD-33 | `FindItemsViewModel.ApplyFilter` 註解 | 說搜尋包含堆疊數量；實際沒有。 |
| KD-34 | `BulkFillItemListMaxStackAsync` 摘要 | 說單一物品也一定要確認；實際不會。 |
| KD-35 | `dump_save_fields.py` 的 `--save-id` 說明 | 說多個 `--save` 時會忽略；實際上會拒絕並回傳 1。 |
| KD-36 | `dump_challenges.py` docstring | 說未給 `--save` 時 `save_state` 為 null；實際上沒有該欄位。列出的欄位也不完整。 |

## F. 需要決定的設計選擇

不是確定的錯誤，沒有寫測試；決定後再補。

| ID | 問題 | 位置 |
|---|---|---|
| KD-37 | Edit Contributions 把 `1,5` 讀成 15（移除所有逗號）。逗號作為千分位是刻意的；是否只接受三位一組？ | `ContributionEditorViewModel.TryParseAmount` |
| KD-38 | 版本戳記的格式未知時（未來改版可能發生），不顯示版本不符的警告。是否要區分「讀不懂」與「沒有安裝」並對前者警告？ | `GameVersionMismatchDialog`、`NativePaverReader` |
| KD-39 | iteminfo 解析出 0 列時，仍寫出空的 catalog 並 exit 0；`dump_challenges` 遇到同樣情況會拒絕。 | `dump_catalogs.py`：`dump_iteminfo` |
