# ASP.NET Core Session Loss Troubleshooting

- 問題背景：ASP.NET Core 網站使用 Session 儲存使用者狀態，網站為傳統 MVC 架構，頂層導覽（Top-level Navigation）本身就會使用 Session 與 Cookie 驗證，發現大部分狀況下使用正常，但特定操作後 Session 會遺失。在開發環境無法重現，僅在正式環境發生
- 網站沒有使用 Load Balancer，發生 Session 遺失前沒有重啟應用程式、也沒有登入超時，基本可以排除以上原因

## 已知導致 Session 遺失狀況

- 由特定第三方 OAuth 服務登入後
- 從其他外部網站連結進入該網站
- 使用 Chrome Developer Tool 的 "前往" 功能

![](01.png)

## 初步推測原因

- Session ID 透過 Cookie 傳遞，Session 遺失可能是 Cookie 沒有被瀏覽器帶回，觀察 Chrome Developer Tool 發現 Cookie 內的 Session ID 確實發生了改變

## Cookie 屬性

- Response Header 中 Set-Cookie 的內容範例如下：

```
Set-Cookie: SessionId=abc123; Secure; HttpOnly; SameSite=Strict
```

| 屬性          | 主要用途                          | 限制/效果                                                                                             |
| ------------ | -------------------------------- | ---------------------------------------------------------------------------------------------------- |
| **Secure**   | 確保 Cookie 只會在 HTTPS 連線中傳送 | 瀏覽器不會在 HTTP 明文請求時附帶該 Cookie                                                                 |
| **HttpOnly** | 防止 JavaScript 存取              | JavaScript 無法讀取或修改該 Cookie，但仍會隨 HTTP 請求送出                                                 |
| **SameSite** | 限制 Cookie 在跨站請求中是否能送出   | `Strict`：僅同站請求帶上 Cookie<br> `Lax`：允許部分跨站（如 GET link/form submit）<br> `None`：允許跨站，但需搭配 `Secure` |


- Session 所使用的 Cookie 不會透過 JavaScript 存取，可以排除 `HttpOnly` 影響
- 正式環境有 HTTPS，初步可以排除 `Secure` 影響。但正式環境會套用 WAF，WAF 與 IIS 溝通可能走 HTTP 協定而非 HTTPS，可能導致被設定為 `Secure` 的 Cookie 無法傳送。這是一個可能原因，但應該不會只在特定操作後發生

> [!NOTE]  
> 如果是沒有 HTTPS 的測試環境出現 Session 遺失，可以先檢查 `Secure` 屬性，這是一個常見原因

## Response Set-Cookie 的怪異狀況

- 發現正式環境 Response Header 中的 Set-Cookie 出現了兩次 SameSite 的設定，其中一個是 "None"，另一個是 "Strict"，但是網站程式的設定只有 "None"，且開發環境網站啟動後，Set-Cookie 也只有一個 "SameSite=None"
- 故推測是 WAF 或 IIS 在某些狀況下會額外加上 "SameSite=Strict" 的設定

![](02.png)

- 如果是 "SameSite=Strict" 的設定生效，那麼就符合了 `由特定第三方 OAuth 服務登入`、`從其他外部網站連結進入該網站` Session 遺失的狀況，因為這些都是跨站請求
- 這些問題也在 Cookie 的 "SameSite=Strict" 移除後解決了

## Chrome Developer Tool 的 "前往"

- 使用 Chrome Developer Tool 的 "前往" 功能也有 Session 遺失，這也算是一種跨站請求嗎? 一開始我並不確定這個操作方法發出的請求與一般使用者直接在網址列輸入網址的請求有什麼不同
- 因此在開發環境實現一個列出 Request Header 的小功能，並使用 "前往" 功能發出請求，觀察 Request Header 的差異

- 直接在網址列輸入網址的 Request Header
![](03.png)

- 使用 "前往" 功能發出的 Request Header
![](04.png)

- 可以發現兩者的差異在於 `Sec-Fetch-Site`，直接輸入網址的值是 `none`，而 "前往" 功能的值是 `cross-site`

## 為什麼重整頁面後仍然是未登入?

- 當時移除 Cookie 的 "SameSite=Strict" 後問題就解決了，這個章節是事後 review 時才注意到的細節
  - 跨站進入時沒有帶上 Cookie，那一頁被判定為未登入是預期的
  - 照理說之後重整頁面就會帶上 Cookie，應該會恢復成已登入；但實際上重整後仍然是未登入
  - 觀察瀏覽器發現 Session Cookie 已經被換掉了，也就是說跨站進入後需要重新登入

