# ReMakePlace Plugin（台服版）本地修改說明

這個資料夾是台服 API13 版 ReMakePlace Plugin 的原始碼，加上本地的修改和修正。
`Fork` 後綴表示內容跟上游不同。目前版本以 `ReMakePlacePlugin/ReMakePlacePlugin.csproj` 的 `<PluginVersion>` 為準。

程式碼裡所有本地修改都用 `[fork]` 註解標記，搜尋 `[fork]` 就能找到全部改動。

## 來源

| 項目 | 來源 | Commit |
|---|---|---|
| 主程式 | https://github.com/cycleapple/ReMakePlacePlugin ，分支 `api13-tw` | `1cb860703f6e1246010cbd746f4aec5d538f1951`（2026-07-29，7.3.4） |

`repo.json` 發佈的 `ReMakePlacePlugin-7.3.4.0.zip` 就是這個分支編譯的。
這份沒有子模組，`.git` 已移除。

注意：上游 https://github.com/ReMakePlace/plugin 的 master 已經是 7.5.x，需要 Dalamud API 15，台服載入不了，不能直接拿來換。

## 修改紀錄

### 7.3.4.101：不需佈置權限即可儲存（可以存別人的房子）、修正數個 bug

- **儲存不再需要配置模式**：原本「儲存 / 另存新檔」要先進入家具配置模式，等於只有自己有佈置權限的房子才能存。
  家具資料本來就在客戶端，改成只要在房屋區域內就能存（`ConfigurationWindow.CheckModeForSave`）。
  - **室內**：原本就是讀 `HousingModule` 目前區域的物件清單（`Objects[600]`），拿掉限制就能存別人的房子。
  - **庭院**：原本從 `InventoryType.HousingExteriorPlacedItems` 讀，這個倉庫只有自己能佈置的地塊才有資料。
    不在配置模式時改走 `LoadExteriorFromWorld`：用 `GetYardIndex(地塊, 格數)` 換算出 40 格各自的家具資訊，
    再從物件取 `HousingYardObject` 列（轉成道具）、染色、位置和角度。要站在該地塊的庭院範圍內，否則會提示無法判斷地塊。
    在配置模式中（自己的地塊）仍走原本的倉庫讀法。
- **修正「標示家具」破壞 ImGui 堆疊**：`ImGui.Begin` 回傳 false 時沒呼叫 `End`；按「設定」失敗時用 `continue` 跳過了 `End` 和 `PopID`。
- **修正擺放比對的角度判斷**：第二輪比對（染色不符的家具）少了 `Math.Abs`，角度比目標小的家具都被當成「已經轉好」而不會旋轉。
- **不在地塊上時不再拋例外**：`GetPlotLocation` 直接查 `Plots.Map[...][Plot + 1]`，不在地塊內（`Plot` 為 0xFF）時會拋例外；
  配置模式下每一幀都會比對，會一直刷錯誤。改成回傳 false。
- **其他防崩潰**：
  - 物件清單讀取失敗、材質資料為空時直接跳過，不再出現空指標錯誤。
  - 不認得的家具列改用 `TryGetRow`，原本的 `GetRow` 會拋例外。
  - 房屋大小判斷為 null 時不再出錯。
  - 染料回呼原本是 `Count < 2` 就讀索引 2，會越界，改成 `Count < 3`。
- **`Structs.cs` 運算子優先順序**：`HousingController.AreaType`、`HouseCustomize.Size` 原本是先取值再加偏移。目前沒有地方用到，修正不影響現有行為。

## 編譯

需要用台服啟動器附的 Dalamud（API13）：

```bash
DALAMUD_HOME='C:\Users\how\AppData\Roaming\FFXIVSimpleLauncher\Dalamud\Injector\' dotnet build ReMakePlacePlugin/ReMakePlacePlugin.csproj -c Release
```

產出：
- `bin/ReMakePlacePlugin/latest.zip`：安裝包，結構跟發佈的 zip 相同
- `bin/ReMakePlacePlugin.dll`

要透過 repo 發佈更新時，先調高 `ReMakePlacePlugin/ReMakePlacePlugin.csproj` 的 `<PluginVersion>`，插件管理器才會偵測到新版。
版本號只能是最多四段的純數字。本 fork 的版本規則跟其他 fork 一樣是「上游版號＋兩位數本地序號」：上游是 7.3.4.0，最後一段 0 接序號會變成 `001`（= 1）看不出是 fork，所以改用 `7.3.4.1NN`，`NN` 是第幾次本地修改（`7.3.4.101`、`7.3.4.102`…），也比上游任何 7.3.4.x 小版都大。

## 待確認

- [ ] 在別人家室內儲存：家具數量、各樓層是否完整
- [ ] 在別人的庭院儲存：位置、角度、染色是否正確（`LoadExteriorFromWorld` 讀遊戲內部結構，最需要實測）
- [ ] 自己家在配置模式中的儲存與套用，行為跟原本一樣
- [ ] 「標示家具」顯示與「設定」按鈕
