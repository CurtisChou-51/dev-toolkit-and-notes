# C# HttpClient HttpCompletionOption Note

- 背景：在 [IIS Dump 網站記憶體問題 Troubleshooting](../IIS%20Dump%20網站記憶體問題%20Troubleshooting/README.md) 中發現大型 `byte[]` 都掛在 `LimitMemoryStream` 底下，追查後與 `HttpCompletionOption` 有關，在這裡整理兩種選項的差異與大型檔案的下載寫法

## HttpCompletionOption 的差異

- 決定 `GetAsync`、`SendAsync` 回傳的 Task 在什麼時候完成
  - `ResponseContentRead` (預設)：整個 response body 都讀進記憶體後才完成
  - `ResponseHeadersRead`：收到 header 就完成，body 還在網路上，由呼叫端自行讀取

- `ReadAsStreamAsync` 的宣告型別都是 `Stream`，但實際型別則會隨選項改變，也受 .NET 版本與傳輸方式影響

| 特性                        | ResponseContentRead | ResponseHeadersRead                      |
| -------------------------- | ------------------- | ---------------------------------------- |
| `CanSeek`                  | `true`              | `false`                                  |
| body 位置                   | 已全部在記憶體        | 還在網路上，讀多少收多少                     |


## 大型檔案的下載寫法

- 以下寫法主要用於大型 response，小型 JSON API 通常不需要特地這樣寫

### Before

```csharp
using (var response = await client.GetAsync(url))  // 此時整個檔案已經在記憶體
{
    response.EnsureSuccessStatusCode();
    using (var source = await response.Content.ReadAsStreamAsync())  // 實際上是 MemoryStream
    using (var target = File.Create(path))
    {
        await source.CopyToAsync(target);
    }
}
```

### After

```csharp
using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
{
    response.EnsureSuccessStatusCode();
    using (var source = await response.Content.ReadAsStreamAsync())
    using (var target = File.Create(path))
    {
        await source.CopyToAsync(target);  // 邊收邊寫，不會一次載入整個檔案
    }
}
```

- 要做到邊收邊寫，`HttpCompletionOption.ResponseHeadersRead` 搭配 `Content.ReadAsStreamAsync` 缺一不可：
  - 沒有指定 `ResponseHeadersRead` (即 Before 的寫法)：可以正常執行，但拿到的是 `MemoryStream`，整個檔案已在記憶體中
  - 用 `ReadAsByteArrayAsync`、`ReadAsStringAsync` 讀取：仍會整包緩衝

## LimitMemoryStream 是哪來的?

- 從 `ReadAsStreamAsync` 拿到的是 `MemoryStream`，但 dump 看到的卻是 `LimitMemoryStream`，兩者是不同物件但共用同一個 `byte[]`
  - `LimitMemoryStream`：`HttpContent` 內部用來緩衝 body 的容器，比 `MemoryStream` 多了 `MaxResponseContentBufferSize` 的上限檢查
  - `MemoryStream`：呼叫 `ReadAsStreamAsync` 時才建立的唯讀包裝

```
HttpResponseMessage → StreamContent → LimitMemoryStream ─┐
                                                         ├→ 同一個 byte[]
                      ReadAsStreamAsync → MemoryStream ──┘
```

- dump 是從 `HttpResponseMessage` 追下去，所以看到的是 `LimitMemoryStream` (實測 .NET 9 仍是這個名稱)
- 若 response 是 chunked，沒有 Content-Length 可以預先配置大小，緩衝區會邊讀邊倍增。在 .NET Framework 實測 5,000,000 bytes 的內容，實際配置了 8,388,608 bytes

## 使用 ResponseHeadersRead 的注意事項

- response 需要正確 Dispose，body 沒讀完就放著，連線可能會一直被佔用
- HttpClient.Timeout 只管到收到 header 為止，讀取 body 的逾時需另外處理
- stream 只能往前讀一次，不能使用 `Length`、`Position = 0`，需要大小時改用 `response.Content.Headers.ContentLength`，但 chunked 時會是 `null`
- 不要先讀成其他格式 (例如先用 `ReadAsStringAsync` 讀)，這樣 body 就已經被緩衝，之後 `ReadAsStreamAsync` 拿到的會是 `MemoryStream`

### 取捨：下載中斷需自行處理

- `ResponseHeadersRead` 節省了記憶體，代價是下載中斷時要自己收拾：
  - `ResponseContentRead`：中斷時 `GetAsync` 就會拋出 `HttpRequestException`，此時還沒開始寫檔，不會留下不完整的檔案
  - `ResponseHeadersRead`：`GetAsync` 與 `EnsureSuccessStatusCode` 都已經通過，中斷時才由 `CopyToAsync` 拋出 `IOException`，已寫入的部分會留在磁碟上

- 如果既有程式只 catch `HttpRequestException`，改用 `ResponseHeadersRead` 後要補 catch 讀取 body 時可能的 `IOException`
- 通常會先寫入暫存檔，完整下載後再改為正式檔名，避免不完整的檔案被當成正常檔案使用：

```csharp
var tempPath = path + ".tmp";
try
{
    using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
    {
        response.EnsureSuccessStatusCode();
        using (var source = await response.Content.ReadAsStreamAsync())
        using (var target = File.Create(tempPath))
        {
            await source.CopyToAsync(target);
        }
    }
    File.Move(tempPath, path);  // 完整下載才會執行到這裡
}
catch
{
    File.Delete(tempPath);  // 清除不完整的檔案
    throw;
}
```

### 無聲斷線的逾時處理

- 上面的寫法能處理的是用戶端察覺得到的中斷 (對方有送出 FIN 或 RST)
- 若收到 header 後對方斷電、網路斷掉，用戶端收不到任何通知，則會一直卡在 `CopyToAsync`。可自行加上逾時機制，例如傳入 `CancellationToken` (下方範例限制的是整段下載時間，正常但較慢的下載也會被取消。若要改為「多久沒收到資料才算逾時」，需自行寫迴圈讀取)

```csharp
var tempPath = path + ".tmp";
var timeout = TimeSpan.FromMinutes(10);  // 整段下載的時間上限，依檔案大小與網速調整
try
{
    using (var cts = new CancellationTokenSource(timeout))
    using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token))
    using (cts.Token.Register(() => response.Dispose()))  // .NET Framework 需靠 Dispose 才能中斷讀取
    {
        response.EnsureSuccessStatusCode();
        using (var source = await response.Content.ReadAsStreamAsync())
        using (var target = File.Create(tempPath))
        {
            await source.CopyToAsync(target, 81920, cts.Token);
        }
    }
    File.Move(tempPath, path);
}
catch
{
    File.Delete(tempPath);
    throw;
}
```

- .NET Framework 逾時與一般斷線拋出的都是 `IOException`，要區分時可檢查 `cts.IsCancellationRequested` (`cts` 需移到 `try` 外宣告)

## 使用 LINQPad 觀察

- [example](example.linq)，需要加入 namespace `System.Net.Http`
![](01.png) 