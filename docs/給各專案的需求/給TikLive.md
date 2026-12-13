# 給 TikLive 專案：配合 GridDeck 多格主控台（可選，不改也能用）

> GridDeck 是一個 Windows 程式，把各軟體的網頁版裝進同一個視窗分格顯示，並且可以一次按按鈕（重新整理、檢查更新）。
> GridDeck 不會改你的程式。下面是**建議**，由你這個專案自己評估要不要做、怎麼做。

## 目前觀察到的（2026-12-13）
- 網頁 API 在 `app/webpc_api.py`，路由 `/api/pc/...`。已有 `state`、`mini`（狀態）、`changelog`（版本）。
- **寫入類的 API 每次都要帶網頁密碼**（body 的 `pw` 或標頭 `X-TLM-PW`，`_pw_ok`）。GridDeck 不會、也不應該保存這個密碼，所以目前 GridDeck 只能「從外面按按鈕」。
- 按鈕目前沒有 `data-griddeck` 屬性。
- 1060 主程式和 3060 幫手版是同一份程式碼，改一次兩邊都有。

## 建議加的東西（由小到大）

### 1. 常用按鈕加 `data-griddeck` 屬性（最簡單，只加屬性不改功能）
例如：
```html
<button data-griddeck="refresh">重新整理</button>
<button data-griddeck="check-update">檢查更新</button>
```
建議名稱：`refresh`、`check-update`、`hl-refresh`（精華重新整理）等你覺得常用的。GridDeck 找按鈕會先找這個屬性，最穩。

### 2. 狀態端點 `GET /api/griddeck/status`
回傳：
```json
{ "ok": true, "name": "TikLive", "ver": "V1.2.3", "state": "ok", "msg": "" }
```
- `state`：`ok`（正常）、`busy`（工作中）、`warn`（要注意）、`error`（有錯）。
- `msg`：一句話，例如「佇列 3 個」「磁碟剩 5%」。
- 用**現有的登入 cookie** 驗證即可。GridDeck 是在網頁裡面用 `fetch` 呼叫，會自動帶著 cookie，不會另外保存任何密碼或 token。
- 可以直接包現有的 `state()`／`_mini_stats()`：例如錄影中＝`busy`、有 issues＝`warn`、連線失敗＝`error`。

### 3. 動作端點 `POST /api/griddeck/do`
body：`{"act": "check-update"}`，回傳 `{"ok": true, "msg": "已是最新版"}`。
- 只開放**安全、可重複按**的動作，例如 `refresh`、`check-update`（只檢查，不自動套用更新）。
- 不認得的 `act` 回 `{"ok": false, "message": "unknown act"}`。
- **重點**：這兩個 `/api/griddeck/*` 端點請認「已登入的 cookie／session」，不要每次要求 `pw`。只開放安全的動作，所以風險很低；危險動作（刪檔、停止錄影）不要放進來。

### 4.（可選）精簡版面 `?griddeck=1`
網址帶 `?griddeck=1` 時，隱藏頁尾、大標題等，適合在 25–50% 縮放下看。

### 5.（可選）主動回報狀態
在網頁裡：
```js
if (window.chrome && chrome.webview) chrome.webview.postMessage({ griddeck: 1, state: 'warn', msg: '磁碟快滿' });
```
不是在 GridDeck 裡開的時候，`chrome.webview` 不存在，這段什麼都不會做。

## 注意
- 不要把 PIN、密碼、token 放進網址或回應裡。
- 做完之後，請在 Google 試算表「我和 Claude 專用」的「程式參考」分頁，你那一列的「值得參考的做法」加一句「GridDeck 對接：檔案（函式）」。
