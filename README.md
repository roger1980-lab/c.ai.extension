# C.ai ERP 智慧助理整合

把廠商的 C.ai（GSS GaiAgent）**ERP智慧助理2.0**（bot `erpkm0903`）直接串進 ERP 程式，不必再另外開網頁。
使用者**不用輸入帳號密碼**：程式以目前登入 Windows 的網域身分，透過 Kerberos + OIDC 自動登入。

本資料夾包含兩個專案，共用同一份串接核心 `GaiAgentClient.cs`：

| 專案 | 類型 | 用途 |
|---|---|---|
| [`c_ai_console`](#console-專案c_ai_console) | 主控台（.NET Framework 4.7.2） | 驗證流程、在命令列和 C.ai 對話 |
| [`c.ai_wpf`](#wpf-專案cai_wpf) | WPF（.NET Framework 4.8） | 仿 ARCMIS MR006 畫面，右下角浮動按鈕 + 對話窗 |

---

## 原始需求

目前 C.ai 只能另外開網頁使用（`https://arc-gssai.arcadyan.com.tw/GaiAgent/bots/erpkm0903/chats`）。
目標是在 ARCMIS 5 程式畫面（例：MR006 BOM 查詢）右下角放一個**浮動機器人按鈕**，點開後出現「**ERP智慧助理 2.0**」對話窗，直接在 ERP 裡詢問操作方式：

![原始需求示意圖](img/ai.jpg)

---

## 目錄結構

```
console/
├─ README.md
├─ img/                         說明圖片（ai.jpg 原始需求、console_* / wpf_*）
├─ docs/
│  ├─ architecture.html         Console 架構圖（可用瀏覽器開啟）
│  └─ wpf-architecture.html     WPF 架構與流程圖
├─ c_ai_console/
│  └─ c_ai_console/
│     ├─ GaiAgentClient.cs      ★ C.ai 串接核心（兩個專案共用）
│     └─ Program.cs             主控台聊天介面
└─ c.ai_wpf/
   └─ c.ai_wpf/
      ├─ AiAssistant.xaml(.cs)  ★ 浮動按鈕 + 對話窗（UserControl）
      ├─ ChatModels.cs          訊息資料結構
      ├─ MarkdownText.cs        回覆的 Markdown 顯示
      ├─ Converters.cs          版面寬度換算
      ├─ MainWindow.xaml(.cs)   仿 MR006 的展示畫面
      └─ GaiAgentClient.cs      → 連結到 c_ai_console 的同一份檔案
```

## 執行環境

- Windows，**以公司網域帳號登入**（Windows SSO 需要）
- 可連到公司內網 `https://arc-gssai.arcadyan.com.tw`
- Visual Studio 2022（或 MSBuild），.NET Framework 4.7.2 / 4.8
- 不需要任何 NuGet 套件（JSON 使用內建的 `System.Web.Extensions`）

---

## 共用核心：GaiAgentClient

位置：`c_ai_console/c_ai_console/GaiAgentClient.cs`（WPF 專案以「連結」方式引用，改一處兩邊生效）

| 方法 | 說明 |
|---|---|
| `LoginAsync()` | 以 Windows 身分登入 caiiam，取得 access_token（24 小時，可 refresh） |
| `StartConversationAsync(title, onGreeting)` | 建立對話、連上 DirectLine，並送出「使用者加入」事件取得問候卡片 |
| `AskAsync(text, onActivity)` | 送出問題，每 0.5 秒輪詢，逐則回呼 Bot 的回覆，直到回答結束 |

```csharp
using (var client = new GaiAgentClient())          // 預設 bot：erpkm0903
{
    await client.LoginAsync();                       // Windows SSO，不需帳密
    await client.StartConversationAsync("我的問題");
    await client.AskAsync("如何操作MR006?", a =>
    {
        if (a.Type == "message") Console.WriteLine(a.Text);   // a.Choices / a.SuggestedActions 為可點選項
    });
}
```

**回答結束的判斷**（DirectLine 沒有「回答完畢」訊號）：
1. 收到帶評分按鈕（suggestedActions）的訊息 → 立即結束
2. 收到訊息後沒有 typing → 4 秒後結束
3. 收到訊息後又有 typing（例如「🔍搜尋中，請稍等」）→ 最多再等 90 秒

---

## Console 專案（c_ai_console）

在命令列和 ERP智慧助理對話，也是整套流程的驗證工具。

### 使用方式

```
c_ai_console.exe [botId]
```

- 輸入問題後按 Enter 送出
- 回覆中的範例問題、評分按鈕會編號，**輸入編號**即等於點選
- `/new` 開新對話、`/help` 說明、`/exit` 離開
- 「資料來源」的原文只顯示檔名（例：`📄Arcmis_AI_Help_Desk_V1.pdf`）

### 執行畫面

以 Windows 身分自動登入，顯示歡迎卡片與編號選項，送出問題後顯示回覆與評分選項：

![Console 執行畫面](img/console_demo.png)

### 元件與資料流

橘色是身分驗證路徑：程式只把 Windows 身分交出去，由 AD 和 caiiam 確認是誰；黑色是登入後的一般 API 呼叫。

![Console 元件與資料流](img/console_flow.png)

### 九個步驟對照程式碼

![Console 九個步驟與 API 端點](img/console_url.png)

### 「我是誰」如何一路傳下去

關鍵在 `GaiAgentClient.cs` 的 `HttpClientHandler.UseDefaultCredentials = true`：伺服器回 `401 Negotiate` 時，.NET 會透過 SSPI 向 AD 取得 Kerberos 票證自動重送，密碼不會在網路上傳送。

![身分傳遞流程](img/console_check_id_flow.png)

---

## WPF 專案（c.ai_wpf）

仿 ARCMIS MR006（BOM 查詢）畫面，右下角有浮動的機器人按鈕，點開即可和 C.ai 對話，流程與 Console 專案相同。

### 功能

- **浮動按鈕**：點一下開關對話窗；按住可拖曳到任何位置，對話窗跟著按鈕定位（左邊空間不夠改放右邊）
- **對話窗**
  - 標題列：連線狀態（連線中／在線／離線）、開新對話、最小化、關閉
  - 分頁：**操作面**（C.ai 對話，預設）、**資料面**（建置中）
  - 歡迎訊息 + 快捷按鈕（查詢物料清單、導出 Excel 報表、系統功能說明，依 `ProgramCode` 組成問題）
  - 回覆支援粗體、清單、連結；範例問題與評分按鈕可直接點
  - Enter 送出、Shift+Enter 換行；等待時顯示「正在輸入...」
  - 拖曳左邊、上邊、左上角可調整大小（最小 280×360）
- 工具列上的人像按鈕也能開關對話窗
- 主視窗啟動即最大化；縮放時按鈕與對話窗自動保持在畫面內

### 執行畫面

MR006 畫面右下角開啟對話窗，標題列顯示在線使用者，回覆附資料來源與評分按鈕：

![WPF 執行畫面](img/wpf_demo.png)

### 架構圖

![WPF 架構圖](img/wpf_struct.png)

### 啟動與登入流程

視窗一載入就在背景以 Windows 身分登入，整個程式只登入一次（static 共用）。

![WPF 啟動與登入流程](img/wpf_flow.png)

### 送出問題流程

對話在第一個問題送出時才建立（以第一句當對話名稱），並先送 `conversationUpdate` 吞掉問候卡片，否則第一個問題會得不到回答。

![WPF 送出問題流程](img/wpf_flow2.png)

### 浮動按鈕與對話窗操作

同一顆按鈕同時負責「點擊開關」與「拖曳移動」，以移動是否超過 4 像素區分。

![WPF 浮動按鈕與對話窗操作](img/wpf_flow3.png)

### 檔案對照與嵌入 ARCMIS

![WPF 檔案對照與嵌入方式](img/wpf_flow4.png)

把 `AiAssistant` 放在視窗根 Grid 的**最後一個子元素**，跨越所有列與欄：

```xml
<Grid>
    <!-- 原本的 ERP 畫面 -->
    ...
    <!-- 浮動按鈕 + 對話窗 -->
    <local:AiAssistant x:Name="Assistant" ProgramCode="MR006"
                      Grid.RowSpan="99" Grid.ColumnSpan="99"/>
</Grid>
```

需要一起搬進 ARCMIS 的檔案：`AiAssistant.xaml(.cs)`、`ChatModels.cs`、`MarkdownText.cs`、`Converters.cs`、`GaiAgentClient.cs`，並加入參考 `System.Web.Extensions`。

---

## C.ai API 摘要

> 廠商未提供正式 API 文件，以下由網頁版前端程式反推並以 curl 實測。

| 步驟 | 方法 | 端點 |
|---|---|---|
| 讀取設定 | GET | `/GaiAgent/api/config` |
| 授權 | GET | `/caiiam/oidc/Authorize`（授權碼 + PKCE S256） |
| Windows SSO | POST | `/caiiam/Auth/SSO/Windows`（401 Negotiate → 帶 Kerberos 票證） |
| 換 token | POST | `/caiiam/oidc/Token` |
| Bot 資訊 | GET | `/GaiAgentApi/Api/Bots/{botId}` |
| 建立對話 | POST | `/GaiAgentApi/Api/Bots/{botId}/Conversation` |
| 取得 DirectLine | POST | `/GaiAgentApi/Api/Bots/{botId}/Conversation/{id}` |
| 開始 DirectLine 對話 | POST | `{url}/directline/{botId}/conversations` |
| 送出訊息 / 加入事件 | POST | `{url}/directline/{botId}/conversations/{cid}/activities` |
| 輪詢回覆 | GET | `{url}/directline/{botId}/conversations/{cid}/activities?watermark=` |

- DirectLine 路徑需多加 `/directline/{botId}`（依廠商 `gss-webchat.js` 規則），標準的 `/v3/directline` 會回 404
- 廠商關閉了 WebSocket，只能 polling
- 回覆多半是 **Adaptive Card**，程式會取出 TextBlock 文字，`Action.Submit` 轉成可點選項

## 注意事項

- ⚠️ **clientSecret 公開外露**：`/GaiAgent/api/config` 不需登入即可讀到 OIDC clientSecret。程式目前沿用網頁版的 client（執行時讀取，未寫死在程式碼）。正式導入前建議請廠商：
  1. 處理 api/config 外露問題
  2. 為 ERP 註冊專用的 OIDC client 與 redirect_uri
- **不要用 `.Result` / `.Wait()`**：`GaiAgentClient` 依賴 UI 執行緒上的 `await`，同步等待會讓整個程式卡死。
- **對話紀錄**：每次建立對話都會出現在使用者的 C.ai 歷史紀錄中（網頁版可刪除）。
- **回答品質取決於知識庫**：例如 MR006 在知識庫中只有一行功能說明，AI 給的操作步驟可能是通用內容，需補充知識庫文件。
- **資料面**：目前只是「建置中」頁面，內容位於 `AiAssistant.xaml` 的 `DataPage` 區塊。
- 附件、語音圖示目前僅為外觀，尚未支援。
