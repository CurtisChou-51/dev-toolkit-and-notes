# Smtp4dev Note

- 背景：開發寄信功能時需要一個本機 SMTP Server 接收信件、確認內容，又不希望信真的寄出去，這裡整理 [smtp4dev](https://github.com/rnwood/smtp4dev) 的安裝、設定檔位置，以及開啟大型 HTML 信件時頁面凍結的處理

## 安裝與啟動

- 透過 dotnet tool 安裝為全域工具

```powershell
dotnet tool install -g Rnwood.Smtp4dev
```

- 安裝後直接執行 `smtp4dev` 即可啟動，預設會開啟以下服務：
  - Web UI：`http://localhost:5000`
  - SMTP：port `25`
  - IMAP：port `143`
- 應用程式寄信時把 SMTP Host 指向 `localhost`、port `25`，信件就會出現在 Web UI 中
- 收到的信件存在 SQLite 資料庫，預設保留每個信箱最近 100 封信與 100 個 session
- 命令列也可以直接帶參數覆蓋設定，例如 `smtp4dev --smtpport=2525`，完整選項用 `smtp4dev --help` 查看

## 設定檔位置

![](01.png)

- 啟動時 log 會印出兩個設定檔位置：
  - 預設設定檔：`%USERPROFILE%\.dotnet\tools\.store\rnwood.smtp4dev\<版本>\...\appsettings.json`
  - 使用者設定檔：`%APPDATA%\smtp4dev\appsettings.json`
- 啟動後去開使用者設定檔，會發現檔案不存在。log 只是列出會讀取的路徑，使用者設定檔是選用的，不會自動建立
- 在 Web UI 的 Settings 修改並儲存後才會產生，也可以自己手動建立

## 開啟大型 HTML 信件時頁面凍結

- 測試寄信成功收到，但信件的 HTML 內容較大，在 Web UI 點開時整個頁面凍結。推測是前端在執行 JavaScript，以 Chrome DevTools 效能面板錄製觀察：

![](02.png)

- 可以看出執行 JavaScript 確實耗費大量時間，[smtp4dev 的預設設定檔](https://github.com/rnwood/smtp4dev/blob/master/Rnwood.Smtp4dev/appsettings.json)中 ServerOptions 底下有兩個選項，註解也說明大型 HTML 信件產生大量警告時會影響 UI 效能：
  - `DisableHtmlValidation`：停用 HTML 驗證
  - `DisableHtmlCompatibilityCheck`：停用 HTML 相容性檢查（各家郵件用戶端的支援度）
- 在使用者設定檔加入以下設定，重新啟動後開信就沒有明顯延遲了

```json
{
  "ServerOptions": {
    "DisableHtmlValidation": true,
    "DisableHtmlCompatibilityCheck": true
  }
}
```