- 一開始懷疑是未登入時的處理把登入資料清掉了，但檢查未登入跳轉相關的程式都沒有發現清除 Session 或重設登入資料的地方；再擴大檢查所有寫入 Session 的程式後發現，網站有一個掛在所有頁面上的 Filter，當 Session 中沒有共用資料時就會寫入：

```csharp
public void OnResourceExecuting(ResourceExecutingContext context)
{
    var httpContext = context.HttpContext;

    // 跨站進入沒有帶上 Cookie，Session 必然是空的，一定會寫入
    if (string.IsNullOrEmpty(httpContext.Session.GetString("SharedAreaData")))
    {
        var areaList = GetAreaList();  // 取得共用區塊資料
        httpContext.Session.SetString("SharedAreaData", JsonConvert.SerializeObject(areaList));
    }
}
```

- 這裡寫入的是 "SharedAreaData"，與登入資料是不同的 key，但一樣會造成 Session 重設：
  - 請求沒有帶上 Session Cookie 時，Server 端拿到的是一個新的空 Session，只讀取不會回傳 Set-Cookie
  - 一旦寫入任何 key，這個新的 Session 就會被正式建立，Response 帶上新的 Session ID
  - 瀏覽器用新的 Cookie 蓋掉原本的，新的 Session 裡只有 "SharedAreaData"，沒有登入資料，所以判定為未登入
- Session 是以 Session ID 為單位，Session ID 換掉，所有 key 都跟著換掉。原本的登入資料其實還在 Server 端，只是瀏覽器已經拿不到它的 Session ID

> [!NOTE]  
> 排查 Session 遺失時，除了找清除 Session 的地方也要檢查寫入 Session 的地方，沒有帶上 Cookie 的請求只要寫入任何 key 就會換成新的 Session，原本 Session 裡的所有資料都拿不到

## 如果必須使用 SameSite=Strict
- 如果基於各種因素網站必須使用 SameSite=Strict，讓需要 Cookie 的請求改由站內重新發起，這樣就可以帶上 Cookie

### 傳統 MVC 架構：由 LoginPath 再導向一次

- 傳統 MVC 架構的頁面由 Server 端組好資料後輸出，所以頂層導覽本身也需要認證授權
- 跨站進入時，頂層導覽不會帶上 Strict Cookie，就會被判定為沒有登入
- 以 ASP.NET Core 的 Cookie 驗證來說，通常會配置一個 LoginPath，當使用者沒有登入時會被導向該路徑進行登入

```csharp
services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Login";
});
```

- 此時會被導向 LoginPath 的狀況可能為：
  - 使用者沒有登入
  - 使用者有登入，瀏覽器已經有儲存 Cookie，但因請求沒有夾帶 Cookie（例如跨站進入）所以被判定為沒有登入

- 讓 LoginPath 方法接受一個 `returnUrl` 的參數，並且返回一個頁面，讓瀏覽器載入該頁面後再對傳入的 `returnUrl` 進行導向（例如使用 Javascript），由於這個請求在站內透過瀏覽器發起，因此可以帶上 Cookie，此時可能狀況：
  - 使用者沒有登入，導向 `returnUrl` 頁面後又會被導向回 LoginPath 形成迴圈，因此這邊需要特別處理導回 Login 頁面
  - 使用者有登入，導向 `returnUrl` 頁面後成功帶上 Cookie，回到原本要訪問的頁面

### 另一個選擇：頂層導覽只產生頁面，資料走 API

- 另一個方案是在專案建構之初就訂好請求的分工：
  - 頂層導覽：只回傳頁面（HTML、JS），不取資料，所以不做登入驗證，也不使用 Session
  - 資料請求：頁面載入後由 JS 呼叫 API，登入驗證在這一層處理
- 跨站進入時，頂層導覽沒有帶上 Cookie 也不影響，因為頁面本身不需要驗證。頁面不使用 Session，Server 端就不會產生新的 Session ID，瀏覽器原本的 Cookie 也不會被新的 Set-Cookie 蓋掉
- 之後的 JS 呼叫 API 是站內發起的請求，可以帶上 Strict Cookie
- 本質上和上一個方案相同，都是讓需要 Cookie 的請求改由站內重新發起，差別在於這是架構上的分工，不需要特別處理導回 LoginPath 的迴圈

- 需要注意的地方：
  - 這個分工要在專案建構之初就決定，傳統 MVC 架構的頁面要事後改成這樣成本較高
  - 頁面不能包含任何需要驗證的內容，例如使用者名稱、依權限產生的選單，都要改由 API 取得
  - 頁面會先載入空殼再載入資料，需要處理載入中的狀態
  - OAuth 登入的回呼（callback）本身就是跨站導回 Server 端的頂層導覽，通常需要讀取 Cookie 或 Session，這個方案不一定能避開。除非回呼網址設計成前端頁面，再透過 `fetch` 將 code 送給 Server 端

