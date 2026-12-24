# C# 同步方法逾時機制

- 如果只是要單純地給同步方法加上逾時機制，可以使用 `Task.Run` + `WaitAsync(TimeSpan)` 實作：[範例Demo](Demo.linq)

```csharp
await Task.Run(DoSomething).WaitAsync(TimeSpan.FromSeconds(5));
```

- 但需要注意的是此作法僅代表 **呼叫端在逾時後放棄等待**(透過在逾時的時候拋出 Exception 的機制實現)，並不會實際中斷同步方法的執行；同步方法仍可能在背景執行直到完成

![](01.png)

## 放棄等待的後果

- 副作用仍會發生：逾時後同步方法可能照樣寫入 DB、寄出信件，呼叫端若直接重試可能造成重複執行
- 持續佔用執行緒：同步方法在完成前會一直佔用 ThreadPool 執行緒，頻繁逾時可能導致執行緒耗盡
- 例外容易遺失：逾時後同步方法才拋出的 Exception，呼叫端的 `catch` 已經接不到，需要在同步方法內部自行記錄

## 同步方法取消

- 如果需要真正中斷同步方法的執行，則需要在同步方法內部自行實作取消邏輯並傳入 `CancellationToken` 使用：
```csharp
void SyncMethod(CancellationToken token)
{
    DoWork1();
    token.ThrowIfCancellationRequested(); 
    DoWork2();
    token.ThrowIfCancellationRequested(); 
    DoWork3();
    token.ThrowIfCancellationRequested(); 
}
```

### 檢查點的間隔決定取消的反應速度

- 以「Windows 複製整個資料夾時按下取消」為例，原生 API 沒有 `CancellationToken`，但概念相同：送出取消只是發出請求，由複製程式在檢查點發現後自行停止
- 如果檢查點只放在檔案之間，遇到大檔案時需要等該檔案複製完才會停止：

```csharp
void CopyDirectory(string source, string target, CancellationToken token)
{
    Directory.CreateDirectory(target);
    foreach (var file in Directory.EnumerateFiles(source))
    {
        token.ThrowIfCancellationRequested();  // 檢查點：每個檔案之間
        File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
    }
    foreach (var dir in Directory.EnumerateDirectories(source))
    {
        CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)), token);
    }
}
```

- 將 `File.Copy` 改為分段複製，大檔案複製途中也能取消
- 實際情境中如果可改為非同步方法，直接使用 `await input.CopyToAsync(output, token)` 即可，不需要自行撰寫迴圈。這裡沒有使用 `CopyToAsync` 只為了更清楚展示檢查點的概念：

```csharp
void CopyFile(string source, string target, CancellationToken token)
{
    using var input = File.OpenRead(source);
    using var output = File.Create(target);
    var buffer = new byte[1024 * 1024];
    int read;
    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
    {
        token.ThrowIfCancellationRequested();  // 檢查點：每 1 MB
        output.Write(buffer, 0, read);
    }
}
```

- 這樣的取消不等於復原，已複製完的檔案會留著，複製到一半的檔案也會有殘留需要自行刪除
